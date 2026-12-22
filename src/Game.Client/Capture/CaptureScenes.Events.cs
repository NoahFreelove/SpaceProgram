using System;
using System.Collections.Generic;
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
            _view.Draw(session, camera, alpha, map: true); _view.Finish();
        }
        public void Dispose() => _view.Dispose();
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> EventScenes()
    {
        FlightScreen Stage(GameServices services, LaunchKind launch, string set, Func<FlightSession, bool> until, Action<FlightScreen> frame, long finest = 1)
        {
            var screen = new FlightScreen(services, FlightScreen.StockFlight(services, launch)); var flight = screen.Session; flight.AddEvents(set);
            for (int guard = 0; guard < 4000000 && !until(flight); guard++) { flight.RequestedWarp = flight.Controller.Vessels.Count > 1 || flight.Bodies.NBodyWindows.Count > 0 ? finest : 1000000; flight.Tick(); }
            flight.RequestedWarp = 1; screen.FixedTick(); frame(screen); return screen;
        }
        void Tick(IScreen screen, int _) => ((FlightScreen)screen).FixedTick();
        Vessel? Rock(FlightSession f) => f.Controller.Vessels.FirstOrDefault(v => !f.Crafts.Any(c => c.VesselName == v.Name));
        double RockAltitude(FlightSession f) => Rock(f) is { } r ? r.ParentRelativeState(f.Clock.CurrentSeconds).Position.Length - r.Parent.Radius : double.MaxValue;
        // The camera looks along -Z of its yaw; heading is where it looks, clockwise from north.
        void Look(FlightScreen s, double heading, double pitch, double distance) { s.Camera.Yaw = -heading * Math.PI / 180; s.Camera.Pitch = pitch * Math.PI / 180; s.Camera.Distance = distance; }

        yield return new("event-first-light", s => Stage(s, LaunchKind.Pad, "first-light", f => RockAltitude(f) < 62000, f => Look(f, 159, -38, 60)), Tick, 30);
        yield return new("event-first-light-over", s => Stage(s, LaunchKind.Pad, "first-light", f => RockAltitude(f) < 14000, f => Look(f, 339, -9, 60)), Tick, 60);
        yield return new("event-first-light-strike", s => Stage(s, LaunchKind.Pad, "first-light", f => RockAltitude(f) < 3000, f => Look(f, 339, -4, 60)), Tick, 130);
        yield return new("event-ring", s => new OrreryScreen(s, Stage(s, LaunchKind.Orbit, "ring-maker", f => f.Bodies.DebrisFields.Count > 0, _ => { }).Session, "Goliath", 5.2e7, .6, .3), null, 6);
        yield return new("event-luna-ring", s => new OrreryScreen(s, Stage(s, LaunchKind.Orbit, "visitor", f => f.Bodies.DebrisFields.Count > 0, _ => { }, 100).Session, "Terra", 1.7e7, .6, .35), null, 6);
        yield return new("event-visitor", s => new OrreryScreen(s, Stage(s, LaunchKind.Orbit, "visitor", f => f.System.Bodies.FirstOrDefault(b => b.Name == "Visitor") is { } v
            && (v.AbsolutePosition(f.Clock.CurrentSeconds) - f.System["Luna"].AbsolutePosition(f.Clock.CurrentSeconds)).Length < 2e6, _ => { }, 100).Session, "Luna", 5e6, .6, .3), null, 6);
    }
}
