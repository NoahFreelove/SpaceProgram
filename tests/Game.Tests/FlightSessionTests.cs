using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

public class FlightSessionTests
{
    /// <summary>Flies through player-equivalent input only: throttle, staging and pitch/yaw torque.</summary>
    private static void Steer(FlightSession flight, Vec3d direction)
    {
        var t = flight.Telemetry;
        Vec3d local = t.Orientation.Conjugate().Rotate(direction), w = t.AngularVelocityBody;
        // PD on the error of the nose (+Y); the pilot never touches orientation directly.
        flight.Controls.Pitch = Math.Clamp(local.Z * 4 - w.X * 6, -1, 1);
        flight.Controls.Yaw = Math.Clamp(-local.X * 4 - w.Z * 6, -1, 1);
        flight.Controls.Roll = Math.Clamp(-w.Y * 6, -1, 1);
    }

    private static FlightSession FlyToOrbit(Action<FlightSession>? eachTick = null)
    {
        var flight = TestWorld.Flight(); flight.Controls.Throttle = 1;
        for (int i = 0; i < 60 * 60 * 50; i++)
        {
            var t = flight.Telemetry; var orbit = t.Orbit;
            double altitude = t.AltitudeDatum;
            double pitch = altitude < 800 ? 90 : Math.Max(2, 90 - 88 * Math.Pow((altitude - 800) / 45000, .55));
            bool coasting = orbit is not null && orbit.ApoapsisAltitude > 90000 && altitude < 88000 && orbit.PeriapsisAltitude < 80000;
            Vec3d direction = coasting || altitude > 60000 ? t.East : t.Up * Math.Sin(pitch * Math.PI / 180) + t.East * Math.Cos(pitch * Math.PI / 180);
            if (altitude > 80) Steer(flight, direction);
            flight.Controls.Throttle = coasting ? 0 : 1;
            if (t.StageFuelKg < 1e-6 && flight.Active.Loadout.HasNextStage) flight.Stage();
            flight.Tick(); eachTick?.Invoke(flight);
            if (flight.Active.Condition != HullCondition.Intact) break;
            if (flight.Telemetry.Orbit is { PeriapsisAltitude: > 72000 }) break;
        }
        flight.Controls.Throttle = 0; flight.Controls.Pitch = flight.Controls.Yaw = flight.Controls.Roll = 0;
        return flight;
    }

    [Fact]
    public void ALauncherReachesOrbitUnderAttitudeControlAlone()
    {
        var events = new List<FlightEventKind>(); bool subscribed = false;
        var flight = FlyToOrbit(f => { if (!subscribed) { f.EventRaised += e => events.Add(e.Kind); subscribed = true; } });
        Assert.Equal(HullCondition.Intact, flight.Active.Condition);
        Assert.True(flight.Telemetry.Orbit is { PeriapsisAltitude: > 70000 }, $"orbit: {flight.Telemetry.Orbit}");
        Assert.Contains(FlightEventKind.StageSeparated, events);
        Assert.Contains(flight.Crafts, c => c.IsDebris);
    }

    [Fact]
    public void HoldKeepsAnAscendingRocketUpright()
    {
        var flight = TestWorld.Flight(); flight.Controls.Throttle = 1;
        for (int i = 0; i < 1000; i++) flight.Tick();
        Assert.True(flight.Telemetry.AltitudeTerrain > 500);
        Assert.InRange(flight.Telemetry.PitchDegrees, 85, 90);
    }

    [Fact]
    public void SasTurnsTheNoseToRetrogradeAndSettles()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit);
        flight.Controls.Sas = SasMode.Retrograde;
        for (int i = 0; i < 6000; i++) flight.Tick();
        Vec3d nose = flight.Telemetry.Orientation.Rotate(Vec3d.UnitY);
        Assert.True(Vec3d.Dot(nose, flight.Telemetry.Velocity.Normalized()) < -.9999);
        Assert.True(flight.Telemetry.AngularVelocityBody.Length < .01);
    }

    [Fact]
    public void WarpInOrbitReturnsToRailsAndKeepsTheOrbit()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Controls.Pitch = 1;
        for (int i = 0; i < 50; i++) flight.Tick();
        Assert.Equal(VesselMode.Physics, flight.Vessel.Mode);
        double before = flight.Telemetry.Orbit!.ApoapsisAltitude;
        flight.Controls.Pitch = 0; flight.RequestedWarp = 1000;
        for (int i = 0; i < 100; i++) flight.Tick();
        Assert.Equal(VesselMode.Rails, flight.Vessel.Mode);
        Assert.Equal(1000, flight.AppliedWarp);
        Assert.Equal(before, flight.Telemetry.Orbit!.ApoapsisAltitude, 0);
    }

    [Fact]
    public void SaveIsExactAndTheFlightContinuesIdentically()
    {
        var flight = TestWorld.Flight(); flight.Controls.Throttle = 1;
        for (int i = 0; i < 400; i++) flight.Tick();
        string saved = flight.Save();
        var loaded = FlightSession.Load(TestWorld.Content, saved);
        Assert.Equal(saved, loaded.Save());
        for (int i = 0; i < 300; i++) { flight.Tick(); loaded.Tick(); }
        Assert.Equal(flight.Save(), loaded.Save());
    }

    [Fact]
    public void FastImpactDestroysTheCraftAndReportsIt()
    {
        var flight = TestWorld.Flight(LaunchKind.Descent); var kinds = new List<FlightEventKind>();
        flight.EventRaised += e => kinds.Add(e.Kind);
        for (int i = 0; i < 5000 && flight.Vessel.Mode != VesselMode.Landed; i++) flight.Tick();
        Assert.Equal(HullCondition.Destroyed, flight.Active.Condition);
        Assert.Contains(FlightEventKind.Destroyed, kinds);
    }

    [Fact]
    public void DeltaVMatchesTheRocketEquationForOneStage()
    {
        var craft = new Game.Core.Vehicles.PartCatalog(TestWorld.Content).Assemble(Game.Craft.PartSize.S, "starter", 1);
        double wet = craft.DryMassKg + craft.FuelKg;
        Assert.Equal(3500 * Math.Log(wet / craft.DryMassKg), FlightSession.ComputeDeltaV(craft, 0).Total, 6);
    }
}
