using System;
using System.Collections.Generic;
using Engine.Core;
using Game.Client.Screens;
using Game.Core.Flight;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>Starts a stock flight, runs a pilot for a number of ticks, then frames the shot.</summary>
    internal static FlightScreen StageFlight(GameServices services, LaunchKind launch, int ticks, Action<FlightSession>? pilot = null, Action<FlightScreen>? frame = null)
    {
        var screen = new FlightScreen(services, FlightScreen.StockFlight(services, launch));
        for (int i = 0; i < ticks; i++) { pilot?.Invoke(screen.Session); screen.FixedTick(); }
        frame?.Invoke(screen);
        return screen;
    }

    internal static void Ascend(FlightSession flight)
    {
        var t = flight.Telemetry; flight.Controls.Throttle = 1;
        double pitch = t.AltitudeDatum < 800 ? 90 : Math.Max(2, 90 - 88 * Math.Pow((t.AltitudeDatum - 800) / 45000, .55)), rad = pitch * Math.PI / 180;
        Vec3d local = t.Orientation.Conjugate().Rotate(t.Up * Math.Sin(rad) + t.East * Math.Cos(rad)), w = t.AngularVelocityBody;
        if (t.AltitudeTerrain > 60)
        { flight.Controls.Pitch = Math.Clamp(local.Z * 4 - w.X * 6, -1, 1); flight.Controls.Yaw = Math.Clamp(-local.X * 4 - w.Z * 6, -1, 1); }
        if (t.StageFuelKg < 1e-6 && flight.Active.Loadout.HasNextStage) flight.Stage();
    }

    [CaptureGroup]
    private static IEnumerable<CaptureScene> FlightScenes()
    {
        // Each frame advances one tick so particles, plumes and smoothing look as they do in play.
        void Tick(IScreen screen, int _) { var s = (FlightScreen)screen; Ascend(s.Session); s.FixedTick(); }
        yield return new("pad", s => StageFlight(s, LaunchKind.Pad, 0));
        yield return new("liftoff", s => StageFlight(s, LaunchKind.Pad, 90, Ascend), Tick);
        yield return new("ascent", s => StageFlight(s, LaunchKind.Pad, 2200, Ascend, f => f.Camera.Distance = 40), Tick, 60);
        yield return new("orbit", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Camera.Distance = 28; f.Camera.Pitch = .35; }));
        yield return new("orbit-far", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Camera.Distance = 900000; f.Camera.Pitch = .5; }));
        yield return new("map", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => f.ToggleMap()));
    }
}
