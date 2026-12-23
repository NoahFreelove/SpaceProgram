using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Screens;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;

namespace Game.Client.Capture;

/// <summary>The sea from beside a hull up to orbit, on every world that has one.</summary>
internal static partial class CaptureScenes
{
    private static readonly DesignPart[] Capsule = [new("pod", "command-S"), new("shield", "shield-S", "pod"), new("chute", "chute-S", "pod", DesignSocket.Top)];
    private static readonly DesignPart[] SpentRocket = [new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("t", "tank-S-long", "pod"), new("t2", "tank-S-long", "t"), new("e", "vacuum-S", "t2")];

    /// <summary>One that comes apart in the water, so that its pieces lie next to each other.</summary>
    private static readonly DesignPart[] Raft = [new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("split", "decoupler-S", "pod"), new("t", "tank-S-long", "split"), new("split2", "decoupler-S", "t"), new("t2", "tank-S-long", "split2"), new("e", "vacuum-S", "t2")];
    /// <summary>A craft in the water, with the camera so many degrees to the right of the sun.</summary>
    /// <param name="hours">How much later than the first such morning: other weather.</param>
    private static FlightScreen AtSea(GameServices s, string body, double latitude, double longitude, double sun, double turn, double distance, double pitch, DesignPart[]? parts = null, double seconds = 0, double hours = 0)
    {
        (latitude, longitude) = OpenWater(s, body, latitude, longitude); var flight = Visiting(s, new("swimmer", "Swimmer", parts ?? Capsule), body, latitude, longitude, sun, 0, hours == 0 ? null : f => Morning(f.System, f.System[body], Geography.Direction(latitude, longitude), sun * Math.PI / 180) + hours * 3600);
        if (parts == Raft) { while (flight.Active.Loadout.RemainingStages.Count > 0 && flight.Crafts.Count < 3) { flight.Stage(); for (int i = 0; i < 150; i++) flight.Tick(); } Console.WriteLine($"{flight.Crafts.Count} hulls"); }
        for (int i = 0; i < seconds / FlightSession.TickSeconds; i++) flight.Tick(); var screen = new FlightScreen(s, flight); FromSun(screen, turn, distance, pitch); return screen;
    }

    /// <summary>The nearest place where the sea is open and at least 25 m deep, searched in rings.</summary>
    private static (double Latitude, double Longitude) OpenWater(GameServices s, string body, double latitude, double longitude)
    {
        var world = Visiting(s, new("swimmer", "Swimmer", Capsule), body, latitude, longitude, 30).System[body]; if (world.SeaLevelAltitude is not { } sea) throw new InvalidOperationException($"{body} has no sea.");
        for (int ring = 0; ring < 90; ring++) for (int i = 0; i < Math.Max(1, ring * 6); i++)
        {
            double turn = 2 * Math.PI * i / Math.Max(1, ring * 6), lat = latitude + ring * Math.Sin(turn), lon = longitude + ring * Math.Cos(turn) / Math.Max(.1, Math.Cos(latitude * Math.PI / 180)); if (Math.Abs(lat) > 89) continue;
            Vec3d direction = Geography.Direction(lat, lon); if ((world.Terrain?.HeightAt(direction) ?? 0) < sea - 25 && !Climate.IsFrozen(s.Content, world, direction)) { if (ring > 0) Console.WriteLine($"{body}: open water at {lat:0.00}, {lon:0.00}"); return (lat, lon); }
        }
        throw new InvalidOperationException($"No open water on {body}.");
    }

    /// <summary>A craft on its way down to the sea, somewhere the sun has the wanted height at the start of time.</summary>
    private static FlightScreen Falling(GameServices s, string body, double latitude, double sun, double height, DesignPart[] parts)
    {
        var world = Visiting(s, new("swimmer", "Swimmer", Capsule), body, latitude, 0, 30).System; double best = 0, least = double.PositiveInfinity;
        for (double lon = -180; lon < 180; lon += 1.5)
        {
            Vec3d d = Geography.Direction(latitude, lon); if ((world[body].Terrain?.HeightAt(d) ?? 0) > (world[body].SeaLevelAltitude ?? 0) - 25 || Climate.IsFrozen(s.Content, world[body], d)) continue;
            double miss = Math.Abs(SunHeight(world, world[body], d, 0) * 180 / Math.PI - sun); if (miss < least) (least, best) = (miss, lon);
        }
        return new(s, Visiting(s, new("swimmer", "Swimmer", parts), body, latitude, best, 0, height));
    }
    private static readonly DesignPart[] Hopper = [new("pod", "command-S"), new("t", "tank-S", "pod"), new("e", "starter-S", "t")];
    /// <summary>Keeps a craft at a height over the water on throttle alone.</summary>
    private static void Hover(FlightSession flight, double height)
    {
        var t = flight.Telemetry; double gravity = flight.Vessel.Parent.GravitationalParameter / t.Position.LengthSquared, wanted = Math.Clamp((height - t.AltitudeTerrain) * .6, -12, 6);
        flight.Controls.Throttle = Math.Clamp((gravity + 2.5 * (wanted - t.VerticalSpeed)) / Math.Max(.1, t.MaxThrustNewtons / t.MassKg), 0, 1);
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> SeaScenes() => Weighed(SeaSceneList());
    private static IEnumerable<CaptureScene> SeaSceneList()
    {
        void Hold(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        // Coming down on the sea: world, latitude, height of the sun, height to fall from, turn from the sun, distance, pitch, craft, seconds after the splash. A hopper stays above the water on its engine.
        yield return new("sea-splash", s =>
        {
            var w = (Environment.GetEnvironmentVariable("SPACE_SEA") ?? "Terra,0,34,6,110,13,8,capsule,.5").Split(','); double N(int i, double none = 0) => i < w.Length ? double.Parse(w[i], CultureInfo.InvariantCulture) : none;
            string craft = w.Length > 7 ? w[7] : "capsule"; bool hopper = craft == "hopper"; var screen = Falling(s, w[0], N(1), N(2), hopper ? 60 : N(3), hopper ? Hopper : craft == "rocket" ? SpentRocket : Capsule); var flight = screen.Session; bool down = false;
            flight.EventRaised += e => down |= e.Kind is FlightEventKind.Splashdown or FlightEventKind.Destroyed; if (hopper) flight.Stage();
            for (int i = 0; i < 40000 && !down && (!hopper || i < 700); i++) { if (hopper) Hover(flight, N(3)); screen.FixedTick(); } Console.WriteLine($"{(down ? "down" : "up")} after {flight.Clock.CurrentSeconds:0.0} s at {flight.Telemetry.AltitudeTerrain:0.0} m, {flight.Active.Condition}");
            for (int i = 0; i < (N(8) - .24) / FlightSession.TickSeconds; i++) { if (hopper) Hover(flight, N(3)); screen.FixedTick(); } FromSun(screen, N(4), N(5), N(6)); return screen;
        }, (screen, _) => { var f = (FlightScreen)screen; if (f.Session.Active.Loadout.FuelKg > 0) Hover(f.Session, double.Parse((Environment.GetEnvironmentVariable("SPACE_SEA") ?? "0,0,0,6").Split(',')[3], CultureInfo.InvariantCulture)); f.FixedTick(); }, 12);
        // One place from two metres up to orbit: every picture has to go on where the one before it ends.
        foreach (var (name, distance, pitch) in new[] { ("2", 6.0, 12.0), ("10", 26, 20), ("50", 110, 27), ("200", 400, 30), ("1000", 2000, 30), ("3000", 6000, 30), ("8000", 16000, 30), ("30000", 60000, 30), ("120000", 200000, 37) })
            yield return new("sea-rise-" + name, s => AtSea(s, "Terra", 0, 139.2, 34, 60, distance, pitch), Hold, 12);
        // Any sea at all: world, latitude, longitude, height of the sun, turn from it, distance, pitch, craft, seconds later, hours later.
        yield return new("sea", s =>
        {
            var w = (Environment.GetEnvironmentVariable("SPACE_SEA") ?? "Terra,0,139.2,24,130,7,8").Split(','); double N(int i, double none = 0) => i < w.Length ? double.Parse(w[i], CultureInfo.InvariantCulture) : none;
            return AtSea(s, w[0], N(1), N(2), N(3), N(4), N(5), N(6), w.Length > 7 ? w[7] switch { "rocket" => SpentRocket, "raft" => Raft, _ => Capsule } : Capsule, N(8), N(9));
        }, Hold, 12);
    }
}
