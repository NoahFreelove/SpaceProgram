using System;
using System.Collections.Generic;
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
        foreach (var (name, heading, pitch, roll) in new[] { ("level-east", 90, 5, 0), ("banked", 40, 25, 35), ("inverted", 200, -20, 170), ("zenith", 0, 88, 0), ("dive", 300, -62, -60) })
            yield return new("navball-" + name, s => StageFlight(s, LaunchKind.Orbit, 1, null, f => { f.Session.Controls.Sas = SasMode.Off; f.Session.Target = "Luna"; Turn(f.Session, heading, pitch, roll); f.Camera.Distance = 30; f.Camera.Pitch = .4; }), (screen, _) => ((FlightScreen)screen).FixedTick());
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
