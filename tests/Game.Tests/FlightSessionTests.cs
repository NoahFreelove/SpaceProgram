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
    [Fact]
    public void ALauncherReachesOrbitUnderAttitudeControlAlone()
    {
        var events = new List<FlightEventKind>(); var flight = TestWorld.Flight(); flight.EventRaised += e => events.Add(e.Kind);
        Assert.True(new Autopilot(flight).Ascend());
        Assert.Equal(HullCondition.Intact, flight.Active.Condition);
        Assert.True(flight.Telemetry.Orbit is { PeriapsisAltitude: > 70000 }, $"orbit: {flight.Telemetry.Orbit}");
        Assert.Contains(FlightEventKind.StageSeparated, events);
        Assert.Contains(FlightEventKind.OrbitReached, events);
        Assert.Contains(FlightEventKind.LeftAtmosphere, events);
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
        double wet = craft.MassKg;
        Assert.Equal(craft.ActiveEngines.Single().Definition.ExhaustVelocity * Math.Log(wet / (wet - craft.FuelKg)), FlightSession.ComputeDeltaV(craft, 0).Total, 6);
    }
}
