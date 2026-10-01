using System;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

public class MoonFormationTests
{
    private static CelestialBody Parent() => StarSystem.LoadFromJson("""
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [ { "name": "Terra", "mu": 3.986e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """)["Terra"];

    [Theory]
    [InlineData(1e7, DiskOutcome.Ring)]
    [InlineData(1e8, DiskOutcome.Moon)]
    [InlineData(2e9, DiskOutcome.Escape)]
    public void AngularMomentumSelectsPhysicalOutcomeWithoutMutation(double radius, DiskOutcome outcome)
    {
        var parent = Parent();
        var orbit = parent.Orbit;
        const double mass = 1e18;
        double momentum = mass * Math.Sqrt(parent.GravitationalParameter * radius);
        var result = MoonFormation.Resolve(parent, mass, Vec3d.UnitZ * momentum, 3000);
        Assert.True(Math.Abs(result.CircularRadiusMeters / radius - 1) < 1e-12);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(orbit, parent.Orbit);
        // Earth's mean density gives a fluid Roche radius near 19,040 km.
        Assert.InRange(result.RocheRadiusMeters, 1.8e7, 2.1e7);
    }

    [Fact]
    public void MomentumDirectionDoesNotChangeCircularizationRadius()
    {
        var parent = Parent();
        var a = MoonFormation.Resolve(parent, 1e18, new Vec3d(3e28, 4e28, 0), 3000);
        var b = MoonFormation.Resolve(parent, 1e18, new Vec3d(0, 0, -5e28), 3000);
        Assert.Equal(a.Outcome, b.Outcome);
        Assert.True(Math.Abs(a.CircularRadiusMeters / b.CircularRadiusMeters - 1) < 1e-12);
        Assert.Equal(a.RocheRadiusMeters, b.RocheRadiusMeters);
    }

    [Theory]
    [InlineData(0, 1, 3000)]
    [InlineData(-1, 1, 3000)]
    [InlineData(1, 0, 3000)]
    [InlineData(1, 1, 0)]
    [InlineData(double.NaN, 1, 3000)]
    [InlineData(1, double.PositiveInfinity, 3000)]
    public void InvalidInputsAreRefused(double mass, double momentum, double density)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MoonFormation.Resolve(Parent(), mass, Vec3d.UnitZ * momentum, density));
    }

    [Fact]
    public void ExactRocheBoundaryRemainsRing()
    {
        var parent = StarSystem.LoadFromJson("""{"name":"Body","mu":2.44,"radius":1}""").Root;
        double density = 2.44 / DisruptionPlanner.GravitationalConstant / ((4.0 / 3.0) * Math.PI);
        var result = MoonFormation.Resolve(parent, 1, Vec3d.UnitZ * 2.44, density);
        Assert.Equal(2.44, result.CircularRadiusMeters);
        Assert.Equal(result.RocheRadiusMeters, result.CircularRadiusMeters);
        Assert.Equal(DiskOutcome.Ring, result.Outcome);
    }

    [Fact]
    public void ExactSoiBoundaryEscapes()
    {
        var parent = StarSystem.LoadFromJson("""
            { "name":"Root", "mu":1, "radius":1,
              "children":[{"name":"Body", "mu":1, "radius":1,
                "orbit":{"a":1024,"e":0,"i":0,"raan":0,"argPe":0,
                         "meanAnomalyAtEpoch":0,"epoch":0}}] }
            """)["Body"];
        var result = MoonFormation.Resolve(parent, 1, Vec3d.UnitZ * 32, 3000);
        Assert.Equal(parent.SoiRadius, result.CircularRadiusMeters);
        Assert.Equal(DiskOutcome.Escape, result.Outcome);
    }
}
