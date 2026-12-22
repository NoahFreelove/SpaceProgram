using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Client.Screens;
using Game.Core.Flight;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> InterfaceScenes()
    {
        void Fly(IScreen screen, int _) { var s = (FlightScreen)screen; Ascend(s.Session); s.FixedTick(); }
        yield return new("hud-ascent", s => StageFlight(s, LaunchKind.Pad, 2600, Ascend, f =>
        {
            f.Camera.Distance = 40; f.Hud.ObjectivesTitle = "First light";
            f.Hud.Objectives = [("Clear the tower", true), ("Reach 10 km", true), ("Put the apoapsis above 70 km and coast out of the atmosphere", false), ("Come home in one piece", false)];
            f.Hud.Say(new("Ines Okafor", "Trajectory is nominal. Keep the nose just above the prograde mark and let the engines do the arguing.", "Flight Director"));
        }), Fly);
        yield return new("hud-pad", s => StageFlight(s, LaunchKind.Pad, 0, null, f => f.Hud.Coach!.Enabled = true));
        yield return new("hud-orbit", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            f.Camera.Distance = 28; f.Camera.Pitch = .35; var flight = f.Session; flight.Target = "Luna"; flight.Plan.Add(new(flight.Clock.TickCount + 9000, new(612, 0, 40)));
            flight.Controls.Sas = SasMode.Prograde; for (int i = 0; i < 1200; i++) f.FixedTick(); flight.Controls.Rcs = true;
        }));
        yield return new("hud-landing", s => StageFlight(s, LaunchKind.Descent, 520, null, f => { f.Camera.Distance = 45; f.Session.Controls.Sas = SasMode.Retrograde; }), (screen, _) => ((FlightScreen)screen).FixedTick());
        yield return new("map-orbit", s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.ToggleMap(); }));
        yield return new("map-plan", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            var flight = f.Session; flight.Target = "Luna"; flight.Plan.Add(LunarTransfer(flight)); f.ToggleMap(); f.Map.SelectedNode = 0;
            f.Map.Frame(flight); f.Map.Camera.Pitch = .95; f.Map.Settle(4.2e7);
        }));
        yield return new("map-node", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            var flight = f.Session; flight.Plan.Add(new(flight.Clock.TickCount + 30000, new(180, 60, 0))); f.ToggleMap(); f.Map.SelectedNode = 0; f.Map.Frame(flight); f.Map.Camera.Pitch = .8; f.Map.Settle(5.2e6);
        }));
        yield return new("map-system", s => StageFlight(s, LaunchKind.Orbit, 1, null, f =>
        {
            f.ToggleMap(); f.Map.FocusOn(f.Session, f.Session.System.Bodies.First(b => b.Parent is null).Name); f.Map.Frame(f.Session); f.Map.Camera.Pitch = .9; f.Map.Settle(f.Session.System.Bodies.Where(b => b.Orbit is not null && b.Parent!.Parent is null).Max(b => b.Orbit!.Value.SemiMajorAxis) * 2.1);
        }));
        foreach (var (name, heading, pitch, roll) in new[] { ("level-east", 90, 5, 0), ("banked", 40, 25, 35), ("inverted", 200, -20, 170), ("zenith", 0, 88, 0), ("dive", 300, -62, -60) })
            yield return new("navball-" + name, s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Session.Controls.Sas = SasMode.Off; f.Session.Target = "Luna"; Turn(f.Session, heading, pitch, roll); f.Camera.Distance = 30; f.Camera.Pitch = .4; }), (screen, _) => ((FlightScreen)screen).FixedTick());
    }

    /// <summary>A burn in the next hour that reaches Luna, found by trying departure times with the game's own predictor.</summary>
    private static PlannedManeuver LunarTransfer(FlightSession flight)
    {
        var orbit = flight.Telemetry.Orbit!.Elements; var parent = flight.Vessel.Parent; var moon = flight.System.Bodies.First(b => b.Name == "Luna"); double far = moon.Orbit!.Value.SemiMajorAxis, r = orbit.SemiMajorAxis;
        double boost = Math.Sqrt(orbit.GravitationalParameter * (2 / r - 2 / (r + far))) - Math.Sqrt(orbit.GravitationalParameter / r); PlannedManeuver? best = null; double closest = double.PositiveInfinity;
        for (int i = 1; i <= 120; i++)
        {
            var node = new PlannedManeuver(flight.Clock.TickCount + (long)(orbit.Period * i / 120 / flight.Clock.FixedDeltaTime), new(boost, 0, 0)); var plan = TrajectoryPlan.Predict(flight.System, parent, orbit, flight.Clock, [node]);
            if (plan.Legs.FirstOrDefault(l => l.Body == moon) is { } there && there.Leg.Elements.PeriapsisRadius is var low && low > moon.Radius * 1.2 && low < closest) { closest = low; best = node; }
        }
        return best ?? new(flight.Clock.TickCount + 30000, new(boost, 0, 0));
    }

    /// <summary>Puts the craft at a heading, pitch and roll in degrees.</summary>
    internal static void Turn(FlightSession flight, double heading, double pitch, double roll)
    {
        var t = flight.Telemetry; double h = heading * Math.PI / 180, p = pitch * Math.PI / 180;
        Vec3d nose = (t.North * Math.Cos(h) + t.East * Math.Sin(h)) * Math.Cos(p) + t.Up * Math.Sin(p), right = t.East * Math.Cos(h) - t.North * Math.Sin(h);
        var level = QuatD.FromToRotation(Vec3d.UnitY, nose); Vec3d x = level.Rotate(Vec3d.UnitX); double twist = Math.Atan2(Vec3d.Dot(Vec3d.Cross(x, right), nose), Vec3d.Dot(x, right)) + roll * Math.PI / 180;
        flight.Controller.SetAttitude(flight.Vessel, (QuatD.FromAxisAngle(nose, twist) * level).Normalized(), Vec3d.Zero);
    }
}
