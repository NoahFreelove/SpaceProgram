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
/// Reference: tools/gen_disruption_reference.py (CPython 3.12), captured
/// 2026-08-03. All three cases below share the SAME Luna-like target (a
/// 3.844e8, e 0.0549, i 0.0895, raan 0.4, argPe 5.5, M0 2.1, epoch 0, parent
/// mu 3.986e14, target mu 4.9e12), N=8, bandHalfWidthFraction=0.1,
/// t=86400.0 — differing only by seed (and, for the not-positive-definite
/// case, N):
/// <list type="bullet">
/// <item>seed=1514 (HAPPY PATH — all 8 masses positive, ~85% margin against
/// the mean particle mass): the main conservation pins.</item>
/// <item>seed=42 (the brief's own literal reference seed): J J^T IS
/// positive definite, but two of the eight masses come out negative —
/// PlanRing must refuse. Found empirically by simply running the brief's
/// headline reference case; see the generator's module docstring for the
/// full "why banded inclination/RAAN, why this still isn't enough at
/// seed=42" analysis.</item>
/// <item>N=3, seed=1: fewer particles than the 4x4 system's rank makes
/// J J^T singular by construction — refuses via the OTHER path.</item>
/// </list>
/// </remarks>
public class DisruptionPlannerTests
{
    private const string SystemJson = """
        { "name": "Earth", "mu": 3.986e14, "radius": 6.371e6,
          "children": [
            { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
              "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0895, "raan": 0.4,
                         "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 } }
          ] }
        """;

    private const double TimeSeconds = 86400.0;
    private const double BandHalfWidthFraction = 0.1;
    private const int ReferenceParticleCount = 8;
    private const ulong HappyPathSeed = 1514UL;
    private const ulong NegativeMassSeed = 42UL;

    private static (StarSystem System, CelestialBody Luna) NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        return (system, system["Luna"]);
    }

    // Reference masses: tools/gen_disruption_reference.py, HAPPY PATH block
    // (seed=1514, N=8, bandHalfWidthFraction=0.1, t=86400.0).
    private static readonly double[] ReferenceHappyMasses =
    [
        9.300614282922013e+21,
        1.146414152695854e+22,
        9.425466038192708e+21,
        7.846061152317024e+21,
        8.292092129141745e+21,
        8.604390609937817e+21,
        9.492608932510565e+21,
        8.993864165298539e+21,
    ];

    private const double ReferenceTotalMass = 7.3419238837279e+22;
    private static readonly Vec3d ReferenceAngularMomentum =
        new(9.9879009098219e+32, 2.8580709868370517e+34, 2.3623607161039792e+33);

    private const double ReferenceMinPeriapsis = 363902762.7776052;
    private const double ReferenceMaxApoapsis = 432096362.8417802;
    private const double ReferenceMaxInclination = 0.0933476023085737;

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

    // ---- refusal: negative mass ----------------------------------------------

    [Fact]
    public void PlanRing_NegativeMassReferenceCase_RefusesWithActionableMessage()
    {
        (_, CelestialBody luna) = NewWorld();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            DisruptionPlanner.PlanRing(
                luna, ReferenceParticleCount, NegativeMassSeed, BandHalfWidthFraction, TimeSeconds));

        Assert.Contains("non-positive", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wider", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("particles", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- refusal: J J^T not positive definite (degenerate draw set) ---------

    [Fact]
    public void PlanRing_FewerThanFourParticles_RefusesNotPositiveDefinite()
    {
        (_, CelestialBody luna) = NewWorld();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            DisruptionPlanner.PlanRing(luna, 3, 1UL, BandHalfWidthFraction, TimeSeconds));

        Assert.Contains("positive definite", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("wider", ex.Message, StringComparison.OrdinalIgnoreCase);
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
            DisruptionPlanner.PlanRing(system["Earth"], 8, 1UL, 0.1, TimeSeconds));
        Assert.Contains("parent", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlanRing_ParticleCountZeroOrNegative_ThrowsArgumentException()
    {
        (_, CelestialBody luna) = NewWorld();
        Assert.Throws<ArgumentException>(() => DisruptionPlanner.PlanRing(luna, 0, 1UL, 0.1, TimeSeconds));
        Assert.Throws<ArgumentException>(() => DisruptionPlanner.PlanRing(luna, -3, 1UL, 0.1, TimeSeconds));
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
