using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Rendering;

namespace Game.Client.Capture;

/// <summary>Bodies as seen from a camera near the ground or in space, with no vehicle in the way.</summary>
internal static partial class CaptureScenes
{
    /// <summary>The system a body belongs to, `sol` before all others.</summary>
    internal static WorldDefinition WorldWith(GameServices services, string body) =>
        services.Content.All<WorldDefinition>("systems").OrderBy(w => w.Id == "sol" ? 0 : 1).First(w => w.Build().Bodies.Any(b => b.Name == body));
    /// <summary>Which way the sun is that gives a body most of its light.</summary>
    internal static Vec3d ToSun(StarSystem system, CelestialBody body, double t) { Vec3d here = body.AbsolutePosition(t); return (system.SunOver(here, t).AbsolutePosition(t) - here).Normalized(); }

    /// <summary>Looks at a place on a body at a moment when the sun stands at the requested height.</summary>
    internal sealed class SurveyScreen : IScreen
    {
        private readonly GameServices _services; private readonly FlightView _view; private readonly StarSystem _system; private readonly CelestialBody _body;
        private readonly Vec3d _place; private readonly double _time;
        private readonly Dictionary<string, BodyGround?> _grounds = [];
        internal FlightCamera Camera { get; }

        internal SurveyScreen(GameServices services, string body, double latitude, double longitude, double distance, double yaw, double pitch, double sunElevation, double heightAboveGround = 0)
        {
            _services = services; _view = new(services); _system = WorldWith(services, body).Build(); _body = _system[body];
            Vec3d direction = Geography.Direction(latitude, longitude); _place = direction * (_body.SurfaceRadiusAt(direction) + heightAboveGround);
            Camera = new() { Distance = distance, Yaw = yaw * Math.PI / 180, Pitch = pitch * Math.PI / 180, MinDistance = .1 };
            _time = TimeOfDay(sunElevation * Math.PI / 180);
        }

        private Vec3d Place(double time) => _body.Rotation?.ToParentRelative(_place, time) ?? _place;
        private double TimeOfDay(double elevation)
        {
            double Miss(double t) => Math.Asin(Vec3d.Dot(Place(t).Normalized(), ToSun(_system, _body, t))) - elevation;
            double day = Math.Abs(_body.Rotation?.SiderealPeriodSeconds ?? 0) * 1.5, best = 0;
            for (int i = 0; i < 1440; i++)
            {
                double t = day * i / 1440, next = day * (i + 1) / 1440;
                if (Miss(t) < 0 && Miss(next) >= 0) return next;
                if (Miss(t) > Miss(best)) best = t;
            }
            return best;
        }

        public void Render(double alpha)
        {
            Vec3d centre = _body.AbsolutePosition(_time), up = Place(_time).Normalized();
            Camera.Focus = centre + Place(_time); Camera.Up = up; Camera.Axis = _body.Rotation?.SpinAxis ?? Vec3d.UnitY;
            Vec3d local = Camera.Position - centre, under = (_body.Rotation?.ToBodyFixed(local, _time) ?? local).Normalized(); double floor = _body.SurfaceRadiusAt(under) + 1.8;
            if (local.Length < floor) Camera.Focus += local.Normalized() * (floor - local.Length);
            _services.Renderer.BeginFrame(SceneSuns.View(Camera.State, _system, _time, Look) with { Sky = Skies.Of(_services.Content, WorldWith(_services, _body.Name)) });
            foreach (var body in _system.Bodies)
            {
                if (body.IsBarycentre) continue;
                var look = Look(body); if (!_grounds.TryGetValue(body.Name, out var ground)) _grounds[body.Name] = ground = BodyGround.Of(body, look, null, null);
                _services.Renderer.DrawPlanet(new(body.Name, body.AbsolutePosition(_time), body.Rotation?.OrientationAt(_time) ?? QuatD.Identity, body.Radius, look) { Ground = ground });
            }
            _services.Renderer.EndFrame();
        }
        /// <summary>Bodies without an authored look are shown as grey clay, which hides nothing.</summary>
        private PlanetAppearance Look(CelestialBody body) => body.IsCentre || _services.Content.Find("planets", Game.Core.World.BodyInfo.IdOf(body.Name)) is not null
            ? _view.AppearanceOf(body) : new() { Id = body.Name, MidColor = [.8f, .78f, .74f] };
        public void Dispose() => _view.Dispose();
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> WorldScenes()
    {
        CaptureScene Globe(string body, double latitude, double longitude, double sun = 38, string side = "") => new($"globe-{body.ToLowerInvariant()}{side}", s =>
        {
            var screen = new SurveyScreen(s, body, latitude, longitude, 1, 0, 89.9, sun);
            double radius = WorldWith(s, body).Build()[body].Radius; screen.Camera.Distance = radius * 1.6; return screen;
        });
        CaptureScene Ground(string name, string body, double latitude, double longitude, double distance, double yaw, double pitch, double sun = 22, double height = 0) =>
            new($"land-{name}", s => new SurveyScreen(s, body, latitude, longitude, distance, yaw, pitch, sun, height));

        yield return Globe("Cinder", 15, 170); yield return Globe("Veil", 5, -30); yield return Globe("Terra", 10, 125); yield return Globe("Luna", 8, -20);
        yield return Globe("Rust", 5, -95); yield return Globe("Pebble", 0, -90); yield return Globe("Dray", 0, 0); yield return Globe("Anvil", -15, 40);
        yield return Globe("Morsel", 0, 20); yield return Globe("Forge", 10, 40); yield return Globe("Rime", 10, 10); yield return Globe("Murk", 35, -20);
        yield return Globe("Waif", -10, 150); yield return Globe("Hush", 10, -170);
        yield return Globe("Terra", 5, -55, 55, "-far-side"); yield return Globe("Terra", 48, 30, 40, "-north"); yield return Globe("Terra", -48, -120, 40, "-south"); yield return Globe("Terra", 0, 60, 4, "-dawn");
        yield return Ground("cape", "Terra", 0, 136.6, 9000, 60, 14);
        yield return Ground("cape-pad", "Terra", 0, 136.6, 120, 90, 4);
        yield return Ground("cape-coast", "Terra", 0, 136.6, 3500, -90, 12);
        yield return Ground("luna-crater", "Luna", 5, -30, 9000, 20, 16, 14);
        yield return Ground("luna-low", "Luna", 5, -30, 120, 20, 8, 12);
        yield return Ground("rust-canyon", "Rust", -26, 106, 30000, 30, 24, 28);
        yield return Ground("rust-floor", "Rust", -26, 106, 1500, 120, 6, 16);
        yield return Ground("forge-summit", "Forge", 14, 23.5, 40000, 30, 28, 24);
        yield return Ground("rust-dawn", "Rust", 4, 60, 60, -90, 2, 1.2);
        yield return Ground("cape-dawn", "Terra", 0, 136.6, 900, -90, 4, 1.5);
        yield return Ground("luna-night", "Luna", 5, -30, 120, 20, 8, -25);
        yield return Ground("range", "Terra", 2.2, 132.4, 16000, 60, 9, 26);
    }
}
