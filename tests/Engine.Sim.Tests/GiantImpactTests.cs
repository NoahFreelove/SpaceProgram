using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>The scaling laws against what their papers measured, and against what must hold for any collision.</summary>
public sealed class GiantImpactTests
{
    private const double G = DisruptionPlanner.GravitationalConstant;
    /// <summary>Two worlds of one density, the larger as heavy and as wide as asked.</summary>
    private static GiantImpactOutcome Hit(double gamma, double speeds, double b, double mass = 5.97e24, double radius = 6.371e6)
    {
        double small = gamma * mass, r = radius * Math.Cbrt(gamma); return GiantImpact.Judge(mass, radius, small, r, speeds * Math.Sqrt(2 * G * (mass + small) / (radius + r)), b);
    }

    // Genda, Kokubo and Ida 2012, arXiv 1109.4330, §3.2 to §4: critical speeds in escape speeds from their runs, each ± 0.01.
    [Theory]
    [InlineData(1, 30, 1.39)] [InlineData(1, 45, 1.19)] [InlineData(1, 60, 1.11)] [InlineData(.5, 30, 1.43)] [InlineData(.5, 45, 1.19)] [InlineData(.5, 60, 1.09)] [InlineData(.25, 30, 1.54)]
    public void AGrazeGoesOnAboveTheSpeedThatWasMeasured(double gamma, double degrees, double measured) =>
        Assert.InRange(GiantImpact.MergingSpeed(gamma, Math.Sin(degrees * Math.PI / 180)) / measured, .97, 1.03);

    // Leinhardt and Stewart 2012, table 1: part of the smaller body that takes part.
    [Theory] [InlineData(1, .35, .72)] [InlineData(1, .7, .22)] [InlineData(.25, .35, .93)] [InlineData(.25, .7, .33)] [InlineData(.25, .9, .05)] [InlineData(.1, .7, .46)] [InlineData(.025, .7, .74)] [InlineData(.025, .9, .12)]
    public void ThePartThatTakesPartIsTheirs(double gamma, double b, double alpha) => Assert.InRange(GiantImpact.Overlap(1, Math.Cbrt(gamma), b), alpha - .0125, alpha + .0125);

    [Fact]
    public void TheOutcomesComeInTheOrderOfTheirMaps()
    {
        Assert.Equal(CollisionKind.Merger, Hit(.02, .97, .3).Kind); Assert.Equal(CollisionKind.Merger, Hit(.5, 1.0, .9).Kind);
        Assert.Equal(CollisionKind.HitAndRun, Hit(.5, 1.6, .8).Kind); Assert.Equal(CollisionKind.Accretion, Hit(.1, 1.5, .2).Kind);
        Assert.Equal(CollisionKind.Erosion, Hit(.25, 3, .1).Kind); Assert.Equal(CollisionKind.Shattered, Hit(.5, 5, 0).Kind);
        // The impact that made our Moon (Canup 2004: a ninth of the mass, 45°, the escape speed): one world, and about a moon's mass in orbit, to the factor of two the law is good for.
        var moon = Hit(.13, 1.02, .7); Assert.Equal(CollisionKind.Merger, moon.Kind); Assert.InRange(moon.RingKg / 7.35e22, .5, 2);
    }

    [Fact]
    public void NothingIsMadeFromNothing()
    {
        foreach (double gamma in new[] { 1, .5, .1, .01, 1e-4 })
            foreach (double b in new[] { 0, .2, .4, .55, .7, .85, .99 })
            {
                double before = double.PositiveInfinity;
                foreach (double speeds in new[] { .3, .9, 1, 1.2, 1.6, 2.5, 4, 8, 20 })
                {
                    var o = Hit(gamma, speeds, b); double total = 5.97e24 * (1 + gamma);
                    Assert.InRange((o.LargestKg + o.SecondKg + o.RingKg + o.LostKg) / total, 1 - 1e-14, 1 + 1e-14);
                    Assert.All(new[] { o.LargestKg, o.SecondKg, o.RingKg, o.LostKg }, m => Assert.True(m >= -1e-9 * total, $"{gamma} {b} {speeds}: {o}"));
                    // A graze lets what would have joined go again; apart from that, more speed never leaves more.
                    if (o.Kind != CollisionKind.HitAndRun) { double held = o.LargestKg + o.RingKg; Assert.True(held <= before * (1 + 1e-12), $"{gamma} {b} {speeds}: {held} after {before}"); before = held; }
                }
            }
    }

    [Fact]
    public void OnlyRatiosCount()
    {
        // Terra weighs a hundredth of the Earth and is a tenth as wide: the same encounter there ends the same way.
        var here = Hit(.1, 1.8, .3); var there = Hit(.1, 1.8, .3, 3.532e12 / G, 600000); Assert.Equal(here.Kind, there.Kind);
        Assert.Equal(here.LargestKg / 5.97e24, there.LargestKg / (3.532e12 / G), 10);
    }
}
