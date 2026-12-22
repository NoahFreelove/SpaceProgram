using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// A craft thrown clear of the whole system leaves the root's neighbourhood and never enters another sphere: the
/// scan for encounters ran to an infinite horizon and never returned, freezing whoever asked (map or rails).
/// </summary>
public class OpenOrbitPredictionTests
{
    private const double Mu = 1.17e18;
    private static StarSystem Sun() => StarSystem.LoadFromJson("""
        { "name": "Sun", "mu": 1.17e18, "radius": 2.6e8, "children": [
          { "name": "Near", "mu": 3.5e12, "radius": 6e5, "orbit": { "a": 1.36e10, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } },
          { "name": "Far", "mu": 3e14, "radius": 5e6, "orbit": { "a": 6.6e10, "e": 0.05, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 1.1, "epoch": 0 } } ] }
        """);
    private static T Soon<T>(Func<T> work)
    { var run = Task.Run(work); Assert.True(run.Wait(TimeSpan.FromSeconds(20)), "prediction did not come back"); return run.Result; }

    [Theory]
    [InlineData(1.02)]     // open
    [InlineData(.99999)]   // closed, with a year of tens of thousands of centuries
    [InlineData(.9995)]
    public void APathOutOfTheSystemIsPredictedAtOnce(double escape)
    {
        var sun = Sun(); var clock = new SimClock(.02); var from = new Vec3d(2e10, 0, 0);
        var orbit = OrbitalMechanics.FromStateVectors(from, new Vec3d(3000, 0, -Math.Sqrt(2 * Mu / 2e10 * escape - 9e6)), Mu, 0);
        var legs = Soon(() => TrajectoryPredictor.Predict(sun.Root, orbit, clock, clock.Now, 4));
        if (escape > 1) { Assert.True(orbit.IsHyperbolic); Assert.Equal(TrajectoryTransition.None, Assert.Single(legs).Transition); }
    }

    [Theory]
    [InlineData(1.3)]
    [InlineData(.999)]
    public void AnEncounterOnTheWayOutIsStillFound(double energy)
    {
        var sun = Sun(); var clock = new SimClock(.02); var far = sun["Far"]; const double Meet = 3e6; var there = far.AbsoluteState(Meet);
        // Backwards from the meeting: on an open path outwards through the far planet's position.
        double speed = Math.Sqrt(2 * Mu / there.Position.Length * energy); Vec3d outward = there.Position.Normalized(), along = there.Velocity.Normalized();
        var orbit = OrbitalMechanics.FromStateVectors(there.Position, (outward * .9 + along * .45).Normalized() * speed, Mu, Meet);
        var legs = Soon(() => TrajectoryPredictor.Predict(sun.Root, orbit, clock, clock.Now, 2));
        Assert.Equal("Far", legs[0].NextBody?.Name); Assert.InRange(legs[0].TransitionTick!.Value.Ticks * .02, Meet - 8e5, Meet);
    }

    [Fact]
    public void ACraftOnItsWayOutCoastsOnRails()
    {
        var sun = Sun(); var clock = new SimClock(.02); var control = new SimulationModeController(clock);
        var orbit = OrbitalMechanics.FromStateVectors(new(2e10, 0, 0), new(6000, 0, -11000), Mu, 0); Assert.True(orbit.IsHyperbolic);
        var craft = Soon(() => { var v = new Vessel("Outbound", sun.Root, orbit); control.Register(v); control.Advance(1_000_000_000); return v; });
        Assert.Equal(sun.Root, craft.Parent); Assert.True(craft.ParentRelativeState(clock.CurrentSeconds).Position.Length > 1.5e11);
    }
}
