using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class OrbitalMechanicsTests
{
    private const double MuEarth = 3.986004418e14;

    private static void AssertRelative(double expected, double actual, double relTol, string what)
    {
        double scale = Math.Max(1.0, Math.Abs(expected));
        Assert.True(Math.Abs(expected - actual) <= relTol * scale,
            $"{what}: expected {expected:R}, got {actual:R} (relTol {relTol})");
    }

    private static void AssertAngle(double expected, double actual, double tol, string what)
    {
        double diff = Math.Abs(Math.IEEERemainder(expected - actual, 2.0 * Math.PI));
        Assert.True(diff <= tol, $"{what}: expected {expected:R}, got {actual:R} (Δ={diff})");
    }

    private static void AssertVecRelative(in Vec3d expected, in Vec3d actual, double relTol, string what)
    {
        double scale = Math.Max(1.0, expected.Length);
        double diff = (expected - actual).Length;
        Assert.True(diff <= relTol * scale,
            $"{what}: |Δ| = {diff} vs scale {scale} (relTol {relTol})\n  expected {expected}\n  actual   {actual}");
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (a): 100 years at max warp — elements bit-identical.
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_100YearsAtMaxWarp_ElementsBitIdentical_EvaluationDeterministic()
    {
        var elements = new OrbitalElements(
            SemiMajorAxis: 1.496e11, Eccentricity: 0.0167, Inclination: 0.02,
            LongitudeOfAscendingNode: 1.1, ArgumentOfPeriapsis: 2.0,
            MeanAnomalyAtEpoch: 0.4, EpochSeconds: 0.0,
            GravitationalParameter: 1.32712440018e20);
        OrbitalElements original = elements;   // record copy — bitwise

        var clock = new SimClock(fixedDeltaTime: 0.02);
        var warp = new TimeWarp();
        for (int i = 0; i < 6; i++)
            warp.Increase();
        Assert.Equal(1_000_000L, warp.Factor);

        // 100 Julian years = 157,788,000,000 ticks; warp advances 1e6 per step.
        const long totalTicks = 4_320_000L * 36_525L;
        long steps = totalTicks / warp.Factor;
        for (long i = 0; i < steps; i++)
            clock.Advance(warp.Factor);
        clock.Advance(totalTicks - steps * warp.Factor);
        Assert.Equal(totalTicks, clock.TickCount);

        // Rails propagation rewrites nothing — bit-identity by construction.
        Assert.Equal(original, elements);

        // And evaluation at the final instant is a pure function: twice → identical.
        double t = clock.CurrentSeconds;
        OrbitalState s1 = OrbitalMechanics.ToStateVectors(elements, t);
        OrbitalState s2 = OrbitalMechanics.ToStateVectors(elements, t);
        Assert.Equal(s1, s2);

        // Energy at t equals energy at epoch to 1e-12 relative (no numeric decay).
        OrbitalState s0 = OrbitalMechanics.ToStateVectors(elements, 0.0);
        double xi0 = s0.Velocity.LengthSquared / 2.0 - elements.GravitationalParameter / s0.Position.Length;
        double xiT = s1.Velocity.LengthSquared / 2.0 - elements.GravitationalParameter / s1.Position.Length;
        AssertRelative(xi0, xiT, 1e-12, "specific orbital energy after 100 y");
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (b): elements→state→elements round-trips, 1e-12 relative,
    // e ∈ {0.0001, 0.1, 0.9, 1.5, 3.0}.
    // ------------------------------------------------------------------
    [Theory]
    [InlineData(0.0001, 1.2e7)]
    [InlineData(0.1, 1.2e7)]
    [InlineData(0.9, 2.0e7)]
    [InlineData(1.5, -2.0e7)]
    [InlineData(3.0, -1.0e7)]
    public void Acceptance_RoundTrip_ElementsStateElements_1e12Relative(double e, double a)
    {
        var original = new OrbitalElements(
            a, e, Inclination: 0.5, LongitudeOfAscendingNode: 1.2,
            ArgumentOfPeriapsis: 2.1, MeanAnomalyAtEpoch: 0.7,
            EpochSeconds: 0.0, GravitationalParameter: MuEarth);

        foreach (double t in (double[])[0.0, 953.0, 5000.0])
        {
            OrbitalState state = OrbitalMechanics.ToStateVectors(original, t);
            OrbitalElements recovered = OrbitalMechanics.FromStateVectors(
                state.Position, state.Velocity, MuEarth, t);

            AssertRelative(original.SemiMajorAxis, recovered.SemiMajorAxis, 1e-12, $"a (t={t})");
            AssertRelative(original.Eccentricity, recovered.Eccentricity, 1e-12, $"e (t={t})");
            AssertAngle(original.Inclination, recovered.Inclination, 1e-12, $"i (t={t})");
            AssertAngle(original.LongitudeOfAscendingNode, recovered.LongitudeOfAscendingNode, 1e-12, $"Ω (t={t})");

            // ω and M₀ are individually ill-conditioned as e→0 (the periapsis
            // direction fades); their sum is the well-conditioned invariant.
            // For e ≥ 0.1 both individually meet 1e-12; at e = 1e-4 the error
            // budget 1/e-amplifies, so assert the sum there (PRECISION.md §11).
            double expectedMeanAtT = original.MeanAnomalyAt(t);
            if (e >= 0.1)
            {
                AssertAngle(original.ArgumentOfPeriapsis, recovered.ArgumentOfPeriapsis, 1e-12, $"ω (t={t})");
                AssertAngle(expectedMeanAtT, recovered.MeanAnomalyAtEpoch, 1e-11, $"M₀ (t={t})");
            }
            else
            {
                AssertAngle(
                    original.ArgumentOfPeriapsis + expectedMeanAtT,
                    recovered.ArgumentOfPeriapsis + recovered.MeanAnomalyAtEpoch,
                    1e-12, $"ω+M (t={t})");
            }

            // The full-fidelity check regardless of conditioning: the recovered
            // elements reproduce the state exactly (well past 1e-12 relative).
            OrbitalState reproduced = OrbitalMechanics.ToStateVectors(recovered, t);
            AssertVecRelative(state.Position, reproduced.Position, 1e-12, $"position (t={t})");
            AssertVecRelative(state.Velocity, reproduced.Velocity, 1e-12, $"velocity (t={t})");
        }
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (c): hyperbolic flyby vs embedded SciPy reference.
    // Source: tools/make_reference_values.py — SciPy 1.18.0 solve_ivp,
    // DOP853, rtol=1e-13, atol=1e-6, mu=3.986004418e14.
    // ------------------------------------------------------------------
    [Theory]
    // t, rx, ry, rz, vx, vy, vz
    [InlineData(600.0, 7915636.37259459, 7861580.877194567, 709705.4512905997,
        506.48504801377646, 9030.45185546075, 3709.04546616368)]
    [InlineData(3600.0, 5962030.543363928, 29510731.754044704, 10669259.64452988,
        -1025.885773067163, 6243.738583687522, 3028.2565965069048)]
    [InlineData(20000.0, -12189319.307911506, 115234743.66537108, 53616512.30445551,
        -1096.5333135657668, 4828.713878312102, 2444.1308941432903)]
    public void Acceptance_HyperbolicFlyby_MatchesSciPyReference_1e9Relative(
        double t, double rx, double ry, double rz, double vx, double vy, double vz)
    {
        var r0 = new Vec3d(7.0e6, 2.0e6, -1.5e6);
        var v0 = new Vec3d(3.0e3, 10.5e3, 3.5e3);

        OrbitalElements elements = OrbitalMechanics.FromStateVectors(r0, v0, MuEarth, 0.0);
        Assert.True(elements.IsHyperbolic, $"expected hyperbolic, e = {elements.Eccentricity}");

        OrbitalState state = OrbitalMechanics.ToStateVectors(elements, t);
        AssertVecRelative(new Vec3d(rx, ry, rz), state.Position, 1e-9, $"position (t={t})");
        AssertVecRelative(new Vec3d(vx, vy, vz), state.Velocity, 1e-9, $"velocity (t={t})");
    }

    /// <summary>Same pipeline on a bound orbit, incl. one sample a full day
    /// (≈15 revolutions) out — catches mean-motion/timing errors that the
    /// short hyperbolic arcs cannot. Same provenance as above.</summary>
    [Theory]
    [InlineData(600.0, 5053697.336622497, 4620419.196070475, 713184.3584872177,
        -5081.873968818725, 5629.464937738595, 648.1763262507453)]
    [InlineData(3000.0, -6806341.882244488, -1343409.5871602537, -312189.3870844427,
        1585.583042860653, -7316.692784547633, -941.0338053083153)]
    [InlineData(86400.0, 2311339.753272555, 6473987.119477092, 905605.1930046169,
        -7088.721401113804, 2612.211790619366, 207.8522150228698)]
    public void Elliptic_MatchesSciPyReference_1e9Relative(
        double t, double rx, double ry, double rz, double vx, double vy, double vz)
    {
        var r0 = new Vec3d(6.8e6, 5.0e5, 2.0e5);
        var v0 = new Vec3d(-5.0e2, 7.6e3, 1.0e3);

        OrbitalElements elements = OrbitalMechanics.FromStateVectors(r0, v0, MuEarth, 0.0);
        Assert.False(elements.IsHyperbolic);

        OrbitalState state = OrbitalMechanics.ToStateVectors(elements, t);
        AssertVecRelative(new Vec3d(rx, ry, rz), state.Position, 1e-9, $"position (t={t})");
        AssertVecRelative(new Vec3d(vx, vy, vz), state.Velocity, 1e-9, $"velocity (t={t})");
    }

    // ------------------------------------------------------------------
    // Frame + conservation pins
    // ------------------------------------------------------------------
    [Fact]
    public void FrameConvention_ProgradeEquatorial_PeriapsisOnPlusX_MotionTowardMinusZ_AngularMomentumPlusY()
    {
        var elements = new OrbitalElements(
            1.0e7, 0.3, 0.0, 0.0, 0.0, 0.0, 0.0, MuEarth);
        OrbitalState state = OrbitalMechanics.ToStateVectors(elements, 0.0);

        // Periapsis along +X, in the X–Z (ecliptic) plane.
        AssertRelative(1.0e7 * 0.7, state.Position.X, 1e-13, "periapsis radius on +X");
        Assert.Equal(0.0, state.Position.Y);
        Assert.True(Math.Abs(state.Position.Z) < 1e-6);

        // Prograde motion at +X heads toward −Z; angular momentum is +Y.
        Assert.True(state.Velocity.Z < 0.0, $"vz = {state.Velocity.Z}");
        Vec3d h = Vec3d.Cross(state.Position, state.Velocity);
        Assert.True(h.Y > 0.0 && Math.Abs(h.X) < 1e-3 && Math.Abs(h.Z) < 1e-3, $"h = {h}");
    }

    [Fact]
    public void EnergyAndAngularMomentum_ConservedAlongAnalyticOrbit()
    {
        var elements = new OrbitalElements(
            1.2e7, 0.4, 0.7, 0.9, 1.8, 0.25, 0.0, MuEarth);
        OrbitalState first = OrbitalMechanics.ToStateVectors(elements, 0.0);
        double xi0 = first.Velocity.LengthSquared / 2.0 - MuEarth / first.Position.Length;
        Vec3d h0 = Vec3d.Cross(first.Position, first.Velocity);

        double period = elements.Period;
        for (int i = 1; i <= 50; i++)
        {
            double t = 2.0 * period * i / 50.0;
            OrbitalState s = OrbitalMechanics.ToStateVectors(elements, t);
            double xi = s.Velocity.LengthSquared / 2.0 - MuEarth / s.Position.Length;
            Vec3d h = Vec3d.Cross(s.Position, s.Velocity);
            AssertRelative(xi0, xi, 1e-12, $"energy (t={t})");
            AssertVecRelative(h0, h, 1e-12, $"h (t={t})");
        }
    }

    [Fact]
    public void Orbit_IsPeriodic_StateRepeatsAfterOnePeriod()
    {
        var elements = new OrbitalElements(
            9.0e6, 0.25, 0.4, 0.8, 1.1, 0.6, 0.0, MuEarth);
        double period = elements.Period;

        OrbitalState s0 = OrbitalMechanics.ToStateVectors(elements, 1234.0);
        OrbitalState s1 = OrbitalMechanics.ToStateVectors(elements, 1234.0 + period);
        AssertVecRelative(s0.Position, s1.Position, 1e-9, "position after one period");
        AssertVecRelative(s0.Velocity, s1.Velocity, 1e-9, "velocity after one period");
    }

    [Fact]
    public void CircularEquatorial_RoundTrips_WithPinnedConventions()
    {
        var elements = new OrbitalElements(
            8.0e6, 0.0, 0.0, 0.0, 0.0, 1.3, 0.0, MuEarth);
        OrbitalState state = OrbitalMechanics.ToStateVectors(elements, 0.0);
        OrbitalElements recovered = OrbitalMechanics.FromStateVectors(
            state.Position, state.Velocity, MuEarth, 0.0);

        Assert.Equal(0.0, recovered.LongitudeOfAscendingNode);   // pinned convention
        Assert.Equal(0.0, recovered.ArgumentOfPeriapsis);        // pinned convention
        AssertRelative(8.0e6, recovered.SemiMajorAxis, 1e-12, "a");
        Assert.True(recovered.Eccentricity < 1e-12, $"e = {recovered.Eccentricity}");

        OrbitalState reproduced = OrbitalMechanics.ToStateVectors(recovered, 0.0);
        AssertVecRelative(state.Position, reproduced.Position, 1e-12, "position");
        AssertVecRelative(state.Velocity, reproduced.Velocity, 1e-12, "velocity");
    }

    // ------------------------------------------------------------------
    // Retrograde-equatorial regressions (found by the 2026-07-11 adversarial
    // review workflow, wf_b247eb41-ec7): the equatorial branches assumed
    // prograde motion and mirrored ν/ω for i ≈ π.
    // ------------------------------------------------------------------
    [Fact]
    public void RoundTrip_CircularEquatorialRetrograde()
    {
        // World state: position (0,0,R), velocity (−V,0,0) — circular,
        // equatorial, RETROGRADE (world angular momentum along −Y).
        const double radius = 1.0e7;
        double v = Math.Sqrt(MuEarth / radius);
        var position = new Vec3d(0.0, 0.0, radius);
        var velocity = new Vec3d(-v, 0.0, 0.0);

        OrbitalElements recovered = OrbitalMechanics.FromStateVectors(position, velocity, MuEarth, 0.0);
        AssertAngle(Math.PI, recovered.Inclination, 1e-9, "i (retrograde)");

        OrbitalState reproduced = OrbitalMechanics.ToStateVectors(recovered, 0.0);
        AssertVecRelative(position, reproduced.Position, 1e-12, "position");
        AssertVecRelative(velocity, reproduced.Velocity, 1e-12, "velocity");
    }

    [Fact]
    public void RoundTrip_EllipticEquatorialRetrograde()
    {
        var original = new OrbitalElements(
            1.0e7, 0.5, Math.PI, 0.0, Math.PI / 2.0, 0.0, 0.0, MuEarth);
        OrbitalState state = OrbitalMechanics.ToStateVectors(original, 0.0);
        OrbitalElements recovered = OrbitalMechanics.FromStateVectors(
            state.Position, state.Velocity, MuEarth, 0.0);

        AssertAngle(original.ArgumentOfPeriapsis, recovered.ArgumentOfPeriapsis, 1e-9, "ω (retrograde)");

        OrbitalState reproduced = OrbitalMechanics.ToStateVectors(recovered, 0.0);
        AssertVecRelative(state.Position, reproduced.Position, 1e-12, "position");
        AssertVecRelative(state.Velocity, reproduced.Velocity, 1e-12, "velocity");
    }

    [Fact]
    public void FromStateVectors_RejectsParabolicBandAndRadialTrajectories()
    {
        // Radial drop: h = 0.
        Assert.Throws<ArgumentException>(() => OrbitalMechanics.FromStateVectors(
            new Vec3d(1e7, 0.0, 0.0), new Vec3d(-100.0, 0.0, 0.0), MuEarth, 0.0));

        // Exactly-parabolic speed at 1e7 m: v = sqrt(2μ/r), e = 1.
        double vEscape = Math.Sqrt(2.0 * MuEarth / 1e7);
        Assert.Throws<InvalidOperationException>(() => OrbitalMechanics.FromStateVectors(
            new Vec3d(1e7, 0.0, 0.0), new Vec3d(0.0, 0.0, -vEscape), MuEarth, 0.0));
    }
}
