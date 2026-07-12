using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class OrbitSamplerTests
{
    private const double MuEarth = 3.986004418e14;

    private static OrbitalElements Elliptic(double e, double a) => new(
        a, e, 0.42, 1.0, 2.4, 0.0, 0.0, MuEarth);

    /// <summary>Every sampled point satisfies the focal conic equation
    /// r·(1 + e·cos ν) = p, with ν measured from the periapsis direction.</summary>
    [Theory]
    [InlineData(0.0167, 1.5e11)]
    [InlineData(0.5, 1.0e7)]
    [InlineData(0.95, 1.3e8)]
    public void EllipticSamples_LieOnTheConic(double e, double a)
    {
        OrbitalElements elements = Elliptic(e, a);
        double p = elements.SemiLatusRectum;
        Vec3d periDir = OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0.0).Normalized();

        Vec3d[] points = OrbitSampler.SamplePositions(elements, 256);
        Assert.Equal(256, points.Length);
        foreach (Vec3d point in points)
        {
            double r = point.Length;
            double cosNu = Vec3d.Dot(point / r, periDir);
            double focal = r * (1.0 + e * cosNu);
            Assert.True(Math.Abs(focal - p) <= 1e-9 * p,
                $"focal eq off by {Math.Abs(focal - p) / p} at r={r}");
        }
    }

    [Fact]
    public void EllipticSamples_StartAtPeriapsis_AndDensifyThere()
    {
        // e = 0.95 — THE Phase 3 acceptance eccentricity.
        OrbitalElements elements = Elliptic(0.95, 1.3e8);
        Vec3d[] points = OrbitSampler.SamplePositions(elements, 1024);

        Assert.Equal(elements.PeriapsisRadius, points[0].Length, elements.PeriapsisRadius * 1e-12);

        // "Adaptive density near periapsis" means: relative to naive
        // uniform-TIME sampling. Count samples in the periapsis half-plane
        // (cos ν > 0) and compare with the fraction of the PERIOD spent
        // there — uniform E must oversample it by a large factor. (Chords at
        // the two vertices are equal — an ellipse curves identically there —
        // so a chord comparison would test nothing.)
        double e = elements.Eccentricity;
        Vec3d periDir = points[0].Normalized();
        int nearPeriapsis = 0;
        foreach (Vec3d point in points)
            if (Vec3d.Dot(point.Normalized(), periDir) > 0.0)
                nearPeriapsis++;
        double sampleFraction = nearPeriapsis / (double)points.Length;

        // Period fraction with cos ν > 0: E* at ν = π/2 has cos E* = e;
        // M* = E* − e·sin E*; fraction = M*/π.
        double eStar = Math.Acos(e);
        double periodFraction = (eStar - e * Math.Sin(eStar)) / Math.PI;

        Assert.True(sampleFraction > 5.0 * periodFraction,
            $"sample fraction {sampleFraction} vs period fraction {periodFraction}");
        Assert.True(sampleFraction > 0.08, $"sample fraction {sampleFraction} too low");

        // Chord sagitta at periapsis stays subpixel at map zooms: the
        // deviation must be tiny relative to the periapsis radius of
        // curvature (PRECISION.md §14).
        Vec3d mid = (points[0] + points[1]) * 0.5;
        double sagitta = Math.Abs(mid.Length - MidpointConicRadius(elements, mid));
        Assert.True(sagitta < elements.SemiLatusRectum * 1e-3,
            $"sagitta {sagitta} too large vs p {elements.SemiLatusRectum}");

        static double MidpointConicRadius(in OrbitalElements el, in Vec3d direction)
        {
            Vec3d periDir = OrbitalMechanics.PositionAtEccentricAnomaly(el, 0.0).Normalized();
            double cosNu = Vec3d.Dot(direction.Normalized(), periDir);
            return el.SemiLatusRectum / (1.0 + el.Eccentricity * cosNu);
        }
    }

    [Fact]
    public void HyperbolicSamples_RespectMaxRadius_AndLieOnTheConic()
    {
        var elements = new OrbitalElements(
            -2.0e7, 1.5, 0.3, 0.8, 1.9, 0.0, 0.0, MuEarth);
        const double maxRadius = 5.0e8;
        double p = elements.SemiLatusRectum;
        Vec3d periDir = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, 0.0).Normalized();

        Vec3d[] points = OrbitSampler.SamplePositions(elements, 257, maxRadius);
        foreach (Vec3d point in points)
        {
            double r = point.Length;
            Assert.True(r <= maxRadius * (1.0 + 1e-9), $"r={r} beyond maxRadius");
            double cosNu = Vec3d.Dot(point / r, periDir);
            Assert.True(Math.Abs(r * (1.0 + elements.Eccentricity * cosNu) - p) <= 1e-9 * p);
        }

        // Symmetric arc: both endpoints at maxRadius, middle point at periapsis.
        Assert.Equal(maxRadius, points[0].Length, maxRadius * 1e-9);
        Assert.Equal(maxRadius, points[^1].Length, maxRadius * 1e-9);
        Assert.Equal(elements.PeriapsisRadius, points[128].Length, elements.PeriapsisRadius * 1e-9);
    }

    [Fact]
    public void Hyperbolic_RequiresFiniteMaxRadiusBeyondPeriapsis()
    {
        var elements = new OrbitalElements(-2.0e7, 1.5, 0.0, 0.0, 0.0, 0.0, 0.0, MuEarth);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositions(elements, 64));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositions(elements, 64, elements.PeriapsisRadius * 0.5));
    }

    [Fact]
    public void RejectsTinyPointCounts()
    {
        OrbitalElements elements = Elliptic(0.1, 1e7);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositions(elements, 7));
    }

    /// <summary>
    /// UAT-1 (Noah, 2026-07-12): zoomed to the vessel, the object sat
    /// visibly OFF its orbit line — the vessel rides the true conic while
    /// the 1024-vertex polyline's chord midpoint is ~sagitta away (611.778 m
    /// measured near the e=0.95 periapsis). Requirement: the DRAWN line must
    /// pass within ~1 m of the vessel at vessel-scale zoom. Fixed by
    /// splicing a dense local arc around the vessel's current anomaly
    /// (<see cref="OrbitSampler.SamplePositionsWithLocalArc"/>), which the
    /// renderer swaps in once the cached loop's sagitta would exceed a
    /// quarter pixel at the current zoom.
    /// </summary>
    [Fact]
    public void Uat1_OrbitLinePassesThroughTheVessel_AtVesselZoom()
    {
        OrbitalElements elements = Elliptic(0.95, 1.3e8);
        Vec3d[] loop = OrbitSampler.SamplePositions(elements, 1024);

        // Vessel halfway (in E) between the first two loop vertices — the
        // worst spot, right at periapsis. The raw cached loop still exhibits
        // the defect (it is only drawn as-is when that error is subpixel).
        double eVessel = 2.0 * Math.PI * 0.5 / 1024.0;
        Vec3d vessel = OrbitalMechanics.PositionAtEccentricAnomaly(elements, eVessel);
        Assert.True(DistanceToSegment(vessel, loop[0], loop[1]) > 600.0);

        // Vessel-scale zoom: MapCamera.MinDistance = 10 m ⇒ a quarter-pixel
        // sagitta budget of 0.25 · 10 m · (60° fov / 1080 px) ≈ 2.4 mm.
        const double maxSagitta = 2.4e-3;
        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, loop, eVessel, maxSagitta);

        double distance = DistanceToPolyline(vessel, drawn);
        Assert.True(distance < 1.0, $"vessel sits {distance:0.###} m off the drawn orbit polyline");
        // The arc passes exactly through the focus anomaly's conic point.
        Assert.True(distance <= 1e-9, $"focus vertex not exact: {distance} m");

        // The vessel STAYS on the line as it moves within a frame
        // (interpolated render positions share the arc built at tick time):
        // any conic point within half a loop segment of the focus must sit
        // inside the sagitta budget.
        foreach (double f in new[] { -0.49, -0.2, 0.1, 0.35, 0.49 })
        {
            Vec3d moved = OrbitalMechanics.PositionAtEccentricAnomaly(
                elements, eVessel + f * (2.0 * Math.PI / 1024.0));
            double d = DistanceToPolyline(moved, drawn);
            Assert.True(d <= maxSagitta * (1.0 + 1e-9),
                $"moved vessel (offset {f} segments) sits {d} m off the line");
        }
    }

    [Theory]
    [InlineData(0.0167, 1.5e11, 0.0, 0.5)]
    [InlineData(0.0167, 1.5e11, 2.1, 1.0)]
    [InlineData(0.5, 1.0e7, Math.PI, 1e-3)]
    [InlineData(0.95, 1.3e8, 0.003, 2.4e-3)]   // just past periapsis, min zoom
    [InlineData(0.95, 1.3e8, 3.6, 100.0)]      // apoapsis side, loose budget
    public void LocalArc_HugsTheConicNearTheFocus_WithinSagittaBudget(
        double e, double a, double focusE, double maxSagitta)
    {
        OrbitalElements elements = Elliptic(e, a);
        Vec3d[] loop = OrbitSampler.SamplePositions(elements, 256);
        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, loop, focusE, maxSagitta);

        // Probe the true conic within ± one loop segment of the focus — the
        // guaranteed arc coverage (the arc spans the focus segment plus one
        // full segment each side): every probe must sit within the budget.
        double segment = 2.0 * Math.PI / 256.0;
        for (int i = -20; i <= 20; i++)
        {
            double eProbe = focusE + i * segment / 20.0;
            Vec3d probe = OrbitalMechanics.PositionAtEccentricAnomaly(elements, eProbe);
            double d = DistanceToPolyline(probe, drawn);
            Assert.True(d <= maxSagitta * (1.0 + 1e-9),
                $"conic point at E={eProbe} sits {d} m off (budget {maxSagitta})");
        }
    }

    [Theory]
    [InlineData(0.0005)]                        // j = 0: replaced vertices wrap to N−1
    [InlineData(-0.0005)]                       // negative anomaly normalizes near 2π
    [InlineData(6.28)]                          // j = N−1: span reaches past 2π
    [InlineData(200.0)]                         // far unwrapped anomaly
    public void LocalArc_SpliceStaysAContinuousLoop_AcrossTheWrap(double focusE)
    {
        OrbitalElements elements = Elliptic(0.95, 1.3e8);
        Vec3d[] loop = OrbitSampler.SamplePositions(elements, 256);
        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, loop, focusE, 1.0);

        // The focus point is a vertex, exactly.
        Vec3d focusPoint = OrbitalMechanics.PositionAtEccentricAnomaly(elements, focusE);
        Assert.True(DistanceToPolyline(focusPoint, drawn) <= 1e-9);

        // Continuity: no chord of the spliced CLOSED loop (wrap included)
        // may exceed the raw loop's longest chord — a mis-ordered splice
        // would create a cross-orbit jump.
        double maxRaw = MaxChord(loop);
        double maxSpliced = MaxChord(drawn);
        Assert.True(maxSpliced <= maxRaw * (1.0 + 1e-12),
            $"spliced loop has a {maxSpliced} m chord vs raw max {maxRaw} m");

        static double MaxChord(Vec3d[] closedLoop)
        {
            double max = 0.0;
            for (int i = 0; i < closedLoop.Length; i++)
                max = Math.Max(max,
                    (closedLoop[(i + 1) % closedLoop.Length] - closedLoop[i]).Length);
            return max;
        }
    }

    [Fact]
    public void LocalArc_KeepsEveryUnreplacedLoopVertex_InOrder()
    {
        OrbitalElements elements = Elliptic(0.5, 1.0e7);
        Vec3d[] loop = OrbitSampler.SamplePositions(elements, 64);
        double segment = 2.0 * Math.PI / 64.0;
        double focusE = 10.4 * segment;          // inside segment j = 10
        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, loop, focusE, 1e-3);

        // Tail of the result must be loop[13], loop[14], …, loop[8] (mod 64):
        // everything except the replaced vertices 9, 10, 11, 12.
        int tail = 64 - 4;
        for (int m = 0; m < tail; m++)
            Assert.Equal(loop[(13 + m) % 64], drawn[drawn.Length - tail + m]);
    }

    /// <summary>
    /// The per-side vertex cap (16384) is an allocation backstop; a budget
    /// tight enough to hit it means the camera is within ~1 km of an
    /// AU-scale orbit's line. Behavior there: degrade smoothly — never
    /// throw, keep the focus vertex exact, keep the deviation at or below
    /// the capped-step sagitta bound a·(2ΔE/16384)²/8.
    /// </summary>
    [Fact]
    public void LocalArc_CapsPointCount_AndDegradesGracefully()
    {
        OrbitalElements elements = Elliptic(0.0167, 1.5e11);
        Vec3d[] loop = OrbitSampler.SamplePositions(elements, 256);
        const double absurdBudget = 1e-9;
        Vec3d[] drawn = OrbitSampler.SamplePositionsWithLocalArc(
            elements, loop, 0.7, absurdBudget);

        Assert.True(drawn.Length <= 2 * 16384 + 1 + loop.Length - 4);

        Vec3d focusPoint = OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0.7);
        Assert.True(DistanceToPolyline(focusPoint, drawn) <= 1e-9);

        double segment = 2.0 * Math.PI / 256.0;
        double cappedStep = 2.0 * segment / 16384.0;
        double cappedSagitta = 1.5e11 * cappedStep * cappedStep / 8.0;
        Vec3d probe = OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0.7 + segment / 3.0);
        Assert.True(DistanceToPolyline(probe, drawn) <= cappedSagitta * (1.0 + 1e-9));
    }

    [Fact]
    public void LocalArc_RejectsBadArguments()
    {
        OrbitalElements elliptic = Elliptic(0.5, 1.0e7);
        Vec3d[] loop = OrbitSampler.SamplePositions(elliptic, 64);

        var hyperbolic = new OrbitalElements(-2.0e7, 1.5, 0.0, 0.0, 0.0, 0.0, 0.0, MuEarth);
        Vec3d[] arc = OrbitSampler.SamplePositions(hyperbolic, 64, 5.0e8);
        Assert.Throws<ArgumentException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(hyperbolic, arc, 0.0, 1.0));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(elliptic, loop.AsSpan(0, 7), 0.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(elliptic, loop, 0.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(elliptic, loop, 0.0, -1.0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(elliptic, loop, double.NaN, 1.0));

        // A loop that does not start at periapsis (rolled by one vertex)
        // breaks the index math and must be rejected.
        var rolled = new Vec3d[loop.Length];
        for (int i = 0; i < loop.Length; i++)
            rolled[i] = loop[(i + 1) % loop.Length];
        Assert.Throws<ArgumentException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(elliptic, rolled, 0.0, 1.0));
    }

    /// <summary>
    /// Adversarial review wf_935f51ef-064: a radius-only origin guard
    /// false-accepts a rolled NEAR-CIRCULAR high-point-count loop (the roll
    /// changes vertex radii by only ~e·a·ΔE² ≈ 3e-7 relative at e=0.0167,
    /// n=1024 — under a 1e-6 radius tolerance). The guard must catch the
    /// roll by DIRECTION, not radius.
    /// </summary>
    [Fact]
    public void LocalArc_RejectsRolledLoop_EvenNearCircular()
    {
        OrbitalElements elements = Elliptic(0.0167, 1.5e11);
        Vec3d[] loop = OrbitSampler.SamplePositions(elements, 1024);
        var rolled = new Vec3d[loop.Length];
        for (int i = 0; i < loop.Length; i++)
            rolled[i] = loop[(i + 1) % loop.Length];
        Assert.Throws<ArgumentException>(
            () => OrbitSampler.SamplePositionsWithLocalArc(elements, rolled, 0.0, 1.0));
    }

    private static double DistanceToPolyline(in Vec3d p, Vec3d[] closedLoop)
    {
        double min = double.PositiveInfinity;
        for (int i = 0; i < closedLoop.Length; i++)
            min = Math.Min(min, DistanceToSegment(
                p, closedLoop[i], closedLoop[(i + 1) % closedLoop.Length]));
        return min;
    }

    private static double DistanceToSegment(in Vec3d p, in Vec3d a, in Vec3d b)
    {
        Vec3d ab = b - a;
        double t = Math.Clamp(Vec3d.Dot(p - a, ab) / ab.LengthSquared, 0.0, 1.0);
        return (p - (a + ab * t)).Length;
    }

    [Fact]
    public void PositionAtAnomaly_AgreesWithTimePropagation()
    {
        // Independent paths to the same point: solve Kepler for E at some t,
        // then geometric evaluation at that E must equal ToStateVectors(t).
        OrbitalElements elements = Elliptic(0.6, 2.0e7);
        const double t = 4321.0;
        double meanAnomaly = elements.MeanAnomalyAt(t);
        double ecc = KeplerSolver.SolveEccentricAnomaly(meanAnomaly, elements.Eccentricity);

        Vec3d geometric = OrbitalMechanics.PositionAtEccentricAnomaly(elements, ecc);
        Vec3d propagated = OrbitalMechanics.ToStateVectors(elements, t).Position;
        Assert.True((geometric - propagated).Length <= 1e-9 * propagated.Length);
    }
}
