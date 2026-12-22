using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Dates and burns between worlds, checked against the predictor that the simulation itself follows.</summary>
public sealed class TransferPlannerTests(ITestOutputHelper output)
{
    private const double Day = 21600;
    private static readonly StarSystem System = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build();
    private static SimClock At(double seconds) { var c = new SimClock(.02); long left = (long)(seconds / .02); while (left > 0) { long n = Math.Min(left, 1_000_000_000); c.Advance(n); left -= n; } return c; }
    private static OrbitalElements Low(CelestialBody body, double t, double altitude = 85000)
    { double r = body.Radius + altitude; return OrbitalMechanics.FromStateVectors(new(r, 0, 0), new(0, 0, -Math.Sqrt(body.GravitationalParameter / r)), body.GravitationalParameter, t); }
    private static IReadOnlyList<TrajectoryPredictor.Leg> Fly(CelestialBody parent, OrbitalElements orbit, SimClock clock, PlannedBurn burn, int legs = 2) =>
        ManeuverPlanner.PredictAfterManeuver(parent, orbit, new(new(burn.Node.Tick), burn.Node.DeltaVPnr), clock, legs);

    [Fact]
    public void AnOrbitThroughTwoPointsIsTheOneThatWasAskedFor()
    {
        const double mu = 3.5316e12; var orbit = OrbitalMechanics.FromStateVectors(new(9e5, 1e5, 2e5), new(-300, 250, -2100), mu, 0);
        Vec3d normal = Vec3d.Cross(new(9e5, 1e5, 2e5), new(-300, 250, -2100));
        foreach (double share in new[] { .05, .3, .45, .55, .8, .97 })
        {
            double t = orbit.Period * share; var a = OrbitalMechanics.ToStateVectors(orbit, 0); var b = OrbitalMechanics.ToStateVectors(orbit, t);
            var found = Lambert.Solve(a.Position, b.Position, t, mu, normal)!.Value;
            Assert.True((found.Departure - a.Velocity).Length < 1e-4 && (found.Arrival - b.Velocity).Length < 1e-4, $"{share}: {(found.Departure - a.Velocity).Length}");
        }
        var open = OrbitalMechanics.FromStateVectors(new(9e5, 0, 0), new(500, 100, -4000), mu, 0); var from = OrbitalMechanics.ToStateVectors(open, 0); var to = OrbitalMechanics.ToStateVectors(open, 9000);
        Assert.True((Lambert.Solve(from.Position, to.Position, 9000, mu, Vec3d.Cross(from.Position, from.Velocity))!.Value.Departure - from.Velocity).Length < 1e-4);
        Assert.Null(Lambert.Solve(new(1, 0, 0), new(-1, 0, 0), 1, 1, Vec3d.UnitY)); Assert.Null(Lambert.Solve(new(1, 0, 0), new(0, 0, 1), -1, 1, Vec3d.UnitY));
    }

    [Theory]
    [InlineData("Cinder")]
    [InlineData("Veil")]
    [InlineData("Rust")]
    [InlineData("Anvil")]
    [InlineData("Goliath")]
    [InlineData("Sable")]
    [InlineData("Hush")]
    public void EveryPlanetHasAWindowAndTheBurnItSuggestsGetsThere(string name)
    {
        var terra = System["Terra"]; var target = System[name]; var rough = TransferEstimates.From(System, terra, 85000).Single(t => t.Body == name);
        foreach (double day in new[] { 40.0, 1111.0 })
        {
            var clock = At(day * Day); var orbit = Low(terra, clock.CurrentSeconds);
            var window = TransferPlanner.NextWindow(terra, target, clock.CurrentSeconds, 685000)!;
            Assert.InRange(window.DepartureSeconds, clock.CurrentSeconds, clock.CurrentSeconds + rough.WindowPeriodSeconds * 2.01);
            // Hush lies well out of everybody else's plane, and a window that ignores that would be a lie.
            Assert.InRange(window.EjectionDeltaV, rough.Departure * .85, rough.Departure * (name == "Hush" ? 1.75 : 1.4));
            var burn = TransferPlanner.Eject(terra, orbit, clock, target, window)!; Assert.NotNull(burn); var legs = Fly(terra, orbit, clock, burn, 3); var there = legs.FirstOrDefault(l => l.Body == target);
            output.WriteLine($"{name,-8} day {day,5:N0}: leave in {(window.DepartureSeconds - clock.CurrentSeconds) / Day,4:N0} d, {window.FlightSeconds / Day,5:N0} d on the way, eject {window.EjectionDeltaV,5:N0} m/s (Hohmann {rough.Departure:N0}), " +
                $"burn {burn.DeltaV,5:N0}, stop {window.CaptureDeltaV,5:N0} ({rough.Capture:N0}), {window.EjectionAngle:N0} deg from prograde, target {window.PhaseAngle:N0} deg ahead");
            Assert.InRange(burn.DeltaV, window.EjectionDeltaV * .97, window.EjectionDeltaV * 1.05);
            Assert.NotNull(there); Assert.InRange(clock.ToSeconds(there.StartTick), window.DepartureSeconds, window.ArrivalSeconds);
            // A fifth of the way along a small push fixes the height of the pass, whatever it was.
            var sun = legs[1]; double at = window.DepartureSeconds + window.FlightSeconds * .2; var fix = TransferPlanner.Correct(sun.Body, sun.Elements, clock, target, at, 150000)!;
            var fixedLegs = Fly(sun.Body, sun.Elements, clock, fix); Assert.Equal(target, fixedLegs[1].Body);
            Assert.InRange(fix.DeltaV, 0, 60); Assert.InRange(fixedLegs[1].Elements.PeriapsisRadius - target.Radius, 145000, 155000);
        }
    }

    [Fact]
    public void LunaIsReachedCheaplyAndLeftForAShallowDiveIntoTheAir()
    {
        var terra = System["Terra"]; var luna = System["Luna"]; var clock = At(200 * Day); var orbit = Low(terra, clock.CurrentSeconds);
        var go = TransferPlanner.ToMoon(terra, orbit, clock, luna, 40000)!; Assert.InRange(go.DeltaV, 820, 960);
        var there = Fly(terra, orbit, clock, go)[1]; Assert.Equal(luna, there.Body); Assert.InRange(there.Elements.PeriapsisRadius - luna.Radius, 38000, 42000);
        Assert.True(Vec3d.Cross(OrbitalMechanics.ToStateVectors(there.Elements, 0).Position, OrbitalMechanics.ToStateVectors(there.Elements, 0).Velocity).Y > 0);

        double inside = clock.ToSeconds(there.StartTick) + 600; var lower = TransferPlanner.SetPeriapsis(luna, there.Elements, clock, inside, 25000)!;
        var low = Fly(luna, there.Elements, clock, lower)[0].Elements; Assert.Equal(25000, low.PeriapsisRadius - luna.Radius, 0); Assert.InRange(lower.DeltaV, 0, 10);
        var stay = TransferPlanner.Capture(luna, low, clock)!; var held = Fly(luna, low, clock, stay)[0].Elements; Assert.InRange(held.Eccentricity, 0, .001); Assert.InRange(stay.DeltaV, 150, 320);

        foreach (double dive in new[] { 35000.0, 120000 })
        {
            var parked = Low(luna, clock.CurrentSeconds, 30000); var back = TransferPlanner.FromMoon(luna, parked, clock, dive)!; Assert.InRange(back.DeltaV, 200, 330);
            var home = Fly(luna, parked, clock, back)[1]; Assert.Equal(terra, home.Body); Assert.InRange(home.Elements.PeriapsisRadius - terra.Radius, dive - 1000, dive + 1000);
        }
    }

    [Fact]
    public void ACorrectionShortlyBeforeArrivalIsStillASmallOne()
    {
        // It used to look no nearer than a fiftieth of a year ahead, and so proposed to arrive days late at the price of a second departure.
        var terra = System["Terra"]; var rust = System["Rust"]; var clock = At(0); var orbit = Low(terra, 0); var burn = TransferPlanner.Eject(terra, orbit, clock, rust, TransferPlanner.NextWindow(terra, rust, 0, 685000)!)!;
        var sun = Fly(terra, orbit, clock, burn, 3)[1]; var fix = TransferPlanner.Correct(sun.Body, sun.Elements, clock, rust, clock.ToSeconds(sun.StartTick) + 600)!;
        var path = Fly(sun.Body, sun.Elements, clock, fix)[0].Elements;
        foreach (double days in new[] { 30.0, 6, 3.5, 2.5 })
        {
            double now = fix.ArrivalSeconds!.Value - days * Day; var late = TransferPlanner.Correct(sun.Body, path, At(now), rust, now + 600, 90000)!;
            Assert.InRange(late.DeltaV, 0, 1.5); Assert.InRange(late.ArrivalSeconds!.Value, fix.ArrivalSeconds.Value - Day, fix.ArrivalSeconds.Value + Day);
        }
    }

    [Fact]
    public void AskingForTheImpossibleGetsNothing()
    {
        var terra = System["Terra"]; var luna = System["Luna"]; var clock = At(Day); var orbit = Low(terra, clock.CurrentSeconds); var window = TransferPlanner.NextWindow(terra, System["Rust"], 0)!;
        Assert.Null(TransferPlanner.NextWindow(terra, luna, 0)); Assert.Null(TransferPlanner.NextWindow(terra, terra, 0)); Assert.Null(TransferPlanner.ToMoon(terra, orbit, clock, System["Rust"]));
        Assert.Null(TransferPlanner.Correct(terra, orbit, clock, luna, 0)); Assert.Null(TransferPlanner.FromMoon(terra, orbit, clock, 1)); Assert.Null(TransferPlanner.Eject(luna, orbit, clock, System["Rust"], window));
        Assert.Null(TransferPlanner.SetPeriapsis(terra, orbit, clock, clock.CurrentSeconds + 60, 1e9));
    }
}
