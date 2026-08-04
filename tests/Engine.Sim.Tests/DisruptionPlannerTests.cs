using System;
using System.Linq;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 5 (design record §9, spec pin (h), PRECISION §46): the
/// disruption planner's closed-form mass-and-angular-momentum-conserving
/// solve. Pure planning — no mutation, no <see cref="BodyStateController"/>
/// involved at all (<see cref="DisruptionPlanner.PlanRing"/> is a public
/// static function of its inputs).
/// </summary>
/// <remarks>
/// <para>
/// Reference: tools/gen_disruption_reference.py (CPython 3.12), captured
/// 2026-08-03, FIX ROUND 2 (post-review). Every case below uses a 3-level
/// Sun → Earth → Luna hierarchy (real-ish orbital parameters) so that
/// Earth — the disrupted body's parent, and thus the debris ring's own
/// parent — has a FINITE <see cref="CelestialBody.SoiRadius"/> to validate
/// against (a root body's SOI is infinite, which would make the new SOI
/// refusal path untestable).
/// </para>
/// <para>
/// Cases, all sharing the same Luna-like target (a 3.844e8, e 0.0549,
/// i 0.0895, Ω 0.4, ω 5.5, M₀ 2.1, epoch 0, parent μ 3.986e14, target μ
/// 4.9e12) unless noted:
/// <list type="bullet">
/// <item>seed=1142, N=8, bandHalfWidthFraction=0.1 (HAPPY PATH — all 8
/// masses positive): the main conservation pins.</item>
/// <item>seed=42 (the brief's own literal reference seed), N=8, f=0.1:
/// J Jᵀ IS positive definite, but one of the eight masses comes out
/// negative — PlanRing must refuse. Found empirically by simply running
/// the brief's headline reference case.</item>
/// <item>seed=1, N=4, bandHalfWidthFraction=1e-10: an extremely narrow
/// band collapses the drawn population toward a single orbital plane,
/// making J Jᵀ genuinely rank-deficient (not merely N &lt; 4, which is now
/// rejected up front as an argument error) — refuses via the "not positive
/// definite" path.</item>
/// <item>i=0 (exactly equatorial target), N=8, bandHalfWidthFraction=0.1
/// (the CONVENTIONAL band, fix round 2 — an earlier round shipped
/// bandHalfWidthFraction=0.9 as a "wide band" workaround; review correctly
/// rejected it and identified the real fix, the degenerate-pole rule on
/// <see cref="DisruptionPlanner.PlanRing"/>): the spec's own headline
/// "shatter a body into a ring" case. Seed swept from 0 upward
/// deterministically; first success is seed=35 (40 of the first 500 seeds
/// succeed).</item>
/// </list>
/// </para>
/// </remarks>
public class DisruptionPlannerTests
{
    private const string SystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Earth", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0895, "raan": 0.4,
                             "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 } }
              ] }
          ] }
        """;

    // Same hierarchy, Luna's own inclination forced to exactly 0 (the
    // spec's headline "equatorial ring" case).
    private const string EquatorialSystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Earth", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0, "raan": 0.4,
                             "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 } }
              ] }
          ] }
        """;

    // Same Luna orbit, but Earth's OWN orbit around the Sun is pulled in
    // close enough that Earth.SoiRadius (~4.08e8 m) sits strictly between
    // Luna's own apoapsis (~4.055e8 m, so the loader's own
    // "child-outside-soi" rule still accepts this system) and the happy
    // path's drawn max apoapsis (~4.149e8 m at seed=1142) — so the SAME
    // seed that succeeds against the main system's generous SOI (~9.2e8 m)
    // deterministically trips the new SOI-refusal path here.
    private const string SmallSoiSystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Earth", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 6.6e10, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0895, "raan": 0.4,
                             "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 } }
              ] }
          ] }
        """;

    private const double TimeSeconds = 86400.0;
    private const double BandHalfWidthFraction = 0.1;
    private const int ReferenceParticleCount = 8;
    private const ulong HappyPathSeed = 1142UL;
    private const ulong NegativeMassSeed = 42UL;

    private static (StarSystem System, CelestialBody Luna) NewWorld(string json = SystemJson)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        return (system, system["Luna"]);
    }

    // Reference masses: tools/gen_disruption_reference.py, HAPPY PATH block
    // (seed=1142, N=8, bandHalfWidthFraction=0.1, t=86400.0), fix round 1.
    private static readonly double[] ReferenceHappyMasses =
    [
        1.0359928755999363e+22,
        7.080240094162973e+21,
        1.1594695224062974e+22,
        9.102457785381056e+21,
        8.46047561302618e+21,
        8.850506057974403e+21,
        1.0961517101828192e+22,
        7.009418204843774e+21,
    ];

    private const double ReferenceTotalMass = 7.3419238837279e+22;
    private static readonly Vec3d ReferenceAngularMomentum =
        new(9.9879009098219e+32, 2.8580709868370517e+34, 2.3623607161039792e+33);

    private const double ReferenceMinPeriapsis = 362070581.4907928;
    private const double ReferenceMaxApoapsis = 414889865.61193645;
    private const double ReferenceMaxInclination = 0.10683242550974456;

    // Reference masses for the equatorial headline case (i=0, N=8,
    // bandHalfWidthFraction=0.1 — the CONVENTIONAL band, fix round 2).
    // Seed=35 is the FIRST success sweeping from seed=0 upward (40 of the
    // first 500 seeds succeed) — see
    // PlanRing_EquatorialTarget_SucceedsAndConserves_HeadlineRingCase.
    private const ulong EquatorialFirstSuccessSeed = 35UL;

    private static readonly double[] ReferenceEquatorialMasses =
    [
        2.42976664942637e+21,
        5.202238992171e+21,
        5.812292373459488e+21,
        8.11023708980182e+21,
        1.9512344357789615e+22,
        1.5185838161365268e+22,
        3.1572625955313743e+21,
        1.4009258617733814e+22,
    ];

    // ---- happy path: bit-exact vs. the Python reference --------------------

    [Fact]
    public void PlanRing_HappyPathReference_MassesMatchGeneratorBitExact()
    {
        (_, CelestialBody luna) = NewWorld();

        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.Equal(ReferenceParticleCount, plan.ParticleMasses.Count);
        for (int i = 0; i < ReferenceHappyMasses.Length; i++)
            Assert.Equal(ReferenceHappyMasses[i], plan.ParticleMasses[i]);
    }

    [Fact]
    public void PlanRing_HappyPathReference_TotalMassAndAngularMomentumMatchGenerator()
    {
        (_, CelestialBody luna) = NewWorld();

        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.Equal(ReferenceTotalMass, plan.PlannedTotalMass);
        Assert.Equal(ReferenceAngularMomentum.X, plan.PlannedAngularMomentum.X);
        Assert.Equal(ReferenceAngularMomentum.Y, plan.PlannedAngularMomentum.Y);
        Assert.Equal(ReferenceAngularMomentum.Z, plan.PlannedAngularMomentum.Z);
    }

    // ---- pin (h): conservation to 1e-10 relative, with margin --------------

    [Fact]
    public void PlanRing_HappyPath_TotalMassConservesTo1e12Relative()
    {
        (_, CelestialBody luna) = NewWorld();
        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        double achievedMass = plan.ParticleMasses.Sum();
        double relativeError = Math.Abs(achievedMass - plan.PlannedTotalMass) / plan.PlannedTotalMass;
        Assert.True(relativeError < 1e-12, $"relative mass error = {relativeError}");
    }

    [Fact]
    public void PlanRing_HappyPath_AngularMomentumConservesTo1e10Relative_PinH()
    {
        (_, CelestialBody luna) = NewWorld();
        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        var achieved = Vec3d.Zero;
        for (int i = 0; i < plan.ParticleOrbits.Count; i++)
        {
            OrbitalState state = OrbitalMechanics.ToStateVectors(plan.ParticleOrbits[i], TimeSeconds);
            Vec3d ell = Vec3d.Cross(state.Position, state.Velocity);
            achieved += plan.ParticleMasses[i] * ell;
        }

        double diffMagnitude = (achieved - plan.PlannedAngularMomentum).Length;
        double relativeError = diffMagnitude / plan.PlannedAngularMomentum.Length;
        Assert.True(relativeError < 1e-10, $"relative L error = {relativeError}");
    }

    [Fact]
    public void PlanRing_HappyPath_EveryMassIsPositive()
    {
        (_, CelestialBody luna) = NewWorld();
        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.All(plan.ParticleMasses, m => Assert.True(m > 0.0, $"mass {m} was not > 0"));
    }

    // ---- FieldSpec consistency ----------------------------------------------

    [Fact]
    public void PlanRing_HappyPath_FieldSpecFieldsMatchPlanAndDrawnPopulation()
    {
        (StarSystem system, CelestialBody luna) = NewWorld();
        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.Same(system["Earth"], plan.FieldSpec.Parent);
        Assert.Equal(HappyPathSeed, plan.FieldSpec.Seed);
        Assert.Equal(ReferenceParticleCount, plan.FieldSpec.ParticleCount);
        Assert.Equal(plan.PlannedTotalMass, plan.FieldSpec.TotalMassKg);
        Assert.Equal(ReferenceTotalMass, plan.FieldSpec.TotalMassKg);

        double expectedMinPeriapsis = plan.ParticleOrbits.Min(o => o.PeriapsisRadius);
        double expectedMaxApoapsis = plan.ParticleOrbits.Max(o => o.ApoapsisRadius);
        double expectedMaxInclination = plan.ParticleOrbits.Max(o => o.Inclination);
        Assert.Equal(expectedMinPeriapsis, plan.FieldSpec.MinPeriapsis);
        Assert.Equal(expectedMaxApoapsis, plan.FieldSpec.MaxApoapsis);
        Assert.Equal(expectedMaxInclination, plan.FieldSpec.MaxInclination);

        // Also pinned bit-exact against the Python reference.
        Assert.Equal(ReferenceMinPeriapsis, plan.FieldSpec.MinPeriapsis);
        Assert.Equal(ReferenceMaxApoapsis, plan.FieldSpec.MaxApoapsis);
        Assert.Equal(ReferenceMaxInclination, plan.FieldSpec.MaxInclination);

        // Clamp guarantees (fix round 1, IMPORTANT 3c): MaxInclination is
        // constructible by Task 4's own DebrisFieldSpec validation.
        Assert.True(plan.FieldSpec.MaxInclination is >= 0.0 and <= Math.PI);
        Assert.True(plan.FieldSpec.MaxApoapsis < system["Earth"].SoiRadius);

        Assert.True(double.IsFinite(plan.FieldSpec.MeanParticleRadius) && plan.FieldSpec.MeanParticleRadius > 0.0);
        Assert.True(double.IsFinite(plan.FieldSpec.DragArea) && plan.FieldSpec.DragArea > 0.0);
        Assert.Equal(
            Math.PI * plan.FieldSpec.MeanParticleRadius * plan.FieldSpec.MeanParticleRadius,
            plan.FieldSpec.DragArea);
    }

    // ---- determinism ---------------------------------------------------------

    [Fact]
    public void PlanRing_TwoCallsSameInputs_AreBitIdentical()
    {
        (_, CelestialBody luna) = NewWorld();

        DisruptionPlan first = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);
        DisruptionPlan second = DisruptionPlanner.PlanRing(
            luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.Equal(first.ParticleMasses, second.ParticleMasses);
        Assert.Equal(first.ParticleOrbits, second.ParticleOrbits);
        Assert.Equal(first.PlannedTotalMass, second.PlannedTotalMass);
        Assert.Equal(first.PlannedAngularMomentum, second.PlannedAngularMomentum);
        Assert.Equal(first.FieldSpec, second.FieldSpec);
    }

    // ---- the equatorial headline case (fix round 1, IMPORTANT 3d) ----------

    [Fact]
    public void PlanRing_EquatorialTarget_SucceedsAndConserves_HeadlineRingCase()
    {
        // The spec's own headline "shatter a body into a ring" scenario: an
        // exactly-equatorial target, so L's off-axis components are EXACTLY
        // zero (not just small).
        //
        // Fix round 2 (adjudicated): an earlier round shipped
        // bandHalfWidthFraction=0.9 here as a "wide band" workaround; review
        // rejected it and identified the actual cause — at i0=0 there is no
        // ascending node, so Ω is not merely small, it is PHYSICALLY
        // MEANINGLESS, and banding a meaningless coordinate manufactures an
        // artificial one-sided tilt fan. DisruptionPlanner.PlanRing now
        // draws Ω freely over [0, 2π) whenever the inclination band touches
        // the degenerate pole (i0 <= deltaI), which restores the
        // CONVENTIONAL bandHalfWidthFraction=0.1 used everywhere else in
        // this file. No solver change was needed.
        //
        // Seed swept deterministically from 0 upward (not cherry-picked for
        // margin): seed=35 is the FIRST success, and 40 of the first 500
        // seeds succeed at N=8, bandHalfWidthFraction=0.1 — see the fix
        // round 2 report for the full sweep.
        (_, CelestialBody luna) = NewWorld(EquatorialSystemJson);

        DisruptionPlan plan = DisruptionPlanner.PlanRing(
            luna, 8, EquatorialFirstSuccessSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.Equal(8, plan.ParticleMasses.Count);
        for (int i = 0; i < ReferenceEquatorialMasses.Length; i++)
            Assert.Equal(ReferenceEquatorialMasses[i], plan.ParticleMasses[i]);
        Assert.All(plan.ParticleMasses, m => Assert.True(m > 0.0, $"mass {m} was not > 0"));

        // The target's own L has EXACTLY zero off-axis components (i=0).
        Assert.Equal(0.0, plan.PlannedAngularMomentum.X);
        Assert.Equal(0.0, plan.PlannedAngularMomentum.Z);

        var achieved = Vec3d.Zero;
        for (int i = 0; i < plan.ParticleOrbits.Count; i++)
        {
            OrbitalState state = OrbitalMechanics.ToStateVectors(plan.ParticleOrbits[i], TimeSeconds);
            Vec3d ell = Vec3d.Cross(state.Position, state.Velocity);
            achieved += plan.ParticleMasses[i] * ell;
        }
        double relativeError = (achieved - plan.PlannedAngularMomentum).Length / plan.PlannedAngularMomentum.Length;
        // Measured residual ~5.3e-15 — about 1.9e4x margin inside pin (h)'s
        // 1e-10 bound.
        Assert.True(relativeError < 1e-10, $"relative L error = {relativeError}");

        double achievedMass = plan.ParticleMasses.Sum();
        double relativeMassError = Math.Abs(achievedMass - plan.PlannedTotalMass) / plan.PlannedTotalMass;
        Assert.True(relativeMassError < 1e-12, $"relative mass error = {relativeMassError}");
    }

    [Fact]
    public void PlanRing_EquatorialTarget_SeedSweepFromZero_MatchesRecordedCount()
    {
        // Pins the sweep evidence itself, not just its result: the same
        // deterministic sweep (seed 0..499) that found seed=35 as the first
        // success and 40 total successes — re-run here so a future change
        // to the degenerate-pole rule or the solver shows up as a test
        // failure, not just a stale comment.
        (_, CelestialBody luna) = NewWorld(EquatorialSystemJson);

        int firstSuccess = -1;
        int successCount = 0;
        for (ulong seed = 0; seed < 500; seed++)
        {
            try
            {
                DisruptionPlanner.PlanRing(luna, 8, seed, BandHalfWidthFraction, TimeSeconds);
                successCount++;
                if (firstSuccess < 0) firstSuccess = (int)seed;
            }
            catch (InvalidOperationException)
            {
                // Expected for most seeds — a random draw hitting an exact
                // zero angular-momentum target is not the common case.
            }
        }

        Assert.Equal((int)EquatorialFirstSuccessSeed, firstSuccess);
        Assert.Equal(40, successCount);
    }

    // ---- Omega-origin invariance (fix round 1, IMPORTANT 3a) ----------------

    [Fact]
    public void PlanRing_OmegaOriginInvariance_SameAngleDifferentlyRepresented_ProducesBitIdenticalPlan()
    {
        // Ω=1.0 and Ω=1.0+2π describe the identical physical orbit. 1.0 was
        // chosen (rather than the main reference's 0.4) because it happens
        // to round-trip EXACTLY through ordinary double "+2π then reduce
        // mod 2π" — verified empirically; NOT every angle does (0.4 does
        // not, an IEEE-754 fact about the addition itself, independent of
        // DisruptionPlanner.NormalizeAngleToTwoPi's own correctness — see
        // that method's doc comment).
        double raan1 = 1.0;
        double raan2 = 1.0 + 2.0 * Math.PI;

        string json1 = OmegaSystemJson(raan1);
        string json2 = OmegaSystemJson(raan2);
        (_, CelestialBody luna1) = NewWorld(json1);
        (_, CelestialBody luna2) = NewWorld(json2);

        DisruptionPlan plan1 = DisruptionPlanner.PlanRing(luna1, 8, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);
        DisruptionPlan plan2 = DisruptionPlanner.PlanRing(luna2, 8, HappyPathSeed, BandHalfWidthFraction, TimeSeconds);

        Assert.Equal(plan1.ParticleMasses, plan2.ParticleMasses);
        Assert.Equal(plan1.ParticleOrbits, plan2.ParticleOrbits);
        Assert.Equal(plan1.PlannedTotalMass, plan2.PlannedTotalMass);
        Assert.Equal(plan1.PlannedAngularMomentum, plan2.PlannedAngularMomentum);
    }

    private static string OmegaSystemJson(double raan) => $$"""
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Earth", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0895, "raan": {{raan:R}},
                             "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 } }
              ] }
          ] }
        """;

    // ---- refusal: negative mass ----------------------------------------------

    [Fact]
    public void PlanRing_NegativeMassReferenceCase_RefusesWithActionableMessage()
    {
        (_, CelestialBody luna) = NewWorld();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            DisruptionPlanner.PlanRing(
                luna, ReferenceParticleCount, NegativeMassSeed, BandHalfWidthFraction, TimeSeconds));

        Assert.Contains("non-positive", ex.Message, StringComparison.OrdinalIgnoreCase);
        // Honesty fix (round 1, IMPORTANT 4; corrected round 2, NEW FINDING
        // 1): the PRIMARY remedy is a different seed. An earlier claim that
        // this seed "refuses across every bandHalfWidthFraction from 0.01
        // to 0.99" was simply WRONG — re-swept against the FINAL code
        // (bandHalfWidthFraction 0.01-0.99, step 0.01) and it actually
        // succeeds for 21 of 99 values, forming the contiguous band
        // [0.15, 0.35]. The honest claim is narrower: widening the band is
        // not a RELIABLE fix (78 of 99 values still fail — 9 genuinely
        // infeasible just below the success band, 69 feasible but the
        // minimum-norm point isn't positive, via two distinct mechanisms —
        // see PlanRing's own XML docs) — trying a different seed is the
        // remedy that always works eventually.
        Assert.Contains("different seed", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wider", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("particles", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- refusal: J J^T not positive definite (genuinely rank-deficient) ----

    [Fact]
    public void PlanRing_ExtremelyNarrowBand_RefusesNotPositiveDefinite()
    {
        // N=4 (the new minimum) with an extremely narrow band collapses the
        // drawn population toward a single orbital plane — genuinely
        // rank-deficient, not merely N < 4 (which is now an argument error,
        // see PlanRing_ParticleCountBelowMinimum_ThrowsArgumentException).
        (_, CelestialBody luna) = NewWorld();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            DisruptionPlanner.PlanRing(luna, 4, 1UL, 1e-10, TimeSeconds));

        Assert.Contains("positive definite", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("different seed", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wider", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- refusal: population reaches/exceeds the parent's SOI --------------

    [Fact]
    public void PlanRing_MaxApoapsisAtOrBeyondParentSoi_RefusesWithActionableMessage()
    {
        // Same seed/params as the happy path (which succeeds against the
        // main system's generous ~9.2e8 m Earth SOI), but this system's
        // Earth SOI (~4.08e8 m) sits strictly between Luna's own apoapsis
        // (~4.055e8 m, so the JSON still loads) and the drawn max apoapsis
        // (~4.149e8 m) — deterministically trips the new SOI check.
        (StarSystem system, CelestialBody luna) = NewWorld(SmallSoiSystemJson);
        Assert.True(luna.Orbit!.Value.ApoapsisRadius < system["Earth"].SoiRadius,
            "test setup invariant: Luna's own orbit must still load under this SOI");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            DisruptionPlanner.PlanRing(luna, ReferenceParticleCount, HappyPathSeed, BandHalfWidthFraction, TimeSeconds));

        Assert.Contains("sphere of influence", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("different seed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- argument validation --------------------------------------------------

    [Fact]
    public void PlanRing_NullTarget_ThrowsArgumentNull()
    {
        Assert.Throws<ArgumentNullException>(() =>
            DisruptionPlanner.PlanRing(null!, 8, 1UL, 0.1, TimeSeconds));
    }

    [Fact]
    public void PlanRing_RootBodyWithNoParent_ThrowsArgumentException()
    {
        (StarSystem system, _) = NewWorld();
        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            DisruptionPlanner.PlanRing(system["Sun"], 8, 1UL, 0.1, TimeSeconds));
        Assert.Contains("parent", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // CRITICAL fix (round 1): particleCount < 4 used to be accepted and
    // could silently return a plan violating pin (h) by up to 2.4e-1
    // relative (roundoff lets J J^T's tiny pivots slip past the solver's
    // own hard gate for a system singular by construction). Now rejected
    // up front as an argument error for every value below the new minimum.
    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PlanRing_ParticleCountBelowMinimum_ThrowsArgumentException(int particleCount)
    {
        (_, CelestialBody luna) = NewWorld();
        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            DisruptionPlanner.PlanRing(luna, particleCount, 1UL, 0.1, TimeSeconds));
        Assert.Contains(">= 4", ex.Message);
    }

    [Fact]
    public void MinimumParticleCount_IsExactlyFour()
    {
        Assert.Equal(4, DisruptionPlanner.MinimumParticleCount);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void PlanRing_BandHalfWidthFractionOutOfOpenUnitRange_ThrowsArgumentException(double f)
    {
        (_, CelestialBody luna) = NewWorld();
        Assert.Throws<ArgumentException>(() => DisruptionPlanner.PlanRing(luna, 8, 1UL, f, TimeSeconds));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void PlanRing_NonFiniteTimeSeconds_ThrowsArgumentException(double t)
    {
        (_, CelestialBody luna) = NewWorld();
        Assert.Throws<ArgumentException>(() => DisruptionPlanner.PlanRing(luna, 8, 1UL, 0.1, t));
    }

    // ---- PRECISION-facing constants --------------------------------------------

    [Fact]
    public void GravitationalConstant_IsThePinnedGameplayValue()
    {
        Assert.Equal(6.674e-11, DisruptionPlanner.GravitationalConstant);
    }

    [Fact]
    public void AssumedDebrisDensity_IsThePinnedGameplayValue()
    {
        Assert.Equal(3000.0, DisruptionPlanner.AssumedDebrisDensity);
    }
}
