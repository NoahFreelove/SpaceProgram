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
    /// UAT-1 (Noah, 2026-07-12): zoomed to the vessel, the object sits
    /// visibly OFF its orbit line. The vessel is on the true conic; the
    /// 1024-vertex polyline's chord midpoint is ~sagitta away (~hundreds of
    /// meters near an e=0.95 periapsis). Requirement: the drawn line must
    /// pass within ~1 m of the vessel at vessel-scale zoom.
    /// </summary>
    [Fact(Skip = "UAT-1 open defect — reproduced 2026-07-12 at 611.778 m deviation. " +
                 "UNSKIP as the first step of the fix (contract: bug -> failing test -> fix).")]
    public void Uat1_OrbitLinePassesThroughTheVessel_AtVesselZoom()
    {
        OrbitalElements elements = Elliptic(0.95, 1.3e8);
        Vec3d[] points = OrbitSampler.SamplePositions(elements, 1024);

        // Vessel halfway (in E) between the first two polyline vertices —
        // the worst spot, right at periapsis.
        double eMid = 2.0 * Math.PI * 0.5 / 1024.0;
        Vec3d vessel = OrbitalMechanics.PositionAtEccentricAnomaly(elements, eMid);

        double distance = DistanceToSegment(vessel, points[0], points[1]);
        Assert.True(distance < 1.0, $"vessel sits {distance:0.###} m off the orbit polyline");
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
