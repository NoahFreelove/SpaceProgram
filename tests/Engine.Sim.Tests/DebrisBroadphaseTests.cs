using System;
using System.Collections.Generic;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 9 (design record §9.4, addendum §4/B7 and §5.5/B17): the
/// debris broadphase — band test, per-particle radial-interval range scan
/// over a sorted-by-periapsis index, bubble promotion, hysteresis demotion,
/// and per-substep integration of PHYSICS-mode particles through
/// <see cref="SimulationModeController"/>'s internal mutators.
/// </summary>
/// <remarks>
/// Every internal member is reached by reflection (house pattern, shared with
/// <see cref="DebrisSpawnTests"/> and <see cref="DebrisWarpRuleTests"/>) — no
/// <c>InternalsVisibleTo</c>. Fields are CONSTRUCTED directly rather than
/// spawned, because these tests need particles with exact, hand-chosen
/// [periapsis, apoapsis] intervals; <c>SpawnFieldInternal</c>'s draws are
/// deterministic but not choosable, and rewriting orbits after a spawn would
/// widen the very band several of these tests measure.
/// </remarks>
public class DebrisBroadphaseTests
{
    // Root + one child "P". P's SOI is 1e11 * (1e14/1e20)^0.4 ~= 3.98e8 m, so
    // every orbit used below (1e6 .. 1.1e7) sits comfortably inside it, and
    // P's default PhysicsAltitude (0.02 * 5e5 = 1e4 m) puts PhysicsEntryRadius
    // at 5.1e5 m — below every orbit here, so nothing is ever force-switched.
    private const string SystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e14, "radius": 5.0e5,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    // Test 6's world: P carries the PRE-cascade mu. SetMass(P, 1.0e14) then
    // multiplies every debris orbit's energy by exactly the ratio worked out
    // in that test's own comment.
    private const string PreCascadeSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.3888888888888889e14, "radius": 5.0e5,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private const double BubbleRadius = SimulationModeController.BubbleRadius;

    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Controller) NewWorld(string json = SystemJson)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        // BodyStateController's constructor is what calls AttachDebrisSource.
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        return (system, clock, vessels, controller);
    }

    // ---- orbit helpers ----------------------------------------------------

    private static OrbitalElements Elliptic(
        CelestialBody parent, double periapsis, double apoapsis,
        double meanAnomalyAtEpoch = 0.0, double argumentOfPeriapsis = 0.0)
    {
        double a = (periapsis + apoapsis) / 2.0;
        double e = (apoapsis - periapsis) / (apoapsis + periapsis);
        return new OrbitalElements(
            a, e, 0.0, 0.0, argumentOfPeriapsis, meanAnomalyAtEpoch, 0.0,
            parent.GravitationalParameter);
    }

    private static OrbitalElements Circular(
        CelestialBody parent, double radius, double meanAnomalyAtEpoch = 0.0) =>
        new(radius, 0.0, 0.0, 0.0, 0.0, meanAnomalyAtEpoch, 0.0,
            parent.GravitationalParameter);

    /// <summary>A seat a tenth of the way out to the promotion radius,
    /// perpendicular to the vessel's track: deep inside the bubble (so
    /// promotion and the hysteresis keep-alive both hold) and thousands of
    /// times outside any contact radius (so Task 10's swept narrowphase does
    /// not consume the particle these tests need alive).</summary>
    private static Vec3d BubbleOffset(DebrisParticle particle) =>
        new Vec3d(0.0, 0.0, 1.0) * (0.1 * (BubbleRadius + particle.RadiusMeters));

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static DebrisParticle NewParticle(
        int id, CelestialBody parent, in OrbitalElements orbit,
        double massKg = 100.0, double radiusMeters = 1.0, double dragArea = 0.0)
    {
        ConstructorInfo ctor = typeof(DebrisParticle).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(int), typeof(CelestialBody), typeof(OrbitalElements).MakeByRefType(),
             typeof(double), typeof(double), typeof(double)], null)
            ?? throw new InvalidOperationException("DebrisParticle ctor not found.");
        return (DebrisParticle)ctor.Invoke([id, parent, orbit, massKg, radiusMeters, dragArea]);
    }

    /// <summary>Builds a field over exactly <paramref name="particles"/> and
    /// appends it to <paramref name="controller"/>'s own registry, so the
    /// closure <c>AttachDebrisSource</c> installed sees it.</summary>
    private static DebrisField InjectField(
        BodyStateController controller, int id, CelestialBody parent,
        IReadOnlyList<DebrisParticle> particles)
    {
        ConstructorInfo ctor = typeof(DebrisField).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(int), typeof(CelestialBody), typeof(ulong),
             typeof(IReadOnlyList<DebrisParticle>)], null)
            ?? throw new InvalidOperationException("DebrisField ctor not found.");
        var field = (DebrisField)ctor.Invoke([id, parent, 0UL, particles]);
        FieldInfo registry = typeof(BodyStateController).GetField(
            "_debrisFields", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("_debrisFields not found.");
        ((List<DebrisField>)registry.GetValue(controller)!).Add(field);
        return field;
    }

    private static List<int> CollectCandidates(DebrisField field, double low, double high)
    {
        MethodInfo method = typeof(DebrisField).GetMethod(
            "CollectRadialCandidatesInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("CollectRadialCandidatesInternal not found.");
        var destination = new List<int>();
        method.Invoke(field, [low, high, destination]);
        return destination;
    }

    private static void PromoteParticle(
        DebrisField field, DebrisParticle particle, in OrbitalState state)
    {
        MethodInfo method = typeof(DebrisField).GetMethod(
            "PromoteParticleInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("PromoteParticleInternal not found.");
        method.Invoke(field, [particle, state]);
    }

    private static void RewriteRailsOrbit(
        DebrisField field, DebrisParticle particle, in OrbitalElements elements)
    {
        MethodInfo method = typeof(DebrisField).GetMethod(
            "RewriteRailsOrbitInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RewriteRailsOrbitInternal not found.");
        method.Invoke(field, [particle, elements]);
    }

    private static void RemoveParticleById(DebrisField field, int id) =>
        Invoke(typeof(DebrisField), field, "RemoveParticleByIdInternal", id);

    private static void MarkConsumed(DebrisParticle particle) =>
        Invoke(typeof(DebrisParticle), particle, "MarkConsumedInternal");

    private static void RemoveConsumed(DebrisField field) =>
        Invoke(typeof(DebrisField), field, "RemoveConsumedInternal");

    private static void Invoke(Type type, object target, string methodName, params object?[] args)
    {
        MethodInfo method = type.GetMethod(
            methodName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{methodName} not found.");
        method.Invoke(target, args);
    }

    private static void StepPhysics(
        DebrisParticle particle, in Vec3d position, in Vec3d velocity, in Vec3d previous)
    {
        MethodInfo method = typeof(DebrisParticle).GetMethod(
            "StepPhysicsInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("StepPhysicsInternal not found.");
        method.Invoke(particle, [position, velocity, previous]);
    }

    /// <summary>
    /// Whether the field has built its periapsis-sorted broadphase index yet.
    /// </summary>
    /// <remarks>
    /// The index is built lazily by <c>CollectRadialCandidatesInternal</c> and
    /// by nothing else, so this is a direct, honest witness of the question
    /// "did the broadphase ever look at this field's PARTICLES?" — the band
    /// test rejecting a field means the scan is never reached and the index
    /// stays null. Observing an existing implementation detail, not a
    /// counting hook bolted onto production code for the test's benefit.
    /// </remarks>
    private static bool RadialIndexBuilt(DebrisField field)
    {
        FieldInfo index = typeof(DebrisField).GetField(
            "_periapsisOrder", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("_periapsisOrder not found.");
        return index.GetValue(field) is not null;
    }

    /// <summary>The field's own count of PHYSICS-mode particles — the integer
    /// the broadphase skips whole fields on, so it drifting away from the
    /// truth is a silent, permanent cost leak (and a permanently capped chunk
    /// length) rather than a visible failure. Every test that promotes or
    /// demotes cross-checks it against a recount.</summary>
    private static int PhysicsCount(DebrisField field)
    {
        PropertyInfo property = typeof(DebrisField).GetProperty(
            "PhysicsParticleCountInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("PhysicsParticleCountInternal not found.");
        return (int)property.GetValue(field)!;
    }

    private static int RecountPhysics(DebrisField field)
    {
        int count = 0;
        foreach (DebrisParticle particle in field.Particles)
            if (particle.Mode == DebrisMode.Physics)
                count++;
        return count;
    }

    /// <summary>Ids of the particles at <paramref name="indices"/>, sorted —
    /// the scan returns list INDICES, which are what the controller sorts and
    /// dedupes; ids make the expectations readable.</summary>
    private static int[] Ids(DebrisField field, List<int> indices)
    {
        var ids = new int[indices.Count];
        for (int i = 0; i < indices.Count; i++)
            ids[i] = field.Particles[indices[i]].Id;
        Array.Sort(ids);
        return ids;
    }

    // ======================================================================
    // (1) A distant field costs nothing: no particle is touched, ever.
    // ======================================================================

    [Fact]
    public void DistantField_PhysicsVesselElsewhere_EveryParticleStaysOnRailsBitIdentical()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        // Vessel low (r = 1.2e6, |v| ~ 9128 m/s), field high (4.0e7 .. 5.0e7).
        // Chunk travel bound at 4 ticks: 9128 * 0.08 * 2 + 5e4 ~= 5.15e4 m, so
        // the vessel's reach is [1.15e6, 1.25e6] — nowhere near the band.
        var vessel = new Vessel("V", p, Circular(p, 1.2e6));
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);

        var particles = new List<DebrisParticle>();
        for (int i = 0; i < 8; i++)
            particles.Add(NewParticle(i, p, Elliptic(p, 4.0e7 + i * 1.0e5, 5.0e7 - i * 1.0e5)));
        DebrisField field = InjectField(bsc, 0, p, particles);

        var before = new OrbitalElements[field.Particles.Count];
        for (int i = 0; i < field.Particles.Count; i++)
            before[i] = field.Particles[i].Orbit;

        for (int i = 0; i < 100; i++)
            vessels.Advance(100);

        Assert.Equal(10_000, clock.TickCount);
        for (int i = 0; i < field.Particles.Count; i++)
        {
            DebrisParticle particle = field.Particles[i];
            Assert.Equal(DebrisMode.Rails, particle.Mode);
            Assert.Equal(before[i], particle.Orbit);
            Assert.Equal(Vec3d.Zero, particle.PhysicsPosition);
            Assert.Equal(Vec3d.Zero, particle.PhysicsVelocity);
        }

        // ...and it cost nothing to establish that, across 2500 chunks: the
        // band test rejected the field every time, so the per-particle scan
        // was never reached and its index was never built. This is the half of
        // the zero-cost claim that "no particle changed" cannot show — a
        // broadphase that scanned all eight particles every chunk and rejected
        // them one at a time would satisfy every assertion above.
        Assert.False(RadialIndexBuilt(field),
            "a field the vessel is nowhere near must be rejected by the band test alone");
    }

    // ======================================================================
    // (2) Promotion -> per-substep integration -> demotion with exit elements.
    // ======================================================================

    [Fact]
    public void ParticleInsideTheBubble_PromotesIntegratesThenDemotesWithExitStateElements()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        var vessel = new Vessel("V", p, Circular(p, 2.0e6));
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);

        // 1e4 m off the vessel's track (well inside the 5e4 m bubble), moving
        // RETROGRADE: same energy (so the field band still brackets the
        // vessel's radius) but ~14 km/s of relative speed, so the pair
        // separates past the 2x hysteresis radius within a few seconds.
        Vec3d vesselPosition = vessel.PhysicsPosition;
        Vec3d vesselVelocity = vessel.PhysicsVelocity;
        OrbitalElements particleOrbit = OrbitalMechanics.FromStateVectors(
            vesselPosition + new Vec3d(0.0, 0.0, 1.0e4), -vesselVelocity,
            p.GravitationalParameter, 0.0);
        DebrisParticle particle = NewParticle(0, p, particleOrbit);
        DebrisField field = InjectField(bsc, 0, p, [particle]);

        var physicsPositions = new List<Vec3d>();
        Vec3d exitPosition = default;
        Vec3d exitVelocity = default;
        double exitSeconds = double.NaN;
        bool everPromoted = false;
        bool everScanned = false;
        bool demoted = false;

        for (int i = 0; i < 20_000 && !demoted; i++)
        {
            bool wasPhysics = particle.Mode == DebrisMode.Physics;
            if (wasPhysics)
            {
                exitPosition = particle.PhysicsPosition;
                exitVelocity = particle.PhysicsVelocity;
                exitSeconds = clock.CurrentSeconds;
            }
            vessels.Advance(1);   // exactly one chunk per call
            everScanned |= RadialIndexBuilt(field);
            if (particle.Mode == DebrisMode.Physics)
            {
                everPromoted = true;
                physicsPositions.Add(particle.PhysicsPosition);
            }
            else if (wasPhysics)
            {
                demoted = true;
            }
        }

        Assert.True(everPromoted, "the particle never promoted");
        Assert.True(demoted, "the particle never demoted");
        Assert.Equal(DebrisMode.Rails, particle.Mode);

        // The converse of test (1)'s zero-cost assertion, so that one cannot
        // pass vacuously: a field the vessel IS inside does get scanned. Only
        // ever true DURING the encounter — the demotion at the end rewrites
        // the particle's orbit, which drops the index again.
        Assert.True(everScanned, "the field the vessel flew through was never scanned");

        // A full promote-then-demote round trip leaves the field's PHYSICS
        // count exactly where it started.
        Assert.Equal(0, PhysicsCount(field));

        // It really integrated: consecutive substeps moved it, and the
        // per-substep previous position is a genuinely earlier point.
        Assert.True(physicsPositions.Count > 3);
        for (int i = 1; i < physicsPositions.Count; i++)
            Assert.NotEqual(physicsPositions[i - 1], physicsPositions[i]);

        // ...and it came home through FromStateVectors of its EXIT state, at
        // the chunk-start tick the demotion decision was made on, bit-exactly.
        OrbitalElements expected = OrbitalMechanics.FromStateVectors(
            exitPosition, exitVelocity, p.GravitationalParameter, exitSeconds);
        Assert.Equal(expected, particle.Orbit);
    }

    // ======================================================================
    // (3) The sorted-by-periapsis index returns exactly the candidate set.
    // ======================================================================

    [Fact]
    public void RadialCandidateScan_ReturnsExactlyTheOverlappingParticles()
    {
        (StarSystem system, _, _, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        // Deliberately NOT in periapsis order, so the index has real work to
        // do: periapsis order is 5, 0, 1, 2, 3, 4.
        DebrisField field = InjectField(bsc, 0, p, [
            NewParticle(0, p, Elliptic(p, 1.0e6, 1.2e6)),
            NewParticle(1, p, Elliptic(p, 1.5e6, 4.0e6)),
            NewParticle(2, p, Elliptic(p, 2.0e6, 2.1e6)),
            NewParticle(3, p, Elliptic(p, 2.5e6, 2.6e6)),
            NewParticle(4, p, Elliptic(p, 3.0e6, 3.1e6)),
            NewParticle(5, p, Elliptic(p, 0.9e6, 0.95e6)),
        ]);

        // 1 (periapsis below the window, apoapsis above it), 2 (apoapsis just
        // inside), 3 (periapsis inside). 4's periapsis is past the top, 0/5
        // never reach the bottom.
        Assert.Equal([1, 2, 3], Ids(field, CollectCandidates(field, 2.05e6, 2.55e6)));
        // Only the innermost particle; 0's periapsis (1.0e6) is past the top.
        Assert.Equal([5], Ids(field, CollectCandidates(field, 0.0, 0.95e6)));
        // Both "periapsis below, apoapsis reaches up" cases, no periapsis-inside.
        Assert.Equal([1, 4], Ids(field, CollectCandidates(field, 3.05e6, 3.5e6)));
        // Above everything.
        Assert.Empty(CollectCandidates(field, 5.0e6, 6.0e6));
        // Below everything.
        Assert.Empty(CollectCandidates(field, 1.0e5, 8.0e5));
        // The whole population.
        Assert.Equal([0, 1, 2, 3, 4, 5], Ids(field, CollectCandidates(field, 0.0, 1.0e7)));

        // The index is invalidated when an orbit is rewritten in place.
        RewriteRailsOrbit(field, field.Particles[5], Elliptic(p, 6.0e6, 6.5e6));
        Assert.Equal([5], Ids(field, CollectCandidates(field, 6.1e6, 6.2e6)));
        Assert.Empty(CollectCandidates(field, 0.0, 0.95e6));
    }

    // ======================================================================
    // (4) Hysteresis: 1.5x keeps PHYSICS, 2.5x demotes.
    // ======================================================================

    [Theory]
    [InlineData(1.5, DebrisMode.Physics)]
    [InlineData(2.5, DebrisMode.Rails)]
    public void PhysicsParticle_DemotesOnlyBeyondTwiceTheBubbleRadius(
        double multiple, DebrisMode expected)
    {
        (StarSystem system, _, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        var vessel = new Vessel("V", p, Circular(p, 2.0e6));
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);

        DebrisParticle particle = NewParticle(0, p, Circular(p, 2.0e6));
        DebrisField field = InjectField(bsc, 0, p, [particle]);

        // Placed by hand at an exact multiple of the promotion radius
        // (BubbleRadius + the particle's own radius), offset perpendicular to
        // the vessel's track so the radial reach test is not what decides it.
        double promotionRadius = BubbleRadius + particle.RadiusMeters;
        Vec3d offset = new Vec3d(0.0, 0.0, 1.0) * (multiple * promotionRadius);
        PromoteParticle(field, particle,
            new OrbitalState(vessel.PhysicsPosition + offset, vessel.PhysicsVelocity));

        vessels.Advance(1);

        Assert.Equal(expected, particle.Mode);
    }

    // ======================================================================
    // (5) Determinism: the same scenario twice is bit-identical.
    // ======================================================================

    [Fact]
    public void SameScenarioTwice_ProducesBitIdenticalParticleState()
    {
        static (DebrisMode Mode, Vec3d Position, Vec3d Velocity, Vec3d Previous,
                OrbitalElements Orbit) Run()
        {
            (StarSystem system, _, SimulationModeController vessels,
                BodyStateController bsc) = NewWorld();
            CelestialBody p = system["P"];

            var vessel = new Vessel("V", p, Circular(p, 2.0e6));
            vessels.Register(vessel);
            vessels.SwitchToPhysics(vessel);

            OrbitalElements orbit = OrbitalMechanics.FromStateVectors(
                vessel.PhysicsPosition + new Vec3d(0.0, 0.0, 2.0e4),
                vessel.PhysicsVelocity * 1.01,
                p.GravitationalParameter, 0.0);
            DebrisParticle particle = NewParticle(0, p, orbit);
            InjectField(bsc, 0, p, [particle]);

            for (int i = 0; i < 40; i++)
                vessels.Advance(100);

            return (particle.Mode, particle.PhysicsPosition, particle.PhysicsVelocity,
                    particle.PreviousPhysicsPosition, particle.Orbit);
        }

        var first = Run();
        var second = Run();
        Assert.Equal(DebrisMode.Physics, first.Mode);
        Assert.Equal(first, second);
    }

    // ======================================================================
    // (5b) Determinism under MULTIPLE physics vessels: promotion order and
    //      outcome cannot depend on registration order.
    // ======================================================================

    [Fact]
    public void TwoPhysicsVesselsOverOneField_PromoteIdenticallyInEitherRegistrationOrder()
    {
        // Two vessels 180 degrees apart around the same parent, each sitting on
        // top of one of four particles. Whichever vessel is registered first,
        // the same two particles must promote, in ascending id order — the
        // merged candidate scan is a union that is sorted before use, so no
        // vessel's scan can win a race with another's.
        static (DebrisMode[] Modes, Vec3d[] Positions) Run(bool reversed)
        {
            (StarSystem system, _, SimulationModeController vessels,
                BodyStateController bsc) = NewWorld();
            CelestialBody p = system["P"];

            var near = new Vessel("Near", p, Circular(p, 2.0e6));
            var far = new Vessel("Far", p, Circular(p, 2.0e6, Math.PI));
            foreach (Vessel vessel in reversed ? [far, near] : new[] { near, far })
            {
                vessels.Register(vessel);
                vessels.SwitchToPhysics(vessel);
            }

            // ids 0 and 2 land inside a bubble; 1 and 3 are a quarter-turn away
            // from both vessels and must stay on rails.
            var particles = new List<DebrisParticle>();
            double[] phases = [0.0, Math.PI / 2.0, Math.PI, 3.0 * Math.PI / 2.0];
            for (int i = 0; i < phases.Length; i++)
            {
                OrbitalState seat = OrbitalMechanics.ToStateVectors(
                    Circular(p, 2.0e6, phases[i]), 0.0);
                particles.Add(NewParticle(i, p, OrbitalMechanics.FromStateVectors(
                    seat.Position + new Vec3d(0.0, 0.0, 1.0e4), seat.Velocity,
                    p.GravitationalParameter, 0.0)));
            }
            DebrisField field = InjectField(bsc, 0, p, particles);

            vessels.Advance(1);

            // Both vessels share a radius, so BOTH radial scans admit all four
            // particles and every candidate is offered twice. If the merge
            // failed to dedupe, the two inside a bubble would each be promoted
            // twice and this count would read 4 for 2 physics particles —
            // invisible in Mode alone, but it would strand the field in the
            // "has physics particles" branch (and the chunk cap) forever.
            Assert.Equal(RecountPhysics(field), PhysicsCount(field));

            var modes = new DebrisMode[field.Particles.Count];
            var positions = new Vec3d[field.Particles.Count];
            for (int i = 0; i < field.Particles.Count; i++)
            {
                modes[i] = field.Particles[i].Mode;
                positions[i] = field.Particles[i].PhysicsPosition;
            }
            return (modes, positions);
        }

        (DebrisMode[] modes, Vec3d[] positions) = Run(reversed: false);
        (DebrisMode[] reversedModes, Vec3d[] reversedPositions) = Run(reversed: true);

        Assert.Equal(
            [DebrisMode.Physics, DebrisMode.Rails, DebrisMode.Physics, DebrisMode.Rails],
            modes);
        Assert.Equal(modes, reversedModes);
        Assert.Equal(positions, reversedPositions);
    }

    // ======================================================================
    // (8) A particle far larger than the travel slack is still found: the
    //     radial window must carry the field's largest particle radius, or
    //     filters 1-2 stop being a superset of filter 3 (review finding 1).
    // ======================================================================

    [Fact]
    public void HugeParticleOutsideTheTravelSlack_IsStillPromoted()
    {
        // The reviewer's concrete case, and the first test here with a
        // non-unit RadiusMeters. Particle interval [2.2e6, 2.3e6]; vessel at
        // r = 2.0e6 doing ~7 km/s. Without the particle-radius term the window
        // is [1.94888e6, 2.05112e6] and the particle's periapsis (2.2e6) sits
        // outside it, so it is never even a candidate — yet at a centre
        // distance of 3.0e5 m the bubble test would promote it, because
        // 3.0e5 < 5.0e4 + 3.9e5. The most massive object in the field passes
        // straight through the vessel with no promotion.
        //
        // 3.9e5 m is what the shipped disruption planner emits for a
        // lunar-mass body split 100 ways, so this is reachable, not contrived.
        const double ParticleRadius = 3.9e5;
        (StarSystem system, _, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        var vessel = new Vessel("V", p, Circular(p, 2.0e6));
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);
        // ~7.07 km/s at this radius, so the travel term is ~1.1 km against the
        // 390 km the particle radius contributes: the slack cannot cover it.
        Assert.InRange(vessel.PhysicsVelocity.Length, 6.9e3, 7.2e3);

        // Seat the particle 3.0e5 m RADIALLY outward of the vessel: inside the
        // bubble (5.0e4 + 3.9e5 = 4.4e5) but 3.0e5 m further out in radius,
        // which is what puts it past the travel-only window. The offset has to
        // be radial — a perpendicular one of the same size moves the radius by
        // only ~22 km and the travel slack would cover it.
        Vec3d outward = vessel.PhysicsPosition.Normalized();
        Vec3d seat = vessel.PhysicsPosition + outward * 3.0e5;
        Assert.InRange((seat - vessel.PhysicsPosition).Length, 2.99e5, 3.01e5);

        // An orbit through that seat with interval [2.2e6, 2.3e6] — the seat is
        // its APOAPSIS, so the whole interval sits above the un-widened window.
        double apoapsis = seat.Length;               // 2.3e6
        double semiMajorAxis = (2.2e6 + apoapsis) / 2.0;
        double speed = Math.Sqrt(p.GravitationalParameter
            * (2.0 / apoapsis - 1.0 / semiMajorAxis));
        Vec3d tangential = Vec3d.Cross(seat, new Vec3d(0.0, 0.0, 1.0)).Normalized();
        OrbitalElements orbit = OrbitalMechanics.FromStateVectors(
            seat, tangential * speed, p.GravitationalParameter, 0.0);
        DebrisParticle particle = NewParticle(
            0, p, orbit, radiusMeters: ParticleRadius);
        DebrisField field = InjectField(bsc, 0, p, [particle]);

        double travelOnlyHalfWidth =
            vessel.PhysicsVelocity.Length * (4 * 0.02) * 2.0 + BubbleRadius;
        double vesselRadius = vessel.PhysicsPosition.Length;
        Assert.True(
            field.MinRadius > vesselRadius + travelOnlyHalfWidth,
            $"fixture is not exercising the bug: the particle's periapsis " +
            $"({field.MinRadius:R}) must sit outside the travel-only window top " +
            $"({vesselRadius + travelOnlyHalfWidth:R})");

        vessels.Advance(1);

        Assert.Equal(DebrisMode.Physics, particle.Mode);
    }

    // ======================================================================
    // (9) The band never narrows when particles are removed.
    // ======================================================================

    [Fact]
    public void RemovingTheBandEdgeParticle_LeavesTheBandUnchanged()
    {
        (StarSystem system, _, _, BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        DebrisField field = InjectField(bsc, 0, p, [
            NewParticle(0, p, Elliptic(p, 1.0e6, 2.0e6)),
            NewParticle(1, p, Elliptic(p, 3.0e6, 9.0e6)),   // owns BOTH band edges
            NewParticle(2, p, Elliptic(p, 2.0e6, 4.0e6)),
        ]);
        // Particle 1 owns the top; particle 0 owns the bottom. Captured rather
        // than written as literals: periapsis/apoapsis come back through
        // a*(1±e), which lands an ulp off a round 1.0e6.
        double minBefore = field.MinRadius;
        double maxBefore = field.MaxRadius;
        Assert.Equal(1.0e6, minBefore, 3);
        Assert.Equal(9.0e6, maxBefore, 3);

        // Removing the particle that defines an edge deliberately does NOT
        // recompute the band: a stale-wide band is still a superset, which is
        // the only property the broadphase and the warp rule need, and
        // recomputing on every cull would cost more than it buys.
        RemoveParticleById(field, 1);
        Assert.Equal(2, field.Particles.Count);
        Assert.Equal(minBefore, field.MinRadius);
        Assert.Equal(maxBefore, field.MaxRadius);

        MarkConsumed(field.Particles[0]);
        RemoveConsumed(field);
        Assert.Single(field.Particles);
        Assert.Equal(minBefore, field.MinRadius);
        Assert.Equal(maxBefore, field.MaxRadius);
    }

    // ======================================================================
    // (6) SetMass's mu cascade refreshes the cached intervals AND the band.
    // ======================================================================

    [Fact]
    public void SetMassCascade_RefreshesCachedIntervalsAndBand_SoPromotionStillHappens()
    {
        // Geometry, all under the POST-cascade mu1 = 1.0e14:
        //   particle: periapsis 1.0e6 (at +X, t=0), apoapsis 5.0e6 (at -X,
        //             t = T/2 = 1632.5 s); |v| at periapsis = 12909.94 m/s.
        //   vessel:   circular at 5.0e6, phased so it arrives at (-5e6, 0, 0)
        //             at exactly t = T/2 — i.e. right on top of the particle.
        // Under the PRE-cascade mu0 = 1.3888...e14 that same periapsis state
        // has 1/a0 = 2/r - v^2/mu0 = 8.0e-7, so a0 = 1.25e6 and apoapsis0 =
        // 1.5e6: the field band BEFORE the cascade is [1.0e6, 1.5e6], which the
        // vessel's reach ([~4.95e6, ~5.05e6]) misses entirely. Only a band and
        // a cached interval refreshed by the cascade can ever see this particle.
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld(PreCascadeSystemJson);
        CelestialBody p = system["P"];
        double mu0 = p.GravitationalParameter;
        const double Mu1 = 1.0e14;

        OrbitalElements postCascadeParticleOrbit = Elliptic(p, 1.0e6, 5.0e6) with
        {
            GravitationalParameter = Mu1,
        };
        double halfPeriod = postCascadeParticleOrbit.Period / 2.0;
        OrbitalState particleAtEpoch =
            OrbitalMechanics.ToStateVectors(postCascadeParticleOrbit, 0.0);

        // Circular chaser at the particle's apoapsis radius, phased backwards
        // from the rendezvous: M(t_apo) = pi (the -X direction).
        var postCascadeVesselOrbit = new OrbitalElements(
            5.0e6, 0.0, 0.0, 0.0, 0.0,
            Math.PI - Math.Sqrt(Mu1 / (5.0e6 * 5.0e6 * 5.0e6)) * halfPeriod,
            0.0, Mu1);
        OrbitalState vesselAtEpoch =
            OrbitalMechanics.ToStateVectors(postCascadeVesselOrbit, 0.0);

        // Both are created under mu0 (the ctor's mu-match guard) and put into
        // PHYSICS / RAILS respectively; SetMass then rewrites the particle's
        // rails orbit under mu1 while leaving the PHYSICS vessel's state
        // vectors untouched, so both end up on exactly the orbits above.
        var vessel = new Vessel("V", p, OrbitalMechanics.FromStateVectors(
            vesselAtEpoch.Position, vesselAtEpoch.Velocity, mu0, 0.0));
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);

        DebrisParticle particle = NewParticle(0, p, OrbitalMechanics.FromStateVectors(
            particleAtEpoch.Position, particleAtEpoch.Velocity, mu0, 0.0));
        DebrisField field = InjectField(bsc, 0, p, [particle]);

        // The stale band cannot reach the vessel: this is the property the
        // whole test rests on, asserted rather than assumed.
        Assert.True(field.MaxRadius < 1.6e6, $"pre-cascade band top was {field.MaxRadius:R}");

        bsc.SetMass(p, Mu1);

        Assert.Equal(Mu1, particle.Orbit.GravitationalParameter);
        Assert.True(field.MaxRadius > 4.9e6,
            $"the cascade left the band at {field.MaxRadius:R} — it must widen to the " +
            "particle's new apoapsis or the broadphase rejects the whole field");

        long deadline = (long)(halfPeriod / clock.FixedDeltaTime) + 2_000;
        bool promoted = false;
        while (clock.TickCount < deadline && !promoted)
        {
            vessels.Advance(100);
            promoted = particle.Mode == DebrisMode.Physics;
        }

        Assert.True(promoted,
            "the particle never promoted — the cascade's cached interval/band refresh " +
            "is what the broadphase needs to find it");
    }

    // ======================================================================
    // (10) A particle promoted BEFORE a mu cascade demotes under the NEW mu.
    // ======================================================================

    [Fact]
    public void ParticlePromotedBeforeAMuCascade_DemotesUnderTheNewMu()
    {
        // SetMass skips PHYSICS particles entirely (their state vectors are
        // already authoritative and a parent mu change does not move them), so
        // a particle promoted before the cascade carries a pre-cascade Orbit
        // through it. What matters is that its eventual demotion derives
        // elements under the parent's CURRENT mu, not the one frozen at
        // promotion — otherwise it comes home onto a conic that disagrees with
        // its own parent, which is exactly the mu-match invariant the
        // DebrisParticle constructor exists to enforce.
        (StarSystem system, SimClock clock, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];
        double originalMu = p.GravitationalParameter;

        var vessel = new Vessel("V", p, Circular(p, 2.0e6));
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);

        DebrisParticle particle = NewParticle(0, p, Circular(p, 2.0e6));
        DebrisField field = InjectField(bsc, 0, p, [particle]);
        // Inside the bubble but not ON the vessel (Task 10): a particle placed
        // at the vessel's exact position is an IMPACT once the swept
        // narrowphase exists, and would be consumed here rather than living to
        // demote. Same perpendicular-offset idiom as the promotion test above.
        PromoteParticle(field, particle, new OrbitalState(
            vessel.PhysicsPosition + BubbleOffset(particle), vessel.PhysicsVelocity));
        vessels.Advance(1);
        Assert.Equal(DebrisMode.Physics, particle.Mode);

        double newMu = originalMu * 0.9;
        bsc.SetMass(p, newMu);
        Assert.Equal(newMu, p.GravitationalParameter);
        // Untouched by the cascade — still carrying the pre-cascade mu.
        Assert.Equal(DebrisMode.Physics, particle.Mode);
        Assert.Equal(originalMu, particle.Orbit.GravitationalParameter);

        // Strand it so the next chunk demotes it.
        Vec3d exitPosition = particle.PhysicsPosition;
        Vec3d exitVelocity = particle.PhysicsVelocity;
        double exitSeconds = clock.CurrentSeconds;
        vessels.SwitchToRails(vessel);
        vessels.Remove(vessel);

        vessels.Advance(1);

        Assert.Equal(DebrisMode.Rails, particle.Mode);
        Assert.Equal(newMu, particle.Orbit.GravitationalParameter);
        Assert.Equal(
            OrbitalMechanics.FromStateVectors(
                exitPosition, exitVelocity, newMu, exitSeconds),
            particle.Orbit);
    }

    // ======================================================================
    // (7) A demoted particle on an expanded orbit widens the field band, and
    //     the warp rule sees the wider band.
    // ======================================================================

    [Fact]
    public void DemotedParticleOnAnExpandedOrbit_WidensTheFieldBand_AndTheWarpRuleSeesIt()
    {
        (StarSystem system, _, SimulationModeController vessels,
            BodyStateController bsc) = NewWorld();
        CelestialBody p = system["P"];

        var chaser = new Vessel("Chaser", p, Circular(p, 2.0e6));
        vessels.Register(chaser);
        vessels.SwitchToPhysics(chaser);

        // A rails observer whose orbit misses the ORIGINAL band [2e6, 2e6]
        // entirely but sits inside the widened one.
        var observer = new Vessel("Observer", p, Elliptic(p, 8.0e6, 9.0e6));
        vessels.Register(observer);

        DebrisParticle particle = NewParticle(0, p, Circular(p, 2.0e6));
        DebrisField field = InjectField(bsc, 0, p, [particle]);
        double originalBandTop = field.MaxRadius;

        // Put it in the bubble — but not ON the chaser, which Task 10's swept
        // narrowphase would read as an impact and consume.
        Vec3d seat = chaser.PhysicsPosition + BubbleOffset(particle);
        StepPhysics(particle, seat, chaser.PhysicsVelocity, seat);
        PromoteParticle(field, particle, new OrbitalState(seat, chaser.PhysicsVelocity));
        vessels.Advance(1);
        Assert.Equal(DebrisMode.Physics, particle.Mode);

        // Stand in for Task 10's collision impulse: 1.3x the local speed puts
        // apoapsis near 1.09e7 m, far outside the band it was spawned with.
        StepPhysics(particle, particle.PhysicsPosition, particle.PhysicsVelocity * 1.3,
            particle.PreviousPhysicsPosition);

        // Take the chaser away so the demotion pass fires on the next chunk.
        vessels.SwitchToRails(chaser);
        vessels.Remove(chaser);

        // Before the demote: the band is untouched and the observer is clear.
        Assert.Equal(originalBandTop, field.MaxRadius);
        Assert.Equal(1_000_000, vessels.ClampWarp(1_000_000));

        vessels.Advance(1);

        Assert.Equal(DebrisMode.Rails, particle.Mode);
        Assert.True(field.MaxRadius > 1.0e7,
            $"the band top stayed at {field.MaxRadius:R}; the demoted particle now reaches " +
            $"{particle.Orbit.ApoapsisRadius:R}");
        Assert.Equal(SimulationModeController.MaxDebrisWarpFactor,
            vessels.ClampWarp(1_000_000));
    }
}
