using System;
using System.Diagnostics;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;
namespace Demo.Sandbox;
internal static class MissionVerification
{
    internal static object Run(bool log = false)
    {
        var catalog = SandboxSession.LoadCatalog();
        var design = catalog.Assemble(PartSize.S, EngineRole.Starter, 3, true, PartSize.M, EngineRole.HeavyLift, 2).WithLandingGear(catalog);
        var f = new SandboxSession(FlightStart.Surface, blueprint: design);
        f.BeginMission();
        var watch = Stopwatch.StartNew(); int calls = 0; bool deorbited = false;
        MissionPhase last = MissionPhase.Launch;
        while (f.Mission!.Phase is not (MissionPhase.Complete or MissionPhase.Failed) && f.Clock.CurrentSeconds < 6000 && calls < 400000)
        {
            var state = f.Ship.ParentRelativeState(f.Clock.CurrentSeconds);
            var radial = state.Position.Normalized();
            double vr = Vec3d.Dot(state.Velocity, radial);
            var east = Vec3d.Cross(Vec3d.UnitY, radial).Normalized();
            double vt = Vec3d.Dot(state.Velocity, east), radius = state.Position.Length;
            switch (f.Mission.Phase)
            {
                case MissionPhase.Launch:
                case MissionPhase.Orbit:
                    if (f.ActiveFuel < .001 && f.Craft.CanSeparate) f.Stage();
                    double gravity = f.Ship.Parent.GravitationalParameter / (radius * radius);
                    double circular = Math.Sqrt(f.Ship.Parent.GravitationalParameter / radius);
                    double targetVt = Math.Clamp((f.Altitude - 5000) / 35, 0, circular);
                    double targetVr = Math.Clamp((120000 - f.Altitude) * .012, -150, 500);
                    double up = gravity - vt * vt / radius + (targetVr - vr) * .08;
                    double forward = (targetVt - vt) * .08;
                    f.Direction = BurnDirection.Pitch;
                    f.PitchDegrees = Math.Clamp(Math.Atan2(up, Math.Max(0, forward)) * 180 / Math.PI, -90, 90);
                    f.Throttle = Math.Clamp(Math.Sqrt(up * up + forward * forward) / (f.MaximumThrust / f.Ship.MassKg), 0, 1);
                    f.RequestedWarp = 10;
                    break;
                case MissionPhase.Coast:
                    f.Coast(); f.RequestedWarp = 100;
                    break;
                case MissionPhase.Return:
                    var orbit = OrbitalMechanics.FromStateVectors(state.Position, state.Velocity, f.Ship.Parent.GravitationalParameter, f.Clock.CurrentSeconds);
                    if (!deorbited && orbit.PeriapsisRadius - f.Ship.Parent.Radius > 15000)
                    { f.Direction = BurnDirection.Retrograde; f.Throttle = .5; f.RequestedWarp = 10; }
                    else
                    {
                        deorbited = true;
                        if (f.Altitude < 8000) { f.LandingAssist = true; f.RequestedWarp = 1; }
                        else { f.Coast(); f.RequestedWarp = 100; }
                    }
                    break;
            }
            f.Tick(); calls++;
            if (log && (f.Mission.Phase != last || calls % 2000 == 0))
                Console.WriteLine($"mission {f.Mission.Phase}: t={f.Clock.CurrentSeconds:F1} alt={f.Altitude:F0} vr={vr:F1} vt={vt:F1} fuel={f.Fuel:F0} throttle={f.Throttle:F2} stages={f.StageCount}");
            if (f.Mission.Phase != last)
            {
                string save = f.Save(); f = SandboxSession.Load(save);
                if (f.Save() != save) throw new InvalidOperationException("Mission transition reload differs.");
                last = f.Mission!.Phase;
            }
        }
        if (f.Mission.Phase != MissionPhase.Complete)
            throw new InvalidOperationException($"Mission flight did not complete: {f.Mission.Phase}, t={f.Clock.CurrentSeconds}, altitude={f.Altitude}, fuel={f.Fuel}, {f.Status}");
        return new { mission = f.Mission.Phase.ToString(), simulationSeconds = f.Clock.CurrentSeconds, calls,
            headlessElapsedMilliseconds = watch.Elapsed.TotalMilliseconds, f.StageCount, f.Fuel, touchdownSpeed = f.Ship.TouchdownSpeed,
            peakAltitude = f.Mission.MaximumAltitude, contactPoints = f.Ship.GroundContactPoints.Count, graphicsMeasured = false };
    }
}
