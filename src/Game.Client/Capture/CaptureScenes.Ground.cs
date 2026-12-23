using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Client.Screens;
using Game.Core.Flight;
using Game.Core.World;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Capture;

/// <summary>What a player sees on getting there: a lander standing on each world, and one coming down on Luna.</summary>
internal static partial class CaptureScenes
{
    private static CraftDesign Part(GameServices services, string design, params string[] kept)
    {
        var whole = PartCatalog.StockCrafts(services.Content).First(d => d.Id == design); return new(design + "-lander", whole.Name, [.. whole.Parts.Where(p => kept.Contains(p.Id)).Select(p => p.Id == kept[0] ? p with { Parent = null } : p)]);
    }
    /// <summary>The part of the Lunar Ferry that lands, and the Sandpiper without its launcher.</summary>
    private static CraftDesign Ferry(GameServices s) => Part(s, "lunar-ferry", "pod", "chute", "shield", "split", "lander-tank", "lander-engine", "legs", "lander-panels", "lander-drop", "rcs", "sample", "whip");
    private static CraftDesign Probe(GameServices s) => Part(s, "sandpiper", "core", "chute", "battery", "tank", "engine", "generator", "dish", "camera", "seismometer", "legs", "rcs", "bottle");

    /// <summary>A craft at a place on any world, with the sun at the wanted height in the morning. Nobody has built anything there.</summary>
    private static FlightSession Visiting(GameServices services, CraftDesign design, string body, double latitude, double longitude, double sun, double height = 0, Func<FlightSession, double>? when = null)
    {
        var world = WorldWith(services, body); var there = world with { LaunchSites = [new("here", "Here", body, latitude, longitude)] };
        var flight = new FlightSession(services.Content, there, services.Parts.Build(design), height > 0 ? LaunchKind.Descent : LaunchKind.Pad, design.Name);
        // A save names its world and not the site, so what is loaded stands on untouched ground.
        var save = JsonNode.Parse(flight.Save())!; var simulation = JsonNode.Parse((string)save["simulation"]!)!; var vessel = simulation["Vessels"]![0]!;
        if (height > 0)
        {
            var planet = flight.System[body]; var state = flight.Vessel.ParentRelativeState(0); double taller = (state.Position.Length - 1500 + height) / state.Position.Length; Vec3d position = state.Position * taller, velocity = state.Velocity * taller; var orbit = OrbitalMechanics.FromStateVectors(position, velocity, planet.GravitationalParameter, 0);
            foreach (var (name, value) in new[] { ("A", orbit.SemiMajorAxis), ("E", orbit.Eccentricity), ("I", orbit.Inclination), ("Raan", orbit.LongitudeOfAscendingNode), ("ArgPe", orbit.ArgumentOfPeriapsis), ("MeanAnomalyAtEpoch", orbit.MeanAnomalyAtEpoch), ("Epoch", orbit.EpochSeconds) }) vessel["Orbit"]![name] = value;
            foreach (var (name, value) in new[] { ("Position", position), ("Velocity", velocity) }) if (vessel[name] is JsonObject v) { v["X"] = value.X; v["Y"] = value.Y; v["Z"] = value.Z; }
        }
        else { long tick = (long)((when?.Invoke(flight) ?? Morning(flight.System, flight.System[body], Geography.Direction(latitude, longitude), sun * Math.PI / 180)) / FlightSession.TickSeconds); simulation["Clock"]!["TickCount"] = tick; save["startTick"] = tick; }
        // Nothing stands on water: there it has just come down, and swims.
        Vec3d spot = Geography.Direction(latitude, longitude); bool wet = height <= 0 && StartSpots.IsWater(flight.System[body], spot) && !Climate.IsFrozen(services.Content, flight.System[body], spot);
        if (wet) { var craft = save["crafts"]![0]!; craft["clamped"] = false; craft["afloat"] = true; }
        save["simulation"] = simulation.ToJsonString(); var arrived = FlightSession.Load(services.Content, save.ToJsonString()); if (wet) for (int i = 0; i < 2500; i++) arrived.Tick(); return arrived;
    }
    /// <summary>First time at which the sun climbs past a height, or sinks past it when that is given as a negative number; when it never does, the time at which it stands highest.</summary>
    private static double Morning(StarSystem system, CelestialBody body, Vec3d place, double elevation)
    {
        double way = elevation < 0 ? -1 : 1; double Miss(double t) => way * (SunHeight(system, body, place, t) - Math.Abs(elevation)); double day = Math.Abs(body.Rotation?.SiderealPeriodSeconds ?? 0) * 4, best = 0; const int steps = 7680;   // a world may turn several times between two sunrises
        for (int i = 1; i < steps; i++) { double t = day * i / steps; if (Miss(t - day / steps) < 0 && Miss(t) >= 0) return t; if (way * Miss(t) > way * Miss(best)) best = t; }
        return best;
    }
    private static double SunHeight(StarSystem system, CelestialBody body, Vec3d place, double t) => Math.Asin(Vec3d.Dot(body.Rotation?.ToParentRelative(place, t) ?? place, ToSun(system, body, t)));

    /// <summary>Turns the camera so many degrees to the right of the sun, or of north.</summary>
    private static void FromSun(FlightScreen screen, double degrees, double distance, double pitch, bool north0 = false)
    {
        var flight = screen.Session; double t = flight.Clock.CurrentSeconds; Vec3d up = flight.Telemetry.Up, sun = ToSun(flight.System, flight.Vessel.Parent, t), east = Vec3d.Cross(flight.Vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY, up).Normalized(), north = Vec3d.Cross(up, east);
        screen.Camera.Yaw = (north0 ? 0 : -Math.Atan2(Vec3d.Dot(sun, east), Vec3d.Dot(sun, north))) - degrees * Math.PI / 180; screen.Camera.Distance = distance; screen.Camera.Pitch = pitch * Math.PI / 180; screen.Hud.Visible = false;
    }
    /// <summary>Comes down on throttle alone, as the coach in the cockpit would have it.</summary>
    private static void Settle(FlightSession flight, double until)
    {
        for (int i = 0; i < 60000 && flight.Vessel.Mode != VesselMode.Landed; i++)
        {
            var t = flight.Telemetry; if (t.AltitudeTerrain <= until) return; double gravity = flight.Vessel.Parent.GravitationalParameter / t.Position.LengthSquared, brake = t.MaxThrustNewtons / t.MassKg - gravity;
            double wanted = -Math.Min(80, 1.5 + Math.Sqrt(.7 * Math.Max(.1, brake) * Math.Max(0, t.AltitudeTerrain - 12))); flight.Controls.Throttle = Math.Clamp((gravity + 2 * (wanted - t.VerticalSpeed)) / Math.Max(.1, t.MaxThrustNewtons / t.MassKg), 0, 1); flight.Tick();
        }
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> GroundScenes()
    {
        void Hold(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        FlightScreen At(GameServices s, bool crewed, string body, double latitude, double longitude, double sun, double turn, double distance, double pitch, bool compass)
        {
            var screen = new FlightScreen(s, Visiting(s, crewed ? Ferry(s) : Probe(s), body, latitude, longitude, sun)); for (int i = 0; i < 5; i++) screen.FixedTick(); FromSun(screen, turn, distance, pitch, compass); return screen;
        }
        // Sun: its height in degrees, negative in the evening. Turn: how far to the right of the sun the camera looks, or of north where there is a skyline to see.
        CaptureScene Landed(string name, string body, double latitude, double longitude, double sun, double turn, double distance = 17, double pitch = 7, bool crewed = false, bool compass = false) =>
            new("landed-" + name, s => At(s, crewed, body, latitude, longitude, sun, turn, distance, pitch, compass), Hold, 12);
        yield return Landed("luna", "Luna", 15, 0, 16, 125, crewed: true);
        yield return Landed("luna-against", "Luna", 15, 0, 16, 25, crewed: true);
        yield return Landed("luna-heel", "Luna", 0, 90, 20, 140, crewed: true);
        yield return Landed("luna-rim", "Luna", 5, -30, 14, 110, crewed: true);
        yield return Landed("luna-crater", "Luna", -26.77, 23.54, 24, 210, 22, 3, crewed: true, compass: true);
        // At sea, where most first flights end: a capsule under its canopy, and what is left of a rocket.
        CaptureScene Swims(string name, double distance, double pitch, params DesignPart[] parts) => new("afloat-" + name, s =>
        {
            var screen = new FlightScreen(s, Visiting(s, new("swimmer", "Swimmer", parts), "Terra", 0, 139.2, 24)); FromSun(screen, 130, distance, pitch); return screen;
        }, Hold, 12);
        yield return Swims("capsule", 7, 8, new("pod", "command-S"), new("shield", "shield-S", "pod"), new("chute", "chute-S", "pod", DesignSocket.Top));
        yield return Swims("rocket", 20, 9, new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("t", "tank-S-long", "pod"), new("t2", "tank-S-long", "t"), new("e", "vacuum-S", "t2"));
        // A capsule that let go of its last stage just before the water and came down on it.
        yield return new("afloat-stage", s =>
        {
            var flight = Visiting(s, new("swimmer", "Swimmer", [new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("d", "decoupler-S", "pod"), new("t", "tank-S-short", "d")]), "Terra", 0, 139.2, 24); var v = flight.Vessel; var craft = flight.Active.Loadout;
            craft.State = craft.State with { Tanks = [.. craft.State.Tanks.Select(x => x with { MassKg = 0 })] }; flight.Controller.SetMassProperties(v, craft.Mass()); flight.Controller.SwitchToPhysics(v); flight.Controller.MoveApart(v, null, flight.Telemetry.Up * 300);
            QuatD upright = QuatD.FromToRotation(Vec3d.UnitY, flight.Telemetry.Up); flight.Controller.SetAttitude(v, upright, upright.Conjugate().Rotate(v.Parent.Rotation!.Value.AngularVelocity)); flight.Deploy("chute");
            for (int i = 0; i < 9000 && flight.Telemetry.AltitudeTerrain > 60; i++) flight.Tick(); flight.Stage(); for (int i = 0; i < 3000; i++) flight.Tick();
            var screen = new FlightScreen(s, flight); FromSun(screen, 130, 9, 10); return screen;
        }, Hold, 12);
        yield return Landed("rust", "Rust", 9, 60, 28, 120);
        yield return Landed("rust-canyon", "Rust", -23.31, 108.37, -55, 255, 24, 3, compass: true);
        yield return Landed("rust-dunes", "Rust", -45.4, 112.6, -28, 80, 24, 3, compass: true);
        yield return Landed("rust-dusk", "Rust", 9, 60, -9, 70);
        yield return Landed("rime", "Rime", -42, 64, 24, 120);
        yield return Landed("rime-rink", "Rime", 12, -100, 24, 60);
        yield return Landed("cinder", "Cinder", 8, -118, 20, 120);
        yield return Landed("cinder-scarp", "Cinder", -20.67, 60.42, 16, 225, 22, 2, compass: true);
        yield return Landed("murk", "Murk", 27.51, 129.03, 30, 210, 22, 4, compass: true);
        yield return Landed("murk-flats", "Murk", -6.03, -164.95, 30, 100, 24, 8, compass: true);
        yield return Landed("veil", "Veil", 38, -145, 40, 120);
        yield return Landed("forge", "Forge", -34.17, 130.85, 25, 135, 22, 4, compass: true);
        yield return Landed("forge-summit", "Forge", 14, 23.5, 25, 100, 22, 5, compass: true);
        yield return Landed("pebble", "Pebble", 0, -90, 25, 120);
        yield return Landed("dray", "Dray", 14, 14, 25, 120);
        yield return Landed("anvil", "Anvil", -17, 45, 25, 120);
        yield return Landed("morsel", "Morsel", 0, 0, 25, 120);
        yield return Landed("waif", "Waif", -25, 145, 25, 120);
        yield return Landed("hush", "Hush", 18, 168, 25, 120);
        // Worlds of other suns, from where they are at their best: the bearing is that of the view, and height of the sun is what the hour is chosen by.
        CaptureScene Far(string name, string body, double latitude, double longitude, double sun, double bearing, double distance, double pitch) => new(name, s => At(s, false, body, latitude, longitude, sun, bearing, distance, pitch, true), Hold, 12);
        // The three sorts of country on a world that always turns the same face to its sun, and the edge of the ice.
        yield return Far("teatime-ring", "Teatime", 37.628, -84.660, 3, 70, 24, 4); yield return Far("teatime-woods", "Teatime", -34, -84, 3, 102, 24, 3); yield return Far("teatime-noon", "Teatime", 2, 5, 85, 60, 22, 6); yield return Far("teatime-ice", "Teatime", 25, -93, 3, 100, 24, 4);
        // The same at night, looking to where the middle of the galaxy stands so many degrees high, turned aside a little.
        // Piccadilly and Land's End, by day.
        yield return Far("haymarket", "Haymarket", -9.8, -85.3, 18, 250, 22, 5); yield return Far("busker", "Busker", 10, 72, 15, 270, 24, 3); yield return Far("last-train", "Last Train", 1, -69.5, 50, 318, 30, 6);
        yield return Far("mizzle", "Mizzle", -26.6, 63.4, 40, 60, 20, 5); yield return Far("mizzle-fjord", "Mizzle", -27, 64.75, 30, 60, 1200, 10); yield return Far("longships", "Longships", 24.52, 2.2, 25, 130, 24, 5); yield return Far("lantern", "Lantern", 4, 70, 25, 270, 24, 3); yield return Far("doldrum", "Doldrum", 0, 0, 12, 120, 20, 4);
        CaptureScene Night(string name, string body, double latitude, double longitude, double high, double aside, double distance, double pitch) => new(name, s => ByNight(s, body, latitude, longitude, high, aside, distance, pitch), Hold, 12);
        // And by night, each turned to the middle of its galaxy.
        yield return Night("haymarket-night", "Haymarket", -9.8, -85.3, 35, 8, 20, -10); yield return Night("last-train-night", "Last Train", 8, -50, 30, 8, 20, -10); yield return Night("longships-night", "Longships", 24.4, 2.2, 38, 0, 20, -14); yield return Night("lantern-night", "Lantern", -10, 20, 34, 0, 20, -10); yield return Night("doldrum-night", "Doldrum", 14, -20, 20, 0, 20, 3);
        yield return new("night", s => { var w = (Environment.GetEnvironmentVariable("SPACE_NIGHT") ?? "Longships,24.8,-3,35,10,20,-8").Split(','); double N(int i) => double.Parse(w[i], System.Globalization.CultureInfo.InvariantCulture); return ByNight(s, w[0], N(1), N(2), N(3), N(4), N(5), N(6)); }, Hold, 12);
        FlightScreen ByNight(GameServices s, string body, double latitude, double longitude, double high, double aside, double distance, double pitch)
        {
            double bearing = 0; var world = WorldWith(s, body); var (galaxy, place) = Heavens.Of(s.Content, world)!.Value; Vec3d way = (galaxy.Middle - galaxy.At(place)).Normalized();
            var screen = new FlightScreen(s, Visiting(s, Probe(s), body, latitude, longitude, 0, 0, f =>
            {
                var here = f.System[body]; Vec3d ground = Geography.Direction(latitude, longitude); double day = Math.Abs(here.Rotation?.SiderealPeriodSeconds ?? 40000), best = double.PositiveInfinity, at = 0;
                for (int i = 0; i < 40000; i++)
                {
                    double t = day * i / 400; Vec3d up = here.Rotation?.ToParentRelative(ground, t) ?? ground; double miss = Math.Abs(Math.Asin(Vec3d.Dot(up, way)) * 180 / Math.PI - high) + (SunHeight(f.System, here, ground, t) > -.3 ? 1000 : 0) + i * 1e-3; if (miss >= best) continue;
                    best = miss; at = t; Vec3d east = Vec3d.Cross(here.Rotation?.SpinAxis ?? Vec3d.UnitY, up).Normalized(), north = Vec3d.Cross(up, east); bearing = Math.Atan2(Vec3d.Dot(way, east), Vec3d.Dot(way, north)) * 180 / Math.PI;
                }
                return at;
            })); for (int i = 0; i < 5; i++) screen.FixedTick(); FromSun(screen, bearing + aside, distance, pitch, true); return screen;
        }
        // Anywhere: SPACE_LAND = body, latitude, longitude, height of the sun, bearing of the view, distance and height of the camera.
        yield return new("landed", s =>
        {
            var w = (Environment.GetEnvironmentVariable("SPACE_LAND") ?? "Luna,15,0,16,270,17,7").Split(','); double N(int i) => double.Parse(w[i], System.Globalization.CultureInfo.InvariantCulture); return At(s, w[0] == "Luna", w[0], N(1), N(2), N(3), N(4), N(5), N(6), true);
        }, Hold, 12);
        // The same descent, stopped at different heights. Each picture should hold what the one before it promised.
        foreach (int height in new[] { 2000, 1000, 500, 250, 120, 60, 30, 12, 0 })
            yield return new($"descent-luna-{height}", s =>
            {
                double longitude = 0; var system = s.Content.Get<WorldDefinition>("systems", "sol").Build(); var luna = system["Luna"]; const double latitude = 6; double best = double.PositiveInfinity;
                for (double at = -180; at < 180; at += .25) { double h = SunHeight(system, luna, Geography.Direction(latitude, at), 0), miss = Math.Abs(h - .30); if (miss < best && SunHeight(system, luna, Geography.Direction(latitude, at), 3000) > h) { best = miss; longitude = at; } }
                var screen = new FlightScreen(s, Visiting(s, Ferry(s), "Luna", latitude, longitude, 0, 2000)); screen.Session.Stage(); Settle(screen.Session, height + 2); if (height == 0) for (int i = 0; i < 200; i++) screen.FixedTick(); FromSun(screen, 130, 20, height > 100 ? 24 : 16); return screen;
            }, Hold, 6);
    }
}
