using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Xunit;

namespace Game.Tests;

public class ManeuverTests
{
    private const double Mu = 3.5316e12;
    private static readonly OrbitalElements Ellipse = new(2e6, .55, .4, 1.1, 2.2, .7, 100, Mu), Hyperbola = new(-3e6, 1.4, .9, 2.1, .3, -2, 50, Mu);

    [Theory, InlineData(false), InlineData(true)]
    public void ConicPathFollowsTheEngineOrbit(bool open)
    {
        var orbit = open ? Hyperbola : Ellipse; var path = new ConicPath(orbit); double last = double.NegativeInfinity;
        for (double t = -9000; t <= 30000; t += 1234.5)
        {
            double anomaly = path.AnomalyAt(t); Vec3d expected = OrbitalMechanics.ToStateVectors(orbit, t).Position;
            Assert.True((path.At(anomaly) - expected).Length < 1e-8 * expected.Length);
            Assert.Equal(t, path.TimeAt(anomaly), 5); Assert.True(anomaly > last); last = anomaly;
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void PlaneCrossingsLieInThePlaneAndKnowTheirDirection(bool open)
    {
        var path = new ConicPath(open ? Hyperbola : Ellipse); var (up, down) = path.PlaneCrossings(Vec3d.UnitY); Assert.True(up is not null || down is not null); if (!open) Assert.True(up is not null && down is not null);
        foreach (var (anomaly, sign) in new[] { (up, 1), (down, -1) })
        {
            if (anomaly is not { } x) continue;
            Assert.True(Math.Abs(path.At(x).Y) < 1e-6 * path.At(x).Length); Assert.Equal(sign, Math.Sign(path.At(x + 1e-4).Y - path.At(x - 1e-4).Y));
        }
    }

    [Fact]
    public void ThePlannedTrajectoryIsExactlyThePredictorsOne()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); var orbit = flight.Vessel.Orbit; long tick = flight.Clock.TickCount + 30000;
        // Enough to reach Luna's distance, so the plan crosses into her sphere on some of these phases.
        for (int i = 0; i < 6; i++)
        {
            var node = new PlannedManeuver(tick + i * 9000, new(845, 3, -5));
            var plan = TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, orbit, flight.Clock, [node]);
            var expected = ManeuverPlanner.PredictAfterManeuver(flight.Vessel.Parent, orbit, new(new(node.Tick), node.DeltaVPnr), flight.Clock, 4);
            Assert.Equal(expected, plan.Legs.Where(l => l.AfterNode == 0).Select(l => l.Leg)); Assert.Equal(-1, plan.NodeLegs.Single().AfterNode);
        }
    }

    [Fact]
    public void ANodeOnThePlannedOrbitFollowsTheFirstOne()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); long now = flight.Clock.TickCount;
        PlannedManeuver a = new(now + 20000, new(100, 0, 0)), b = new(now + 120000, new(-40, 20, 0));
        var plan = TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, flight.Vessel.Orbit, flight.Clock, [a, b]);
        Assert.Equal([-1, 0, 1], plan.Legs.Select(l => l.AfterNode)); Assert.Equal(0, plan.NodeLegs[1].AfterNode);
        double t = flight.Clock.ToSeconds(new(b.Tick)); var before = OrbitalMechanics.ToStateVectors(plan.Legs[1].Leg.Elements, t); var after = OrbitalMechanics.ToStateVectors(plan.Legs[2].Leg.Elements, t);
        Assert.Equal(b.DeltaVPnr.Length, (after.Velocity - before.Velocity).Length, 6); Assert.True((after.Position - before.Position).Length < 1e-3);
    }

    private static FlightSession StartBurn(Vec3d deltaV, out List<FlightEventKind> events)
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); var seen = events = []; flight.EventRaised += e => seen.Add(e.Kind);
        flight.Plan.Add(new(flight.Clock.TickCount + 6000, deltaV)); flight.Controls.Sas = SasMode.Maneuver; flight.Tick();
        while (flight.Maneuver!.TimeToIgnition > 0) flight.Tick();
        flight.Controls.Throttle = 1; return flight;
    }

    [Fact]
    public void RemainingDeltaVCountsDownAndTheBurnEndsOnThePlannedOrbit()
    {
        var flight = StartBurn(new(160, 40, 0), out var events); double planned = flight.Maneuver!.TotalDeltaV, seconds = flight.Maneuver.BurnSeconds, last = flight.Maneuver.RemainingDeltaV, started = flight.Clock.CurrentSeconds;
        var goal = TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, flight.Telemetry.Orbit!.Elements, flight.Clock, flight.Plan.Nodes).Legs.Last().Leg.Elements;
        Assert.Equal(planned, last, 3);
        while (flight.Maneuver is { } m)
        {
            Assert.True(m.RemainingDeltaV <= last + 1e-9, "Remaining delta-v must never rise while burning along it."); last = m.RemainingDeltaV; flight.Tick();
            Assert.True(flight.Clock.CurrentSeconds - started < seconds + 5);
        }
        Assert.Contains(FlightEventKind.ManeuverComplete, events); Assert.Equal((0, SasMode.Hold), (flight.Controls.Throttle, flight.Controls.Sas));
        Assert.InRange(flight.Clock.CurrentSeconds - started, seconds - .5, seconds + .5);
        var orbit = flight.Telemetry.Orbit!; double radius = flight.Vessel.Parent.Radius;
        Assert.InRange(orbit.ApoapsisAltitude, (goal.ApoapsisRadius - radius) * .985, (goal.ApoapsisRadius - radius) * 1.015);
        Assert.Equal(goal.Inclination, orbit.InclinationRadians, 3);
    }

    [Fact]
    public void CoastingDoesNotUseUpTheBurn()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Plan.Add(new(flight.Clock.TickCount + 60000, new(0, 0, 25))); flight.Controls.Pitch = .4;
        for (int i = 0; i < 200; i++) flight.Tick();
        flight.Controls.Pitch = 0; for (int i = 0; i < 2000; i++) flight.Tick();
        Assert.Equal(VesselMode.Physics, flight.Vessel.Mode); Assert.Equal(25, flight.Maneuver!.RemainingDeltaV, 4);
    }

    [Fact]
    public void HurryingToADistantBurnDoesNotSpoilIt()
    {
        // The first tick of a long warp begins in the hands of the stabiliser and ends hours later on rails.
        var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Controls.Pitch = .4; for (int i = 0; i < 20; i++) flight.Tick(); flight.Controls.Pitch = 0;
        flight.Plan.Add(new(flight.Clock.TickCount + 50 * 21600 * 60, new(900, -300, 90))); flight.Tick(); Assert.Equal(VesselMode.Physics, flight.Vessel.Mode); double planned = flight.Maneuver!.RemainingDeltaV;
        Assert.True(flight.WarpTo(flight.Clock.CurrentSeconds + 59 * 21600)); while (flight.WarpTarget is not null) flight.Tick();
        Assert.Equal(planned, flight.Maneuver!.RemainingDeltaV, 3);
    }

    [Fact]
    public void ASaveInTheMiddleOfABurnIsExact()
    {
        var flight = StartBurn(new(300, 0, 0), out _); for (int i = 0; i < 100; i++) flight.Tick();
        string saved = flight.Save(); var loaded = FlightSession.Load(TestWorld.Content, saved); Assert.Equal(saved, loaded.Save());
        Assert.InRange(loaded.Maneuver!.RemainingDeltaV, 1, 299); for (int i = 0; i < 200; i++) { flight.Tick(); loaded.Tick(); } Assert.Equal(flight.Save(), loaded.Save());
    }

    [Fact]
    public void WarpToStopsOnTheTickAndYieldsToThePilot()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); double goal = flight.Clock.CurrentSeconds + 40000; Assert.True(flight.WarpTo(goal)); int calls = 0;
        while (flight.WarpTarget is not null) { flight.Tick(); Assert.True(++calls < 2000); }
        Assert.Equal(goal, flight.Clock.CurrentSeconds, 6); Assert.Equal(1, flight.RequestedWarp);
        flight.WarpTo(goal + 40000); for (int i = 0; i < 5; i++) flight.Tick(); flight.ChangeWarp(-1); flight.Tick(); Assert.Null(flight.WarpTarget);
    }

    [Fact]
    public void AFlightSavedOnTheWayToATimeStillStopsThere()
    {
        var flight = TestWorld.Flight(LaunchKind.Orbit); double goal = flight.Clock.CurrentSeconds + 6 * 3600; Assert.True(flight.WarpTo(goal)); for (int i = 0; i < 10; i++) flight.Tick();
        Assert.True(flight.RequestedWarp >= 1000); string saved = flight.Save(); var loaded = FlightSession.Load(TestWorld.Content, saved); Assert.Equal(saved, loaded.Save());
        for (int i = 0; i < 2000 && loaded.WarpTarget is not null; i++) loaded.Tick(); Assert.Equal(goal, loaded.Clock.CurrentSeconds, 6); Assert.Equal(1, loaded.RequestedWarp);
        // A pilot who took over the clock keeps it, and a flight that is going nowhere says nothing about it.
        flight.ChangeWarp(-1); loaded = FlightSession.Load(TestWorld.Content, flight.Save()); Assert.Null(loaded.WarpTarget); Assert.Equal(flight.RequestedWarp, loaded.RequestedWarp);
        Assert.DoesNotContain("warpTarget", TestWorld.Flight().Save());
    }

    [Fact]
    public void WarpLimitNamesItsReason()
    {
        var pad = TestWorld.Flight(); Assert.Null(pad.WarpLimit.Reason); pad.Controls.Throttle = 1; for (int i = 0; i < 100; i++) pad.Tick();
        Assert.Equal((FlightSession.PhysicsWarpLimit, "engines running"), pad.WarpLimit); pad.Controls.Throttle = 0; pad.Tick(); Assert.Equal("inside the atmosphere", pad.WarpLimit.Reason);
        Assert.Null(TestWorld.Flight(LaunchKind.Orbit).WarpLimit.Reason);
    }

    [Fact]
    public void StageAnalysisAgreesWithTheSession()
    {
        var craft = TestWorld.Launcher(); foreach (double pressure in new[] { 0, .4, 1 })
        {
            var stages = StageAnalysis.Stages(craft, pressure); var expected = FlightSession.ComputeDeltaV(craft, pressure);
            Assert.Equal([1, 0], stages.Select(s => s.Index)); Assert.Equal(expected.Stage, stages[0].DeltaV, 6); Assert.Equal(expected.Total, stages.Sum(s => s.DeltaV), 6);
            Assert.Equal(stages.Sum(s => s.BurnSeconds), StageAnalysis.BurnSeconds(stages, expected.Total), 6); Assert.Equal(double.PositiveInfinity, StageAnalysis.BurnSeconds(stages, expected.Total + 1));
            Assert.Equal(craft.Parts.Count, stages.Sum(s => s.Parts.Count));
        }
    }

    /// <summary>A craft that has made the first burn is lighter for the second, and has less left for it.</summary>
    [Fact]
    public void ALaterBurnIsReckonedWithWhatTheEarlierOnesLeave()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); for (int i = 0; i < 3 && f.Telemetry.MaxThrustNewtons <= 0; i++) { f.Stage(); f.Tick(); } double have = f.Telemetry.TotalDeltaV, first = f.Stages[0].DeltaV * .6, second = f.Stages[0].DeltaV * .3;
        long ahead = (long)(600 / f.Clock.FixedDeltaTime); f.Plan.Set([new(f.Clock.TickCount + ahead, new(first, 0, 0)), new(f.Clock.TickCount + 3 * ahead, new(0, second, 0)), new(f.Clock.TickCount + 5 * ahead, new(have, 0, 0))]);
        var one = f.PlannedBurn(0); var two = f.PlannedBurn(1); var three = f.PlannedBurn(2); var craft = f.Active.Loadout; double Burn(double deltaV)
        {
            double seconds = 0; const double dt = .01;
            for (double got = 0; got < deltaV; seconds += dt) { double before = craft.MassKg; craft.Burn(1, dt, 0); got += craft.Outputs.Sum(o => o.MaxThrustNewtons * o.Throttle) * dt / ((before + craft.MassKg) / 2); Assert.True(seconds < 1000); }
            return seconds;
        }
        Assert.Equal(have, one.AvailableDeltaV, 6); Assert.Equal(Burn(first), one.Seconds, .1); Assert.Equal(Burn(second), two.Seconds, .1);
        Assert.Equal(have - first, two.AvailableDeltaV, 6); Assert.Equal(have - first - second, three.AvailableDeltaV, 6); Assert.Equal(double.PositiveInfinity, three.Seconds);
    }

    /// <summary>With the engine shut down by hand the stage counted as empty, so the burn was timed with the engine of the next one, which is still under it.</summary>
    [Fact]
    public void ABurnIsTimedWithTheEngineThatWillDoItAlsoWhileThatIsShutDown()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); var both = f.Stages.Count(s => s.DeltaV > 0);
        f.Plan.Add(new(f.Clock.TickCount + 60000, new(f.Stages[0].DeltaV * 1.2, 0, 0))); f.Tick(); var before = f.Maneuver!; var planned = f.PlannedBurn(0); Assert.True(both > 1 && double.IsFinite(before.BurnSeconds), $"{both} stages, {before.BurnSeconds} s");
        foreach (var engine in f.Stages[0].Engines.ToArray()) Assert.True(f.SetThrustLimit(engine.Id, 0)); f.Tick(); Assert.True(f.EnginesOff);
        Assert.Equal(before.BurnSeconds, f.Maneuver!.BurnSeconds, 6); Assert.Equal(before.TimeToNode - before.TimeToIgnition, f.Maneuver.TimeToNode - f.Maneuver.TimeToIgnition, 6);
        Assert.Equal(planned.Seconds, f.PlannedBurn(0).Seconds, 6); Assert.Equal(planned.AvailableDeltaV, f.PlannedBurn(0).AvailableDeltaV, 6);
    }

    [Fact]
    public void ClosestApproachFindsTheTrueMinimum()
    {
        var body = TestWorld.World.Build()["Terra"]; OrbitalElements own = new(9e5, .1, .02, 0, 0, 0, 0, Mu), other = new(1.1e6, 0, 0, 0, 0, 2, 0, Mu);
        var found = TrajectoryPlan.Closest(body, own, t => OrbitalMechanics.ToStateVectors(other, t), 0, own.Period * 3); double brute = double.PositiveInfinity;
        for (double t = 0; t < own.Period * 3; t += .5) brute = Math.Min(brute, (OrbitalMechanics.ToStateVectors(own, t).Position - OrbitalMechanics.ToStateVectors(other, t).Position).Length);
        Assert.InRange(found.Distance, brute - 200, brute + 1e-3);
    }

    /// <summary>A mod may make its home on a world that turns backwards, or in a day that is no whole number of seconds.</summary>
    [Theory, InlineData("Veil", 0), InlineData("Terra", 86164.5)]
    public void AnyWorldHasACalendar(string home, double period)
    {
        var calendar = Calendar.For(TestWorld.World.Build(), TestWorld.World with { LaunchSites = [new("there", "There", home, 0, 0)] }); if (period > 0) calendar = calendar with { DaySeconds = period };
        double day = calendar.DaySeconds, year = calendar.DaysPerYear; Assert.True(day > 0 && year > 1); Assert.Equal("2d 01:00", calendar.Clock(2 * day + 3600.6));
        for (int n = 1; n < 6000; n += 7) Assert.Equal($"Year {Math.Floor(n / year) + 1}, day {n % year + 1}, 0:01", calendar.Date(n * day + 61));
    }

    [Fact]
    public void TheClockCountsSixHourDays()
    {
        var calendar = Calendar.For(TestWorld.World.Build(), TestWorld.World); Assert.Equal(21600, calendar.DaySeconds);
        Assert.Equal("T+ 0y 001d 00:00:05", calendar.Elapsed(21605)); Assert.Equal("4m 05s", calendar.Duration(245)); Assert.Equal("1d 2h", calendar.Duration(21600 + 7300)); Assert.Equal("Year 1, day 1, 0:00", calendar.Date(0));
    }
}
