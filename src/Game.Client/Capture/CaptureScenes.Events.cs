using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Core.Flight;

namespace Game.Client.Capture;

/// <summary>The universe events, each at its moment.</summary>
internal static partial class CaptureScenes
{
    /// <summary>A session seen from a camera that follows a body instead of a craft.</summary>
    private sealed class OrreryScreen(GameServices services, FlightSession session, string body, double distance, double yaw, double pitch) : IScreen
    {
        private readonly FlightView _view = new(services);
        public void Render(double alpha)
        {
            var camera = new FlightCamera { Focus = session.System[body].AbsolutePosition(session.Clock.CurrentSeconds), Distance = distance, Yaw = yaw, Pitch = pitch };
            _view.Draw(session, camera, alpha, map: false); _view.Finish();
        }
        public void Dispose() => _view.Dispose();
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> EventScenes()
    {
        // Reaching an event can take half a minute of simulation. While working on one, SPACE_EVENT_CACHE names a folder that remembers the way there.
        FlightSession Reach(GameServices services, LaunchKind launch, string set, string moment, Func<FlightSession, bool> until, long finest = 1, double after = 0)
        {
            string? memory = Environment.GetEnvironmentVariable("SPACE_EVENT_CACHE") is { Length: > 0 } folder ? Path.Combine(folder, $"{set}-{moment}.json") : null;
            if (memory is not null && File.Exists(memory)) return FlightSession.Load(services.Content, File.ReadAllText(memory));
            var flight = FlightScreen.StockFlight(services, launch); flight.AddEvents(set);
            for (int guard = 0; guard < 4000000 && !until(flight); guard++) { flight.RequestedWarp = flight.Controller.Vessels.Count > 1 || flight.Bodies.NBodyWindows.Count > 0 ? finest : 1000000; flight.Tick(); }
            // From the moment itself on, as fast as still lands within a few ticks of the time asked for.
            for (double goal = flight.Clock.CurrentSeconds + after; goal - flight.Clock.CurrentSeconds is > .03 and var left;) { flight.RequestedWarp = (long)Math.Pow(10, Math.Clamp(Math.Floor(Math.Log10(left / .06)), 0, 6)); flight.Tick(); }
            flight.RequestedWarp = 1; if (memory is not null) File.WriteAllText(memory, flight.Save()); return flight;
        }
        FlightScreen Stage(GameServices services, LaunchKind launch, string set, Func<FlightSession, bool> until, Action<FlightScreen> frame, long finest = 1, string moment = "", double after = 0)
        {
            var screen = new FlightScreen(services, Reach(services, launch, set, moment, until, finest, after)); screen.FixedTick(); frame(screen); return screen;
        }
        void Tick(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        Vessel? Rock(FlightSession f) => f.Controller.Vessels.FirstOrDefault(v => !f.Crafts.Any(c => c.VesselName == v.Name));
        double RockAltitude(FlightSession f) => Rock(f) is { } r ? r.ParentRelativeState(f.Clock.CurrentSeconds).Position.Length - r.Parent.Radius : double.MaxValue;
        // The camera looks along -Z of its yaw; heading is where it looks, clockwise from north.
        void Look(FlightScreen s, double heading, double pitch, double distance) { s.Camera.Yaw = -heading * Math.PI / 180; s.Camera.Pitch = pitch * Math.PI / 180; s.Camera.Distance = distance; }

        CaptureScene Bolide(string name, Func<FlightSession, bool> until, double heading, double pitch, double after = 0, double distance = 60) =>
            new("bolide-" + name, s => Stage(s, LaunchKind.Pad, "first-light", until, f => { f.Hud.Visible = false; Look(f, heading, pitch, distance); }, moment: name, after: after), Tick, 4);
        bool Struck(FlightSession f) => f.System["Terra"].Craters.Count > 0;
        yield return Bolide("1", f => RockAltitude(f) < 52000, 162, -40);
        yield return Bolide("2", f => RockAltitude(f) < 34000, 180, -46);
        yield return Bolide("3", f => RockAltitude(f) < 13000, 339, -14);
        yield return Bolide("4", Struck, 339, -9, 1);
        yield return Bolide("5", Struck, 339, -12, 12);
        yield return Bolide("6", Struck, 339, -16, 100);
        yield return Bolide("8", Struck, 339, -16, 700);
        yield return Bolide("7", Struck, 339, -16, 260);

        // Seen from a body rather than from a craft; the map view's exposure would hide faint gas, so this draws as in flight.
        CaptureScene Orrery(string name, string set, string moment, Func<FlightSession, bool> until, string body, double distance, double yaw, double pitch, double after = 0) =>
            new(name, s => new OrreryScreen(s, Reach(s, LaunchKind.Orbit, set, moment, until, 100, after), body, distance, yaw, pitch), null, 6);
        Vec3d Hole(FlightSession f) => f.System.Bodies.FirstOrDefault(b => b.Name == "Visitor") is { } v ? v.AbsolutePosition(f.Clock.CurrentSeconds) : new(1e30, 0, 0);
        double ToLuna(FlightSession f) => (Hole(f) - f.System["Luna"].AbsolutePosition(f.Clock.CurrentSeconds)).Length;
        bool Broken(FlightSession f) => f.Bodies.DebrisFields.Count > 0;
        yield return Orrery("visitor-far", "visitor", "open", f => f.Bodies.NBodyWindows.Count > 0, "Visitor", 9e6, .6, .3);
        yield return Orrery("visitor-near", "visitor", "near", f => ToLuna(f) < 2e6, "Visitor", 1.7e6, .6, .12);
        yield return Orrery("disruption-1", "visitor", "near", f => ToLuna(f) < 2e6, "Luna", 7.5e5, 2.2, .15);
        yield return Orrery("disruption-2", "visitor", "closest", f => ToLuna(f) < 1.05e6, "Luna", 7.5e5, 2.2, .15);
        yield return Orrery("disruption-3", "visitor", "leaving", f => f.System.Bodies.Any(b => b.Name == "Visitor") && f.Bodies.NBodyWindows.Count > 0 && ToLuna(f) > 3e7 && f.Clock.CurrentSeconds > 18084400, "Luna", 7.5e5, 2.2, .15);
        yield return Orrery("disruption-4", "visitor", "broken", Broken, "Luna Minor", 9e5, 2.2, .15, 0);
        yield return Orrery("disruption-5", "visitor", "hour", Broken, "Luna Minor", 3.2e6, 2.2, .3, 1500);
        yield return Orrery("disruption-6", "visitor", "hours", Broken, "Terra", 2.6e7, .6, .6, 9000);
        yield return Orrery("disruption-7", "visitor", "days", Broken, "Terra", 2.6e7, .6, .6, 60000);
        yield return Orrery("disruption-8", "visitor", "months", Broken, "Terra", 2.6e7, .6, .45, 1500000);
        yield return Orrery("ring-goliath-1", "ring-maker", "eve", _ => true, "Morsel", 1.6e5, 2.2, .15, 214500);
        yield return Orrery("ring-goliath-2", "ring-maker", "hours", Broken, "Goliath", 5.2e7, .6, .4, 12000);
        yield return Orrery("ring-goliath-3", "ring-maker", "months", Broken, "Goliath", 5.2e7, .6, .4, 3000000);
    }
}
