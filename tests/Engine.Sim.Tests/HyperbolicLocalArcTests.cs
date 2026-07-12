using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 6: the hyperbolic counterpart of the UAT-1 local-arc
/// splice — flyby legs must pass through the vessel at any zoom too.</summary>
public class HyperbolicLocalArcTests
{
    private const double MuEarth = 3.986004418e14;
    private const double MaxRadius = 5.0e8;

    private static OrbitalElements Flyby(double e = 1.5, double a = -2.0e7) =>
        new(a, e, 0.3, 0.8, 1.9, 0.0, 0.0, MuEarth);

    private static double HMax(in OrbitalElements el, double maxRadius) =>
        Math.Acosh(Math.Max(1.0,
            (1.0 - maxRadius / el.SemiMajorAxis) / el.Eccentricity));

    [Fact]
    public void Splice_PassesExactlyThroughTheFocus_AndHugsTheConicNearby()
    {
        OrbitalElements elements = Flyby();
        Vec3d[] strip = OrbitSampler.SamplePositions(elements, 257, MaxRadius);
        double hMax = HMax(elements, MaxRadius);
        double segment = 2.0 * hMax / 256.0;
        double focus = 0.31 * hMax;   // somewhere on the outbound branch
        const double budget = 0.5;

        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, strip, focus, budget, MaxRadius);

        Vec3d focusPoint = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, focus);
        Assert.True(DistanceToPolyline(focusPoint, drawn) <= 1e-9);

        // Conic probes within ± one strip segment of the focus stay within
        // the budget (the guaranteed arc coverage).
        for (int i = -20; i <= 20; i++)
        {
            double h = focus + i * segment / 20.0;
            Vec3d probe = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, h);
            double d = DistanceToPolyline(probe, drawn);
            Assert.True(d <= budget * (1.0 + 1e-9),
                $"probe at H={h} sits {d} m off (budget {budget})");
        }
    }

    [Fact]
    public void Splice_NearTheStripEnd_ClampsWithoutDiscontinuity()
    {
        OrbitalElements elements = Flyby();
        Vec3d[] strip = OrbitSampler.SamplePositions(elements, 129, MaxRadius);
        double hMax = HMax(elements, MaxRadius);
        // Focus inside the LAST segment: the margin clamps at the end.
        double focus = hMax * (1.0 - 0.3 / 128.0);

        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, strip, focus, 1.0, MaxRadius);

        Vec3d focusPoint = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, focus);
        Assert.True(DistanceToPolyline(focusPoint, drawn) <= 1e-9);

        // Open-strip continuity: no chord (no wrap) exceeds the raw strip's
        // longest chord.
        Assert.True(MaxChord(drawn) <= MaxChord(strip) * (1.0 + 1e-12));

        static double MaxChord(Vec3d[] arc)
        {
            double max = 0.0;
            for (int i = 0; i + 1 < arc.Length; i++)
                max = Math.Max(max, (arc[i + 1] - arc[i]).Length);
            return max;
        }
    }

    [Fact]
    public void Splice_FocusBeyondTheStrip_ReturnsTheStripUnchanged()
    {
        OrbitalElements elements = Flyby();
        Vec3d[] strip = OrbitSampler.SamplePositions(elements, 65, MaxRadius);
        double hMax = HMax(elements, MaxRadius);

        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, strip, hMax * 1.5, 1.0, MaxRadius);
        Assert.Equal(strip.Length, drawn.Length);
        for (int i = 0; i < strip.Length; i++)
            Assert.Equal(strip[i], drawn[i]);
    }

    [Fact]
    public void Splice_KeepsEveryUnreplacedVertex_InOrder()
    {
        OrbitalElements elements = Flyby();
        Vec3d[] strip = OrbitSampler.SamplePositions(elements, 65, MaxRadius);
        double hMax = HMax(elements, MaxRadius);
        double segment = 2.0 * hMax / 64.0;
        double focus = -hMax + 20.4 * segment;   // inside segment j = 20

        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, strip, focus, 1e-3, MaxRadius);

        // Prefix [0..19) and suffix (22..64] survive verbatim.
        for (int i = 0; i < 19; i++)
            Assert.Equal(strip[i], drawn[i]);
        int suffix = 64 - 22;
        for (int m = 0; m < suffix; m++)
            Assert.Equal(strip[23 + m], drawn[drawn.Length - suffix + m]);
    }

    /// <summary>Mirror of the elliptic cap test (review wf_be9744b4-de7
    /// coverage note): an absurd budget hits the 16384-per-half backstop
    /// gracefully — no throw, focus stays exact.</summary>
    [Fact]
    public void Splice_CapsPointCount_AndDegradesGracefully()
    {
        OrbitalElements elements = Flyby();
        Vec3d[] strip = OrbitSampler.SamplePositions(elements, 65, MaxRadius);
        double focus = 0.2 * HMax(elements, MaxRadius);

        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, strip, focus, 1e-12, MaxRadius);

        Assert.True(drawn.Length <= 2 * 16384 + 1 + strip.Length - 4);
        Vec3d focusPoint = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, focus);
        Assert.True(DistanceToPolyline(focusPoint, drawn) <= 1e-9);
    }

    [Fact]
    public void Splice_RejectsBadArguments()
    {
        OrbitalElements hyperbolic = Flyby();
        Vec3d[] strip = OrbitSampler.SamplePositions(hyperbolic, 65, MaxRadius);

        var elliptic = new OrbitalElements(1e7, 0.5, 0.0, 0.0, 0.0, 0.0, 0.0, MuEarth);
        Vec3d[] loop = OrbitSampler.SamplePositions(elliptic, 64);
        Assert.Throws<ArgumentException>(() =>
            OrbitSampler.SamplePositionsWithLocalArc(elliptic, loop, 0.0, 1.0, MaxRadius));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrbitSampler.SamplePositionsWithLocalArc(hyperbolic, strip.AsSpan(0, 7), 0.0, 1.0, MaxRadius));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrbitSampler.SamplePositionsWithLocalArc(hyperbolic, strip, 0.0, 0.0, MaxRadius));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OrbitSampler.SamplePositionsWithLocalArc(hyperbolic, strip, 0.0, 1.0, double.PositiveInfinity));

        // An arc sampled with a DIFFERENT maxRadius breaks the index math.
        Vec3d[] other = OrbitSampler.SamplePositions(hyperbolic, 65, MaxRadius * 0.5);
        Assert.Throws<ArgumentException>(() =>
            OrbitSampler.SamplePositionsWithLocalArc(hyperbolic, other, 0.0, 1.0, MaxRadius));
    }

    private static double DistanceToPolyline(in Vec3d p, Vec3d[] openArc)
    {
        double min = double.PositiveInfinity;
        for (int i = 0; i + 1 < openArc.Length; i++)
        {
            Vec3d aPt = openArc[i];
            Vec3d ab = openArc[i + 1] - aPt;
            double t = Math.Clamp(Vec3d.Dot(p - aPt, ab) / ab.LengthSquared, 0.0, 1.0);
            min = Math.Min(min, (p - (aPt + ab * t)).Length);
        }
        return min;
    }
}
