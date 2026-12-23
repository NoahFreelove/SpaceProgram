using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;

namespace Game.Client.Capture;

/// <summary>Other suns, and the worlds round them.</summary>
internal static partial class CaptureScenes
{
    private static double[] Numbers(string name, string otherwise, int skip) => [.. (Environment.GetEnvironmentVariable(name) ?? otherwise).Split(',').Skip(skip).Select(w => double.Parse(w, CultureInfo.InvariantCulture))];

    /// <summary>An evening on which two suns go down side by side, or a morning when they stand far apart at the wanted heights in degrees.</summary>
    /// <param name="aside">What a degree between them, sideways, is worth against a degree of missing the heights.</param>
    private static double Together(FlightSession flight, string body, double latitude, double longitude, double first, double second, double aside = .5, bool evening = true)
    {
        var system = flight.System; var here = system[body]; var place = Geography.Direction(latitude, longitude); Vec3d axis = here.Rotation!.Value.SpinAxis; double day = Math.Abs(here.Rotation.Value.SiderealPeriodSeconds), best = 0, score = double.PositiveInfinity;
        for (double t = 0; t < Math.Max(3e6, day * 60); t += day / 600)
        {
            Vec3d at = here.AbsolutePosition(t), up = here.Rotation.Value.ToParentRelative(place, t), east = Vec3d.Cross(axis, up).Normalized(); var suns = system.Suns.OrderByDescending(s => s.Luminosity / (s.AbsolutePosition(t) - at).LengthSquared).Take(2).Select(s => (s.AbsolutePosition(t) - at).Normalized()).ToArray();
            double High(int i) => Math.Asin(Vec3d.Dot(up, suns[i])) * 180 / Math.PI;
            if (Vec3d.Dot(suns[0], east) > 0 == evening) continue; double miss = Math.Abs(High(0) - first) + Math.Abs(High(1) - second) - aside * Math.Acos(Math.Clamp(Vec3d.Dot(Vec3d.Cross(up, suns[0]).Normalized(), Vec3d.Cross(up, suns[1]).Normalized()), -1, 1)) * 180 / Math.PI;
            if (miss < score) { score = miss; best = t; }
        }
        return best;
    }

    /// <summary>One sun in front of the stars, from any distance. The kinds the game has no example of can be made up.</summary>
    private sealed class SunScreen(GameServices services, string body, double distance, double field, StarAppearance? kind) : IScreen
    {
        private readonly CelestialBody _body = WorldWith(services, body).Build()[body];
        internal double Distance { get; set; } = distance;
        public void Render(double alpha)
        {
            var look = FlightView.AppearanceOf(services.Content, _body); if (kind is not null) look = look with { Id = "made-up", Star = kind }; double radius = _body.Radius; var turned = QuatD.FromAxisAngle(Vec3d.UnitY, .8) * QuatD.FromAxisAngle(Vec3d.UnitX, -.25);
            services.Renderer.BeginFrame(new SceneView(new CameraState(turned.Rotate(Vec3d.UnitZ) * radius * Distance, turned, field * Math.PI / 180, .05), Vec3d.Zero, radius, 5000) { Suns = [new(Vec3d.Zero, radius, 1, look.Star?.Light ?? System.Numerics.Vector3.One)] });
            services.Renderer.DrawPlanet(new(_body.Name, Vec3d.Zero, QuatD.Identity, radius, look)); services.Renderer.EndFrame();
        }
        public void Dispose() { }
    }

    internal static IScreen Sun(GameServices services, string body, double field) => new SunScreen(services, body, 30, field, null);
    internal static void Approach(IScreen screen, double radii) => ((SunScreen)screen).Distance = radii;

    /// <summary>The night sky of a system without its worlds, or of any place in any galaxy, and how it looks when one is pulled out of it.</summary>
    private sealed class SkyScreen(GameServices services, string system, double yaw, double pitch, double field, double pulled, SkyPlace? place, bool facing) : IScreen
    {
        private NightSky? _sky;
        public void Render(double alpha)
        {
            var content = services.Content; _sky ??= place is null ? Skies.Of(content, content.Get<WorldDefinition>("systems", system)) : Skies.Make(content, content.Get<Galaxy>("galaxies", place.Galaxy).At(place), false, []);
            var turned = QuatD.FromAxisAngle(Vec3d.UnitY, yaw * Math.PI / 180) * QuatD.FromAxisAngle(Vec3d.UnitX, pitch * Math.PI / 180);
            if (facing)
            {
                // Yaw and pitch are counted from the direction of the galaxy's middle, with its pole up.
                var galaxy = content.Get<Galaxy>("galaxies", place?.Galaxy ?? content.Get<WorldDefinition>("systems", system).Place?.Galaxy ?? Galaxy.Home); Vec3d back = (_sky!.Place - galaxy.Middle).Normalized(), right = Vec3d.Cross(galaxy.Axis, back).Normalized();
                turned = Look(back, Vec3d.Zero, 50).WorldOrientation * turned; Vec3d r = turned.Rotate(Vec3d.UnitX); _ = r; var up = Vec3d.Cross(back, right); double roll = Math.Atan2(-Vec3d.Dot(up, turned.Rotate(Vec3d.UnitX)), Vec3d.Dot(up, turned.Rotate(Vec3d.UnitY))); turned *= QuatD.FromAxisAngle(Vec3d.UnitZ, roll);
            }
            Vec3d eye = turned.Rotate(Vec3d.UnitZ); services.Renderer.BeginFrame(new SceneView(new CameraState(eye * 1e12, turned, field * Math.PI / 180, .05), new Vec3d(0, 1e15, 0), 0, 0) { Sky = _sky, Pulled = eye * pulled }); services.Renderer.EndFrame();
        }
        public void Dispose() { }
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> SunScenes()
    {
        // SPACE_SKY = system, yaw, pitch, field of view, light years pulled out, and for another place: galaxy, radius, angle, height. Yaw and pitch from the middle of the galaxy.
        yield return new("sky", s =>
        {
            var w = (Environment.GetEnvironmentVariable("SPACE_SKY") ?? "kitchen,0,0,80,0").Split(','); double N(int i) => double.Parse(w[i], CultureInfo.InvariantCulture);
            return new SkyScreen(s, w[0], N(1), N(2), N(3), N(4), w.Length > 5 ? new(w[5], N(6), N(7), N(8)) : null, true);
        }, null, 6);
        // SPACE_STAR = body, distance in radii, field of view, and for another kind: temperature, spots, grain, prominences, corona.
        yield return new("star", s =>
        {
            string body = (Environment.GetEnvironmentVariable("SPACE_STAR") ?? "Sun").Split(',')[0]; var n = Numbers("SPACE_STAR", "Sun,4,50", 1);
            return new SunScreen(s, body, n[0], n.Length > 1 ? n[1] : 50, n.Length > 6 ? new((float)n[2], (float)n[3], (float)n[4], (float)n[5], (float)n[6]) : null);
        });
        // Anywhere: SPACE_GLOBE = body, latitude, longitude, height of the sun, distance in radii, yaw, pitch.
        yield return new("globe", s =>
        {
            string body = (Environment.GetEnvironmentVariable("SPACE_GLOBE") ?? "Elevenses").Split(',')[0]; var n = Numbers("SPACE_GLOBE", "Elevenses,10,60,38,1.6,0,89.9", 1);
            var screen = new SurveyScreen(s, body, n[0], n[1], 1, n[4], n[5], n[2]); screen.Camera.Distance = WorldWith(s, body).Build()[body].Radius * n[3]; return screen;
        });
        CaptureScene Both(string name, string body, double latitude, double longitude, double first, double second, double turn, double distance, double pitch, double aside = .5, bool evening = true) => new(name, s =>
        {
            var screen = new FlightScreen(s, Visiting(s, Probe(s), body, latitude, longitude, 0, 0, f => Together(f, body, latitude, longitude, first, second, aside, evening))); for (int i = 0; i < 5; i++) screen.FixedTick(); FromSun(screen, turn, distance, pitch); return screen;
        }, (screen, _) => ((FlightScreen)screen).FixedTick(), 12);
        yield return Both("suns-sunset", "Elevenses", -41.4, -20.777, 4, 7, -8, 22, 4);
        yield return Both("suns-shadows", "Crumb", 55, -20, 20, 16, 150, 17, 20, 2);
        CaptureScene Chart(string name, string system, string focus, double distance, double pitch = .8, string? target = null) => new(name, s =>
        {
            var world = s.Content.Get<WorldDefinition>("systems", system); var screen = new FlightScreen(s, new FlightSession(s.Content, world, s.Parts.Build(Probe(s)), LaunchKind.Orbit)); screen.FixedTick(); var flight = screen.Session;
            flight.Target = target; screen.ToggleMap(); screen.Map.FocusOn(flight, focus); screen.Map.Frame(flight); screen.Map.Camera.Pitch = pitch; screen.Map.Settle(distance); return screen;
        }, null, 6);
        yield return Chart("map-suns", "kitchen", "Pepper", 5.4e10); yield return Chart("map-pair", "kitchen", "Salt", 1.2e10, .5); yield return Chart("map-kitchen", "kitchen", "Pepper", 3.6e12, .9, "Pilot Light");
        // The map pulled out: SPACE_FAR = system, metres, pitch, yaw in degrees.
        yield return Chart("map-galaxy", "kitchen", "Pepper", 1.3e21, .9); yield return Chart("map-galaxies", "kitchen", "Pepper", 1.6e22, .5);
        yield return new("map-far", s =>
        {
            string system = (Environment.GetEnvironmentVariable("SPACE_FAR") ?? "kitchen").Split(',')[0]; var n = Numbers("SPACE_FAR", "kitchen,1e21,50,20", 1); var world = s.Content.Get<WorldDefinition>("systems", system);
            var screen = new FlightScreen(s, new FlightSession(s.Content, world, s.Parts.Build(Probe(s)), LaunchKind.Orbit)); screen.FixedTick(); screen.ToggleMap(); screen.Map.FocusOn(screen.Session, screen.Session.System.Root.Heaviest.Name);
            screen.Map.Frame(screen.Session); screen.Map.Camera.Pitch = n[1] * Math.PI / 180; screen.Map.Camera.Yaw = n[2] * Math.PI / 180; screen.Map.Settle(n[0]); return screen;
        }, null, 6);
        // SPACE_SUNS = body, latitude, longitude, heights of both suns, turn, distance, pitch.
        yield return new("suns", s => { string body = (Environment.GetEnvironmentVariable("SPACE_SUNS") ?? "Crumb").Split(',')[0]; var n = Numbers("SPACE_SUNS", "Crumb,8,-20,26,20,150,17,20", 1); return Both("", body, n[0], n[1], n[2], n[3], n[4], n[5], n[6]).Create(s); }, (screen, _) => ((FlightScreen)screen).FixedTick(), 12);
    }
}
