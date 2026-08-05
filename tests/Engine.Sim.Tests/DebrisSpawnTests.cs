using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 4 (design record §9.2–§9.3/§9.7, addendum §5.2/B12): the
/// debris DATA MODEL, seeded deterministic spawn, and system-wide caps —
/// no stepping, no collision, no public spawn (that arrives via Task 6's
/// <c>BodyTransaction</c>). Reached via reflection for every internal
/// member, same house pattern as <see cref="HierarchyPlumbingTests"/> /
/// <see cref="BodyStateControllerTests"/> — no InternalsVisibleTo.
/// </summary>
public class DebrisSpawnTests
{
    // Root star (mu=1e20) + one child "P" (mu=1e12, radius=1e6, a=1e11):
    // SoiRadius = a*(mu/muParent)^0.4 = 1e11*(1e-8)^0.4 ~= 6.31e7 m -- ample
    // room for every MinPeriapsis/MaxApoapsis band exercised below (all
    // <= 3.0e6 m) with a comfortable multi-order margin for the
    // beyond-the-SOI refusal tests too.
    private const string SystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Controller) NewWorld(string json = SystemJson)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        return (system, clock, vessels, controller);
    }

    // A minimal, always-valid spec to `with`-mutate one field at a time for
    // the refusal tests below.
    private static DebrisFieldSpec ValidSpec(CelestialBody parent) =>
        new(parent, 7UL, 4, 400.0, 2.0e6, 3.0e6, 0.3, 1.0, 1.0);

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static DebrisField SpawnField(BodyStateController controller, in DebrisFieldSpec spec)
    {
        MethodInfo method = typeof(BodyStateController).GetMethod(
            "SpawnFieldInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("SpawnFieldInternal not found.");
        object?[] args = [spec];
        return (DebrisField)method.Invoke(controller, args)!;
    }

    private static void StepPhysics(
        DebrisParticle particle, in Vec3d position, in Vec3d velocity, in Vec3d previousPosition) =>
        Invoke(typeof(DebrisParticle), particle, "StepPhysicsInternal", position, velocity, previousPosition);

    private static void PromoteToPhysics(DebrisParticle particle, in OrbitalState state) =>
        Invoke(typeof(DebrisParticle), particle, "PromoteToPhysicsInternal", state);

    private static void DemoteToRails(DebrisParticle particle, in OrbitalElements elements) =>
        Invoke(typeof(DebrisParticle), particle, "DemoteToRailsInternal", elements);

    private static void Ablate(
        DebrisParticle particle, double newMassKg, double newRadiusMeters) =>
        Invoke(typeof(DebrisParticle), particle, "AblateInternal",
            newMassKg, newRadiusMeters);

    private static double AblatedRadius(
        double radiusMeters, double newMassKg, double massKg)
    {
        MethodInfo method = typeof(DebrisParticle).GetMethod(
            "AblatedRadius", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("AblatedRadius not found.");
        return (double)method.Invoke(null, [radiusMeters, newMassKg, massKg])!;
    }

    private static void MarkConsumed(DebrisParticle particle) =>
        Invoke(typeof(DebrisParticle), particle, "MarkConsumedInternal");

    private static void RemoveConsumed(DebrisField field) =>
        Invoke(typeof(DebrisField), field, "RemoveConsumedInternal");

    private static void Invoke(Type type, object target, string methodName, params object?[] args)
    {
        MethodInfo method = type.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{methodName} not found.");
        method.Invoke(target, args);
    }

    /// <summary>Invokes DebrisParticle's internal constructor by reflection,
    /// unwrapping <see cref="TargetInvocationException"/> so callers can
    /// <c>Assert.Throws&lt;ArgumentException&gt;</c> etc. directly against
    /// the constructor's own validation, the same shape those exceptions
    /// have when the constructor is called normally (from
    /// <c>BodyStateController.SpawnFieldInternal</c>).</summary>
    private static DebrisParticle NewParticleViaCtor(
        int id, CelestialBody? parent, in OrbitalElements orbit,
        double massKg = 1.0, double radiusMeters = 1.0, double dragArea = 1.0)
    {
        // Exact-signature lookup (not .Single()): Save v8 (Task 12) added a
        // SECOND internal constructor — the PHYSICS-mode restore path, which
        // takes no orbit at all — so DebrisParticle now has two internal
        // ctors and .Single() would throw. This test is specifically about
        // the RAILS ctor's own guards (mu-match, null-parent), so it asks
        // for that exact overload by parameter type, the same pattern
        // DebrisCollisionTests/DebrisAblationTests already use.
        ConstructorInfo ctor = typeof(DebrisParticle).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(int), typeof(CelestialBody), typeof(OrbitalElements).MakeByRefType(),
             typeof(double), typeof(double), typeof(double)], null)
            ?? throw new InvalidOperationException("DebrisParticle RAILS ctor not found.");
        object?[] args = [id, parent, orbit, massKg, radiusMeters, dragArea];
        try
        {
            return (DebrisParticle)ctor.Invoke(args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    private static void AssertRefusedAtomically(BodyStateController controller, DebrisFieldSpec spec)
    {
        long generationBefore = controller.Generation;
        int fieldsBefore = controller.DebrisFields.Count;
        TargetInvocationException wrapped = Assert.Throws<TargetInvocationException>(
            () => SpawnField(controller, spec));
        Assert.IsType<ArgumentException>(wrapped.InnerException);
        Assert.Equal(generationBefore, controller.Generation);
        Assert.Equal(fieldsBefore, controller.DebrisFields.Count);
    }

    // ---- spawn: bit-exact vs. the Python reference -------------------------

    // Reference: tools/gen_debris_spawn_reference.py (CPython 3.12), captured
    // 2026-08-03. seed=42, N=8, MinPeriapsis=2.0e6, MaxApoapsis=3.0e6,
    // MaxInclination=0.3. Per particle: (a, e, i, raan, argPe, meanAnomaly).
    private static readonly (double A, double E, double I, double Raan, double ArgPe, double M0)[]
        ReferenceField =
        [
            (2450737.635824372, 0.11866926867086852, 0.0835803390765416,
                2.1626140529289333, 0.23895059620163833, 5.455237893837965),
            (2509518.5352128437, 0.11600366262127203, 0.10197931167510617,
                3.886037432082936, 1.2874361789722493, 3.0975424087836387),
            (2516704.7079626946, 0.0013146523030998088, 0.19954782323991033,
                1.2782204897196825, 0.6507761158223494, 3.113309888610527),
            (2391187.013877291, 0.12452365992123199, 0.28719757129847523,
                0.4590103686649803, 3.7687569878833482, 3.8944378531882413),
            (2175864.0955246314, 0.04674156105164196, 0.2225937917612448,
                4.935438662703401, 5.918303931387301, 4.361646335547657),
            (2815212.374969038, 0.008988347502119546, 0.194128387681388,
                4.914432903866772, 4.005713879305309, 2.387754104268029),
            (2164538.91131037, 0.046898633502281746, 0.22836153604460777,
                0.577845497142852, 3.3316849881031847, 0.9993714736742303),
            (2523923.7771169622, 0.09939259950153423, 0.200488392775679,
                2.019361027022781, 0.5308146618555334, 0.8953658428678418),
        ];

    [Fact]
    public void SpawnFieldInternal_ReferenceField_MatchesGeneratorBitExact()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        var spec = new DebrisFieldSpec(
            parent, Seed: 42UL, ParticleCount: 8, TotalMassKg: 8000.0,
            MinPeriapsis: 2.0e6, MaxApoapsis: 3.0e6, MaxInclination: 0.3,
            MeanParticleRadius: 2.0, DragArea: 5.0);

        DebrisField field = SpawnField(controller, spec);

        Assert.Equal(8, field.Particles.Count);
        for (int i = 0; i < ReferenceField.Length; i++)
        {
            OrbitalElements orbit = field.Particles[i].Orbit;
            (double a, double e, double incl, double raan, double argPe, double m0) = ReferenceField[i];
            Assert.Equal(a, orbit.SemiMajorAxis);
            Assert.Equal(e, orbit.Eccentricity);
            Assert.Equal(incl, orbit.Inclination);
            Assert.Equal(raan, orbit.LongitudeOfAscendingNode);
            Assert.Equal(argPe, orbit.ArgumentOfPeriapsis);
            Assert.Equal(m0, orbit.MeanAnomalyAtEpoch);
            Assert.Equal(0.0, orbit.EpochSeconds);
            // The house invariant: a particle's orbit mu must equal its
            // parent's mu, exactly.
            Assert.Equal(parent.GravitationalParameter, orbit.GravitationalParameter);

            DebrisParticle particle = field.Particles[i];
            Assert.Equal(i, particle.Id);
            Assert.Equal(1000.0, particle.MassKg);          // 8000 / 8
            Assert.Equal(2.0, particle.RadiusMeters);
            Assert.Equal(5.0, particle.DragArea);
            Assert.Equal(DebrisMode.Rails, particle.Mode);
            Assert.Same(parent, particle.Parent);
            Assert.False(particle.Consumed);
        }
    }

    [Fact]
    public void SpawnFieldInternal_FieldMetadata_MatchesSpecAndDrawnPopulation()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        var spec = new DebrisFieldSpec(
            parent, Seed: 42UL, ParticleCount: 8, TotalMassKg: 8000.0,
            MinPeriapsis: 2.0e6, MaxApoapsis: 3.0e6, MaxInclination: 0.3,
            MeanParticleRadius: 2.0, DragArea: 5.0);

        DebrisField field = SpawnField(controller, spec);

        Assert.Equal(0, field.Id);
        Assert.Same(parent, field.Parent);
        Assert.Equal(42UL, field.Seed);

        double expectedMinRadius = field.Particles.Min(p => p.Orbit.PeriapsisRadius);
        double expectedMaxRadius = field.Particles.Max(p => p.Orbit.ApoapsisRadius);
        double expectedMaxIncl = field.Particles.Max(p => p.Orbit.Inclination);
        Assert.Equal(expectedMinRadius, field.MinRadius);
        Assert.Equal(expectedMaxRadius, field.MaxRadius);
        Assert.Equal(expectedMaxIncl, field.MaxInclination);

        Assert.Equal(1, controller.Generation);
        Assert.Same(field, Assert.Single(controller.DebrisFields));
    }

    [Fact]
    public void SpawnFieldInternal_SecondSpawn_GetsAscendingFieldIdAndBumpsGenerationAgain()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];

        DebrisField first = SpawnField(controller, ValidSpec(parent));
        DebrisField second = SpawnField(controller, ValidSpec(parent) with { Seed = 99UL });

        Assert.Equal(0, first.Id);
        Assert.Equal(1, second.Id);
        Assert.Equal(2, controller.Generation);
        Assert.Equal(2, controller.DebrisFields.Count);
    }

    // ---- same-seed determinism across independent controller instances ----

    [Fact]
    public void SpawnFieldInternal_SameSeed_ProducesBitIdenticalPopulations_AcrossTwoControllerInstances()
    {
        (StarSystem systemA, _, _, BodyStateController controllerA) = NewWorld();
        (StarSystem systemB, _, _, BodyStateController controllerB) = NewWorld();

        var specA = new DebrisFieldSpec(
            systemA["P"], Seed: 999UL, ParticleCount: 25, TotalMassKg: 2500.0,
            MinPeriapsis: 1.5e6, MaxApoapsis: 2.5e6, MaxInclination: 0.2,
            MeanParticleRadius: 3.0, DragArea: 4.0);
        var specB = specA with { Parent = systemB["P"] };

        DebrisField fieldA = SpawnField(controllerA, specA);
        DebrisField fieldB = SpawnField(controllerB, specB);

        Assert.Equal(fieldA.Particles.Count, fieldB.Particles.Count);
        for (int i = 0; i < fieldA.Particles.Count; i++)
        {
            OrbitalElements a = fieldA.Particles[i].Orbit;
            OrbitalElements b = fieldB.Particles[i].Orbit;
            Assert.Equal(a.SemiMajorAxis, b.SemiMajorAxis);
            Assert.Equal(a.Eccentricity, b.Eccentricity);
            Assert.Equal(a.Inclination, b.Inclination);
            Assert.Equal(a.LongitudeOfAscendingNode, b.LongitudeOfAscendingNode);
            Assert.Equal(a.ArgumentOfPeriapsis, b.ArgumentOfPeriapsis);
            Assert.Equal(a.MeanAnomalyAtEpoch, b.MeanAnomalyAtEpoch);
        }
        Assert.Equal(fieldA.MinRadius, fieldB.MinRadius);
        Assert.Equal(fieldA.MaxRadius, fieldB.MaxRadius);
        Assert.Equal(fieldA.MaxInclination, fieldB.MaxInclination);
    }

    // ---- caps and deterministic culling (B12) -----------------------------

    [Fact]
    public void SpawnFieldInternal_TwoFieldsTotalling2400_CullsExactly352LowestMassParticles()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];

        // Uniform mass per field (mass = TotalMassKg / ParticleCount), so
        // EVERY particle in `lightSpec` (1 kg) is unambiguously lower-mass
        // than EVERY particle in `heavySpec` (1e6 kg) -- no cross-field tie
        // is possible, exactly as the brief asks ("construct unequal masses
        // ... so the cull set is unambiguous").
        var lightSpec = new DebrisFieldSpec(
            parent, Seed: 1UL, ParticleCount: 1200, TotalMassKg: 1200.0,
            MinPeriapsis: 2.0e6, MaxApoapsis: 3.0e6, MaxInclination: 0.3,
            MeanParticleRadius: 1.0, DragArea: 1.0);
        var heavySpec = new DebrisFieldSpec(
            parent, Seed: 2UL, ParticleCount: 1200, TotalMassKg: 1_200_000_000.0,
            MinPeriapsis: 2.0e6, MaxApoapsis: 3.0e6, MaxInclination: 0.3,
            MeanParticleRadius: 1.0, DragArea: 1.0);

        DebrisField lightField = SpawnField(controller, lightSpec);
        DebrisField heavyField = SpawnField(controller, heavySpec);

        Assert.Equal(2, controller.DebrisFields.Count);
        Assert.Equal(2048, controller.DebrisFields.Sum(f => f.Particles.Count));

        // All 352 culled particles come from the light field; ties within
        // it (every particle shares the same mass) break by ascending id,
        // so the LOWEST-id 352 die and the exact survivor set is [352, 1199].
        Assert.Equal(1200 - 352, lightField.Particles.Count);
        Assert.Equal(1200, heavyField.Particles.Count);

        List<int> lightSurvivorIds = lightField.Particles.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(Enumerable.Range(352, 1200 - 352).ToList(), lightSurvivorIds);

        List<int> heavySurvivorIds = heavyField.Particles.Select(p => p.Id).OrderBy(x => x).ToList();
        Assert.Equal(Enumerable.Range(0, 1200).ToList(), heavySurvivorIds);
    }

    [Fact]
    public void SpawnFieldInternal_CullEmptiesAnExistingField_RemovesItEntirely()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];

        var tinySpec = new DebrisFieldSpec(
            parent, Seed: 3UL, ParticleCount: 5, TotalMassKg: 5.0,           // 1 kg each
            MinPeriapsis: 2.0e6, MaxApoapsis: 3.0e6, MaxInclination: 0.3,
            MeanParticleRadius: 1.0, DragArea: 1.0);
        var bigSpec = new DebrisFieldSpec(
            parent, Seed: 4UL, ParticleCount: 2048, TotalMassKg: 2_048_000_000.0, // 1e6 kg each
            MinPeriapsis: 2.0e6, MaxApoapsis: 3.0e6, MaxInclination: 0.3,
            MeanParticleRadius: 1.0, DragArea: 1.0);

        DebrisField tinyField = SpawnField(controller, tinySpec);
        DebrisField bigField = SpawnField(controller, bigSpec);

        Assert.Empty(tinyField.Particles);
        Assert.Equal(2048, bigField.Particles.Count);
        DebrisField remaining = Assert.Single(controller.DebrisFields);
        Assert.Same(bigField, remaining);
    }

    [Fact]
    public void SpawnFieldInternal_UnderTheCap_CullsNothing()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        DebrisField field = SpawnField(controller, ValidSpec(parent) with { ParticleCount = 100, TotalMassKg = 100.0 });
        Assert.Equal(100, field.Particles.Count);
    }

    // ---- lazy rails evaluation ---------------------------------------------

    [Fact]
    public void Particle_Orbit_EvaluatesLazily_ViaOrbitalMechanicsToStateVectors()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        DebrisField field = SpawnField(controller, ValidSpec(parent) with { ParticleCount = 1, TotalMassKg = 10.0 });
        DebrisParticle particle = field.Particles[0];

        // No stored physics state on a freshly-spawned RAILS particle.
        Assert.Equal(Vec3d.Zero, particle.PhysicsPosition);
        Assert.Equal(Vec3d.Zero, particle.PhysicsVelocity);

        OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, 0.0);
        Assert.True(double.IsFinite(state.Position.X));
        Assert.True(double.IsFinite(state.Position.Y));
        Assert.True(double.IsFinite(state.Position.Z));
        Assert.True(double.IsFinite(state.Velocity.X));

        // Evaluating a position never mutates the particle -- it's a pure
        // function of Orbit, not a cached/stepped value.
        Assert.Equal(Vec3d.Zero, particle.PhysicsPosition);
        Assert.Equal(DebrisMode.Rails, particle.Mode);
    }

    // ---- spec validation: atomic refusal -----------------------------------

    [Fact]
    public void SpawnFieldInternal_NonMemberParent_RefusedAtomically()
    {
        (_, _, _, BodyStateController controllerA) = NewWorld();
        (StarSystem systemB, _, _, _) = NewWorld();
        AssertRefusedAtomically(controllerA, ValidSpec(systemB["P"]));
    }

    [Fact]
    public void SpawnFieldInternal_NullParent_ThrowsArgumentNull()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        DebrisFieldSpec spec = ValidSpec(system["P"]) with { Parent = null! };
        TargetInvocationException wrapped = Assert.Throws<TargetInvocationException>(
            () => SpawnField(controller, spec));
        Assert.IsType<ArgumentNullException>(wrapped.InnerException);
        Assert.Equal(0, controller.Generation);
        Assert.Empty(controller.DebrisFields);
    }

    [Fact]
    public void SpawnFieldInternal_ParticleCountZeroOrNegative_RefusedAtomically()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        AssertRefusedAtomically(controller, ValidSpec(parent) with { ParticleCount = 0 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { ParticleCount = -1 });
    }

    [Fact]
    public void SpawnFieldInternal_NonFiniteOrNonPositiveTotalMass_RefusedAtomically()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        AssertRefusedAtomically(controller, ValidSpec(parent) with { TotalMassKg = 0.0 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { TotalMassKg = -5.0 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { TotalMassKg = double.NaN });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { TotalMassKg = double.PositiveInfinity });
    }

    [Fact]
    public void SpawnFieldInternal_PeriapsisApoapsisOutOfOrderOrNonPositive_RefusedAtomically()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = 0.0 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = -1.0e6 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = 3.0e6, MaxApoapsis = 2.0e6 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = 2.0e6, MaxApoapsis = 2.0e6 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MaxApoapsis = double.NaN });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = double.NaN });
    }

    [Fact]
    public void SpawnFieldInternal_MaxApoapsisAtOrBeyondParentSoi_RefusedAtomically()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        double soi = parent.SoiRadius;
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = soi * 0.5, MaxApoapsis = soi });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MinPeriapsis = soi * 0.5, MaxApoapsis = soi * 2.0 });
    }

    [Fact]
    public void SpawnFieldInternal_MaxInclinationOutOfRange_RefusedAtomically()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MaxInclination = -0.1 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MaxInclination = Math.PI + 0.1 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MaxInclination = double.NaN });
    }

    [Fact]
    public void SpawnFieldInternal_BoundaryMaxInclinationZeroAndPi_AreValid()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];

        DebrisField fieldZero = SpawnField(controller, ValidSpec(parent) with { MaxInclination = 0.0 });
        Assert.All(fieldZero.Particles, p => Assert.Equal(0.0, p.Orbit.Inclination));

        DebrisField fieldPi = SpawnField(
            controller, ValidSpec(parent) with { Seed = 8UL, MaxInclination = Math.PI });
        Assert.All(fieldPi.Particles, p => Assert.True(p.Orbit.Inclination is >= 0.0 and <= Math.PI));
    }

    [Fact]
    public void SpawnFieldInternal_NonFiniteOrNonPositiveMeanParticleRadius_RefusedAtomically()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MeanParticleRadius = 0.0 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MeanParticleRadius = -1.0 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { MeanParticleRadius = double.PositiveInfinity });
    }

    [Fact]
    public void SpawnFieldInternal_NonFiniteOrNegativeDragArea_RefusedAtomically_ZeroIsValid()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        AssertRefusedAtomically(controller, ValidSpec(parent) with { DragArea = -0.1 });
        AssertRefusedAtomically(controller, ValidSpec(parent) with { DragArea = double.NaN });

        DebrisField field = SpawnField(controller, ValidSpec(parent) with { DragArea = 0.0 });
        Assert.All(field.Particles, p => Assert.Equal(0.0, p.DragArea));
    }

    // ---- DebrisParticle internal mutators (B7) -----------------------------

    [Fact]
    public void StepPhysicsInternal_SetsPositionVelocityAndPreviousPosition()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        DebrisParticle particle = SpawnField(
            controller, ValidSpec(system["P"]) with { ParticleCount = 1, TotalMassKg = 1.0 }).Particles[0];

        var pos = new Vec3d(1.0, 2.0, 3.0);
        var vel = new Vec3d(4.0, 5.0, 6.0);
        var prev = new Vec3d(0.5, 0.5, 0.5);
        StepPhysics(particle, pos, vel, prev);

        Assert.Equal(pos, particle.PhysicsPosition);
        Assert.Equal(vel, particle.PhysicsVelocity);
        Assert.Equal(prev, particle.PreviousPhysicsPosition);
    }

    [Fact]
    public void PromoteToPhysicsInternal_EntersPhysicsModeWithGivenState()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        DebrisParticle particle = SpawnField(
            controller, ValidSpec(system["P"]) with { ParticleCount = 1, TotalMassKg = 1.0 }).Particles[0];

        var state = new OrbitalState(new Vec3d(10.0, 20.0, 30.0), new Vec3d(1.0, 2.0, 3.0));
        PromoteToPhysics(particle, state);

        Assert.Equal(DebrisMode.Physics, particle.Mode);
        Assert.Equal(state.Position, particle.PhysicsPosition);
        Assert.Equal(state.Velocity, particle.PhysicsVelocity);
        Assert.Equal(state.Position, particle.PreviousPhysicsPosition);
    }

    [Fact]
    public void DemoteToRailsInternal_ReturnsToRailsWithGivenElements()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        CelestialBody parent = system["P"];
        DebrisParticle particle = SpawnField(
            controller, ValidSpec(parent) with { ParticleCount = 1, TotalMassKg = 1.0 }).Particles[0];

        // Non-radial state (position and velocity must not be parallel, or
        // FromStateVectors below refuses -- h = cross(r, v) = 0).
        var state = new OrbitalState(new Vec3d(2.5e6, 0.0, 0.0), new Vec3d(0.0, 1500.0, 0.0));
        PromoteToPhysics(particle, state);
        Assert.Equal(DebrisMode.Physics, particle.Mode);

        OrbitalElements newElements = OrbitalMechanics.FromStateVectors(
            state.Position, state.Velocity, parent.GravitationalParameter, 0.0);
        DemoteToRails(particle, newElements);

        Assert.Equal(DebrisMode.Rails, particle.Mode);
        Assert.Equal(newElements, particle.Orbit);
    }

    /// <summary>
    /// Task 11 RESOLVED the radius policy this test used to park (design
    /// record §9.6, addendum B19): ablation is CONSTANT DENSITY, so the
    /// radius follows the cube root of the mass, and
    /// <c>AblateInternal</c> commits both halves of that pair together. The
    /// formula itself lives in exactly one place — <c>AblatedRadius</c> —
    /// which is what the stepping loop calls per substep and what this
    /// asserts against, so the two can never disagree.
    /// </summary>
    [Fact]
    public void AblateInternal_CommitsMassAndTheConstantDensityRadiusTogether()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        DebrisParticle particle = SpawnField(
            controller, ValidSpec(system["P"]) with { ParticleCount = 1, TotalMassKg = 100.0, MeanParticleRadius = 3.0 })
            .Particles[0];

        Assert.Equal(100.0, particle.MassKg);
        Assert.Equal(3.0, particle.RadiusMeters);

        double shrunk = AblatedRadius(3.0, 42.0, 100.0);
        Ablate(particle, 42.0, shrunk);

        Assert.Equal(42.0, particle.MassKg);
        Assert.Equal(shrunk, particle.RadiusMeters);
        // Constant density: (R'/R)^3 == m'/m, to FP64 round-tripping.
        double ratio = shrunk / 3.0;
        Assert.Equal(0.42, ratio * ratio * ratio, 12);
        // A particle ablated to nothing has no radius left either — the
        // clamp that keeps the formula a total function.
        Assert.Equal(0.0, AblatedRadius(3.0, 0.0, 100.0));
    }

    [Fact]
    public void MarkConsumedInternal_SetsFlag_DoesNotRemoveFromField()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        DebrisField field = SpawnField(controller, ValidSpec(system["P"]) with { ParticleCount = 3, TotalMassKg = 3.0 });
        DebrisParticle particle = field.Particles[1];

        MarkConsumed(particle);

        Assert.True(particle.Consumed);
        Assert.Equal(3, field.Particles.Count);   // still present until RemoveConsumedInternal runs
    }

    [Fact]
    public void RemoveConsumedInternal_CompactsConsumedParticles_PreservesOrderOfSurvivors()
    {
        (StarSystem system, _, _, BodyStateController controller) = NewWorld();
        DebrisField field = SpawnField(controller, ValidSpec(system["P"]) with { ParticleCount = 5, TotalMassKg = 5.0 });

        MarkConsumed(field.Particles[1]);
        MarkConsumed(field.Particles[3]);

        RemoveConsumed(field);

        Assert.Equal([0, 2, 4], field.Particles.Select(p => p.Id));
        Assert.All(field.Particles, p => Assert.False(p.Consumed));
    }

    // ---- DebrisParticle constructor guard (task review fix round 1,
    // finding 1b): mirrors Vessel.cs's own ctor guard -- the house
    // invariant (a particle's orbit mu equals its parent's) is enforced at
    // construction, not just relied upon by SpawnFieldInternal's own
    // internal consistency. SpawnFieldInternal itself can never trip this
    // (it always builds elements from spec.Parent.GravitationalParameter),
    // so these tests reach the constructor directly by reflection --
    // exactly the defense-in-depth the guard exists to provide.

    [Fact]
    public void Ctor_ThrowsArgumentException_WhenOrbitMuDoesNotMatchParentMu()
    {
        (StarSystem system, _, _, _) = NewWorld();
        CelestialBody parent = system["P"];
        var mismatchedOrbit = new OrbitalElements(
            2.5e6, 0.1, 0.1, 0.0, 0.0, 0.0, 0.0, parent.GravitationalParameter * 2.0);

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => NewParticleViaCtor(0, parent, mismatchedOrbit));
        Assert.Contains("mu", ex.Message);
    }

    [Fact]
    public void Ctor_ThrowsArgumentNull_WhenParentIsNull()
    {
        var orbit = new OrbitalElements(2.5e6, 0.1, 0.1, 0.0, 0.0, 0.0, 0.0, 1.0e12);
        Assert.Throws<ArgumentNullException>(() => NewParticleViaCtor(0, null, orbit));
    }

    [Fact]
    public void Ctor_Accepts_WhenOrbitMuMatchesParentMuExactly()
    {
        (StarSystem system, _, _, _) = NewWorld();
        CelestialBody parent = system["P"];
        var matchedOrbit = new OrbitalElements(
            2.5e6, 0.1, 0.1, 0.0, 0.0, 0.0, 0.0, parent.GravitationalParameter);

        DebrisParticle particle = NewParticleViaCtor(3, parent, matchedOrbit);

        Assert.Equal(3, particle.Id);
        Assert.Same(parent, particle.Parent);
        Assert.Equal(matchedOrbit, particle.Orbit);
    }

    // ---- visibility pins ----------------------------------------------------

    [Fact]
    public void DebrisParticle_AllPropertiesHavePrivateSetters()
    {
        string[] propertyNames =
        [
            "Id", "Parent", "Mode", "Orbit", "PhysicsPosition", "PhysicsVelocity",
            "PreviousPhysicsPosition", "MassKg", "RadiusMeters", "DragArea", "Consumed",
        ];
        foreach (string name in propertyNames)
        {
            PropertyInfo property = typeof(DebrisParticle).GetProperty(name)
                ?? throw new InvalidOperationException($"{name} not found.");
            Assert.Null(property.GetSetMethod(nonPublic: false));
            MethodInfo? setter = property.GetSetMethod(nonPublic: true);
            Assert.True(setter is not null, $"{name} has no setter at all.");
            Assert.True(setter!.IsPrivate, $"{name}'s setter must be private, was {setter.Attributes}.");
        }
    }

    [Fact]
    public void DebrisParticle_Mutators_AreInternal_NotPublic()
    {
        string[] mutatorNames =
        [
            "StepPhysicsInternal", "PromoteToPhysicsInternal", "DemoteToRailsInternal",
            "AblateInternal", "MarkConsumedInternal",
        ];
        foreach (string name in mutatorNames)
        {
            MethodInfo? method = typeof(DebrisParticle).GetMethod(
                name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.True(method is not null, $"{name} not found (internal, non-public instance).");
            Assert.True(method!.IsAssembly, $"{name} must be internal (IsAssembly), was {method.Attributes}.");
        }
    }

    [Fact]
    public void DebrisField_IdentityProperties_HaveNoSetterAtAll()
    {
        // Id, Parent and Seed are the field's identity: fixed at construction
        // and never rewritten by anything, so they keep the strictest shape.
        string[] propertyNames = ["Id", "Parent", "Seed"];
        foreach (string name in propertyNames)
        {
            PropertyInfo property = typeof(DebrisField).GetProperty(name)
                ?? throw new InvalidOperationException($"{name} not found.");
            Assert.Null(property.GetSetMethod(nonPublic: false));
            Assert.Null(property.GetSetMethod(nonPublic: true));
        }
    }

    [Fact]
    public void DebrisField_BandProperties_HaveAPrivateSetter_NeverAPublicOrInternalOne()
    {
        // Shape change ruled in Task 9 (design record §9.4): the band must be
        // WIDENED whenever a live particle's orbit is rewritten, or it stops
        // being a superset of the population's radial intervals and the
        // broadphase silently drops candidates. Task 4 pinned "no setter at
        // all" because nothing mutated an orbit yet; the encapsulation
        // property that actually matters — no caller outside DebrisField may
        // move the band — is what this pins now, exactly as
        // DebrisParticle_Properties_ArePrivateSet does for the particle.
        string[] propertyNames = ["MinRadius", "MaxRadius", "MaxInclination"];
        foreach (string name in propertyNames)
        {
            PropertyInfo property = typeof(DebrisField).GetProperty(name)
                ?? throw new InvalidOperationException($"{name} not found.");
            Assert.Null(property.GetSetMethod(nonPublic: false));
            MethodInfo? setter = property.GetSetMethod(nonPublic: true);
            Assert.True(setter is not null, $"{name} has no setter at all.");
            Assert.True(setter!.IsPrivate,
                $"{name}'s setter must be private, was {setter.Attributes}.");
        }
    }

    [Fact]
    public void DebrisField_Mutators_AreInternal_NotPublic()
    {
        string[] mutatorNames =
        [
            "RemoveParticleByIdInternal", "RemoveConsumedInternal",
            "PromoteParticleInternal", "DemoteParticleInternal",
            "RewriteRailsOrbitInternal", "CollectRadialCandidatesInternal",
        ];
        foreach (string name in mutatorNames)
        {
            MethodInfo? method = typeof(DebrisField).GetMethod(
                name, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.True(method is not null, $"{name} not found (internal, non-public instance).");
            Assert.True(method!.IsAssembly, $"{name} must be internal (IsAssembly), was {method.Attributes}.");
        }
    }

    [Fact]
    public void BodyStateController_SpawnFieldInternal_IsInternal_NotPublic()
    {
        MethodInfo? method = typeof(BodyStateController).GetMethod(
            "SpawnFieldInternal", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.True(method is not null, "SpawnFieldInternal not found (internal, non-public instance).");
        Assert.True(method!.IsAssembly, $"SpawnFieldInternal must be internal, was {method.Attributes}.");
    }

    [Fact]
    public void BodyStateController_DebrisFields_StartsEmpty()
    {
        (_, _, _, BodyStateController controller) = NewWorld();
        Assert.Empty(controller.DebrisFields);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void MaxDebrisParticles_IsExactly2048()
    {
        Assert.Equal(2048, BodyStateController.MaxDebrisParticles);
    }
}
