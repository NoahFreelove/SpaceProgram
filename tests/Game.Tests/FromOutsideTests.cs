using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;

namespace Game.Tests;

/// <summary>A craft that falls into a system from between the stars.</summary>
public sealed class FromOutsideTests
{
    private static readonly WorldDefinition Kitchen = TestWorld.Content.Get<WorldDefinition>("systems", "kitchen");
    private static Vec3d Way => Heavens.Around(TestWorld.Content, TestWorld.World).First(n => n.System == "kitchen").Way;

    private static TripStart Coming(double excess, double lowest, double distance, double now)
    {
        var system = Kitchen.Build(); var clock = new SimClock(.02); clock.Advance((long)(now / .02)); var root = system.Root; double mu = root.GravitationalParameter;
        var at = OpenPath.Inbound(mu, Way, excess, lowest, Vec3d.UnitY, distance);
        return new(system, clock, root, OrbitalMechanics.FromStateVectors(at.Position, at.Velocity, mu, clock.CurrentSeconds), system["Elevenses"]);
    }

    /// <summary>It took longer than a cup of tea before <see cref="TickSearch"/> went back in strides. What it costs now is counted in its own test.</summary>
    [Fact]
    public void TheWayToAWorldIsPlannedFromOutsideAndIsTheSameEveryTime()
    {
        double year = Kitchen.Build()["Elevenses"].Orbit!.Value.Period;
        for (int k = 0; k < 6; k++)
        {
            TripPlan Ask() => TripPlanner.Plan(Coming(4000, 1.2e10, 1.5e11, k * year / 6), "Elevenses"); var plan = Ask();
            Assert.Equal(TripStep.Correct, plan.Step); Assert.Equal(["The Cruet", "Elevenses"], plan.Route.Select(r => r.To)); Assert.Null(plan.Problem);
            Assert.InRange(plan.Burn!.DeltaV, 1, 4000); Assert.Equal(plan.Burn, Ask().Burn);
        }
    }

    [Theory]
    [InlineData(3130, 1.2e10, 1.5e11)]
    [InlineData(6000, 6e8, 3e11)]
    [InlineData(2000, 9e10, 1e11)]
    public void APathFromOutsideIsWhatItSays(double excess, double lowest, double distance)
    {
        double mu = Kitchen.Build().Root.GravitationalParameter; var at = OpenPath.Inbound(mu, Way, excess, lowest, Vec3d.UnitY, distance); var path = OrbitalMechanics.FromStateVectors(at.Position, at.Velocity, mu, 0);
        AssertNear(distance, at.Position.Length); AssertNear(lowest, path.PeriapsisRadius); AssertNear(excess, Math.Sqrt(-mu / path.SemiMajorAxis)); Assert.True(Vec3d.Dot(at.Position, at.Velocity) < 0);
        Assert.True(Vec3d.Cross(at.Position, at.Velocity).Y > 0);
        // A long, long time ago it was on its way here, in that direction.
        Vec3d then = OrbitalMechanics.ToStateVectors(path, -1e15).Velocity.Normalized(); Assert.InRange(Vec3d.Dot(then, Way), 1 - 1e-9, 1 + 1e-9);
        static void AssertNear(double wanted, double got) => Assert.InRange(got / wanted, 1 - 1e-9, 1 + 1e-9);
    }
}
