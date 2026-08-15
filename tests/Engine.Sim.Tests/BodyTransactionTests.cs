using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13b Task 6 (design record §8.1–§8.3, addendum §5.1/B8/B9):
/// <c>BodyTransaction</c> and the atomic nine-step <c>Commit</c>. The pins
/// here are (g) atomicity — one test per refusal class, each asserting the
/// FULL system is bit-identical afterwards (the <c>Snapshot</c>/
/// <c>AssertUnchanged</c> house pattern from <see cref="MuCascadeTests"/>,
/// extended with parentage, the debris registry, and
/// <see cref="BodyStateController.Generation"/>) — plus the headline
/// remove-Luna-and-spawn-a-ring commit end to end, pin (h) conservation
/// through the LIVE spawn path, pin (k) orphaning continuity through the
/// commit, and one-shot transaction semantics. Internals are reached by
/// reflection — no InternalsVisibleTo, house style.
/// </summary>
public class BodyTransactionTests
{
    // Sun → Terra → Luna, real-ish numbers (the same hierarchy and orbital
    // elements DisruptionPlannerTests pins its happy path against, so
    // seed 1142 / N = 8 / band 0.1 at t = 86400 s is a known-good plan
    // here too — the planner is a pure function of these numbers and never
    // reads a body's NAME). Luna spins, so a LANDED vessel on it carries a
    // genuinely nonzero ω×r surface velocity and pin (k) has something to
    // conserve.
    //   Terra.SOI = 1.496e11·(3.986e14/1.327e20)^0.4 ≈ 9.25e8 m
    //   Luna.SOI  = 3.844e8·(4.9e12/3.986e14)^0.4     ≈ 6.62e7 m
    private const string SystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Terra", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0895, "raan": 0.4,
                             "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 },
                  "rotation": { "period": 2360591.0, "epochAngle": 0.3, "epoch": 0.0 } }
              ] } ] }
        """;

    // Two siblings whose spheres of influence each contain the OTHER body's
    // centre: at t = 0 both sit on the +X axis (raan = argPe = M₀ = 0,
    // e = 0), 1.0e9 m apart, each with an SOI of 1.0e11·(1e-4)^0.4 ≈
    // 2.51e9 m. The §8.3 membership recompute proposes A under B and B
    // under A simultaneously — a cycle, which no commit may apply. The file
    // itself LOADS (sibling-soi-overlap is a WARNING, never an error), so
    // the refusal is the transaction's, not the loader's.
    private const string TwinSystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "A", "mu": 1.327e16, "radius": 1.0e6,
              "orbit": { "a": 1.0e11, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "B", "mu": 1.327e16, "radius": 1.0e6,
              "orbit": { "a": 1.01e11, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    // Sun → {Terra, Wanderer}. At t = 0 both sit on the +X axis (Terra at
    // its periapsis, 1.4710e11 m; Wanderer circular at 1.4750e11 m), so the
    // Wanderer is 4.0e8 m from Terra — INSIDE Terra's 9.25e8 m sphere, while
    // Terra is far outside the Wanderer's own 8.3e7 m one. §8.3's membership
    // recompute must therefore adopt the Wanderer as a child of Terra, and
    // the result is still a tree (no cycle). No Luna here: the point of this
    // fixture is one unambiguous candidate parent.
    private const string WandererSystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Terra", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "Wanderer", "mu": 1.0e12, "radius": 3.0e5,
              "orbit": { "a": 1.475e11, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    // Sun → {Terra → Luna → Selenite, Ares}. Enough shape for the event
    // ordering pin (fix round 1, review finding 2): a two-deep removable
    // subtree (Luna, Selenite), two DIFFERENT parents to add under (Terra,
    // Ares), and two bodies to strand vessels on.
    //   Luna.SOI     = 6.617e7 m, Selenite (a 1.0e7) own SOI ≈ 8.4e5 m
    //   Ares.SOI     = 2.279e11·(4.28e13/1.327e20)^0.4 ≈ 5.77e8 m
    private const string BranchedSystemJson = """
        { "name": "Sun", "mu": 1.327e20, "radius": 6.96e8,
          "children": [
            { "name": "Terra", "mu": 3.986e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 },
              "children": [
                { "name": "Luna", "mu": 4.9e12, "radius": 1.737e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0895, "raan": 0.4,
                             "argPe": 5.5, "meanAnomalyAtEpoch": 2.1, "epoch": 0 },
                  "children": [
                    { "name": "Selenite", "mu": 1.0e10, "radius": 1.0e5,
                      "orbit": { "a": 1.0e7, "e": 0.01, "i": 0.05, "raan": 0.2, "argPe": 1.0,
                                 "meanAnomalyAtEpoch": 0.5, "epoch": 0 } }
                  ] }
              ] },
            { "name": "Ares", "mu": 4.28e13, "radius": 3.39e6,
              "orbit": { "a": 2.279e11, "e": 0.0934, "i": 0.032, "raan": 0.86, "argPe": 5.0,
                         "meanAnomalyAtEpoch": 0.3, "epoch": 0 } }
          ] }
        """;

    private const double PlanTimeSeconds = 86400.0;
    private const ulong HappyPathSeed = 1142UL;
    private const int RingParticleCount = 8;
    private const double BandHalfWidthFraction = 0.1;

    private sealed record World(
        StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Bodies)
    {
        public CelestialBody this[string name] => System[name];
    }

    /// <summary>dt = 1 s so <c>CurrentSeconds</c> is an exact integer number
    /// of seconds (Invariant 5's <c>epoch + ticks·dt</c> with an exactly
    /// representable dt): the plan-epoch invariant is an EQUALITY, so the
    /// test must not depend on 0.02·4320000 happening to round to
    /// 86400.</summary>
    private static World NewWorld(string json = SystemJson, long ticks = 86400)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(1.0);
        clock.Advance(ticks);
        var vessels = new SimulationModeController(clock);
        return new World(system, clock, vessels,
            new BodyStateController(system, clock, vessels, 0UL));
    }

    private static DisruptionPlan PlanRing(World world, ulong seed = HappyPathSeed) =>
        DisruptionPlanner.PlanRing(
            world["Luna"], RingParticleCount, seed, BandHalfWidthFraction,
            world.Clock.CurrentSeconds);

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static double LaplaceSoiRadius(double a, double mu, double parentMu) =>
        (double)typeof(CelestialBody)
            .GetMethod("LaplaceSoiRadius", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [a, mu, parentMu])!;

    private static void EnterLanded(Vessel vessel, in Vec3d bodyFixedPosition, double touchdownSpeed)
    {
        MethodInfo method = typeof(Vessel).GetMethod(
            "EnterLanded", BindingFlags.NonPublic | BindingFlags.Instance,
            null, [typeof(Vec3d).MakeByRefType(), typeof(double)], null)
            ?? throw new InvalidOperationException("EnterLanded(Vec3d, double) not found.");
        method.Invoke(vessel, [bodyFixedPosition, touchdownSpeed]);
    }

    /// <summary>The live hierarchy re-serialized in the system-definition
    /// schema — the SAME builder <c>Commit</c> runs the Phase 11 validator
    /// over on its staged result, so "the committed hierarchy is
    /// validator-clean" can be asserted directly instead of inferred from
    /// the commit not having thrown.</summary>
    private static string HierarchyJson(BodyStateController bodies) =>
        (string)typeof(BodyStateController)
            .GetMethod("HierarchyJsonInternal", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(bodies, [])!;

    // ---- vessel builders --------------------------------------------------

    private static Vessel RegisterRailsVessel(
        World world, CelestialBody parent, string name, double semiMajorAxis)
    {
        var elements = new OrbitalElements(
            semiMajorAxis, 0.05, 0.1, 0.2, 0.3, 0.4,
            world.Clock.CurrentSeconds, parent.GravitationalParameter);
        var vessel = new Vessel(name, parent, elements);
        world.Vessels.Register(vessel);
        return vessel;
    }

    private static Vessel RegisterLandedVessel(
        World world, CelestialBody parent, string name, double touchdownSpeed = 3.2)
    {
        Vessel vessel = RegisterRailsVessel(world, parent, name, parent.Radius * 2.0);
        EnterLanded(vessel, new Vec3d(parent.Radius, 0.0, 0.0), touchdownSpeed);
        return vessel;
    }

    private static OrbitalState Absolute(Vessel vessel, double t)
    {
        OrbitalState parent = vessel.Parent.AbsoluteState(t);
        OrbitalState local = vessel.ParentRelativeState(t);
        return new OrbitalState(
            parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    // ---- snapshot / bit-identity (pin (g)) --------------------------------

    private sealed record BodySnapshot(
        string Name, double Mu, double Radius, double Soi, OrbitalElements? Orbit,
        string? ParentName, string[] ChildNames, int CraterCount, bool HasAtmosphere);

    /// <summary>Every mutable number a commit could touch, walked in TREE
    /// pre-order (never <see cref="StarSystem.Bodies"/>, whose enumeration
    /// order is a Dictionary's).</summary>
    private static BodySnapshot[] Snapshot(World world)
    {
        var list = new List<BodySnapshot>();
        void Walk(CelestialBody body)
        {
            list.Add(new BodySnapshot(
                body.Name, body.GravitationalParameter, body.Radius, body.SoiRadius, body.Orbit,
                body.Parent?.Name, [.. body.Children.Select(c => c.Name)],
                body.Craters.Count, body.Atmosphere is not null));
            foreach (CelestialBody child in body.Children) Walk(child);
        }
        Walk(world.System.Root);
        return [.. list];
    }

    private static void AssertBitEqual(double expected, double actual, string what) =>
        Assert.True(
            BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
            $"{what}: expected {expected:R}, got {actual:R}");

    private static void AssertBitEqual(
        in OrbitalElements expected, in OrbitalElements actual, string what)
    {
        AssertBitEqual(expected.SemiMajorAxis, actual.SemiMajorAxis, $"{what}.a");
        AssertBitEqual(expected.Eccentricity, actual.Eccentricity, $"{what}.e");
        AssertBitEqual(expected.Inclination, actual.Inclination, $"{what}.i");
        AssertBitEqual(expected.LongitudeOfAscendingNode, actual.LongitudeOfAscendingNode,
            $"{what}.raan");
        AssertBitEqual(expected.ArgumentOfPeriapsis, actual.ArgumentOfPeriapsis, $"{what}.argPe");
        AssertBitEqual(expected.MeanAnomalyAtEpoch, actual.MeanAnomalyAtEpoch, $"{what}.M0");
        AssertBitEqual(expected.EpochSeconds, actual.EpochSeconds, $"{what}.epoch");
        AssertBitEqual(expected.GravitationalParameter, actual.GravitationalParameter, $"{what}.mu");
    }

    private static void AssertUnchanged(
        World world, BodySnapshot[] before, long generation,
        int debrisFields = 0, int debrisParticles = 0)
    {
        BodySnapshot[] after = Snapshot(world);
        Assert.Equal(before.Length, after.Length);
        Assert.Equal(before.Length, world.System.Bodies.Count);
        for (int i = 0; i < before.Length; i++)
        {
            Assert.Equal(before[i].Name, after[i].Name);
            AssertBitEqual(before[i].Mu, after[i].Mu, $"{before[i].Name} mu");
            AssertBitEqual(before[i].Radius, after[i].Radius, $"{before[i].Name} radius");
            AssertBitEqual(before[i].Soi, after[i].Soi, $"{before[i].Name} SOI");
            Assert.Equal(before[i].Orbit is null, after[i].Orbit is null);
            if (before[i].Orbit is { } expected)
                AssertBitEqual(expected, after[i].Orbit!.Value, $"{before[i].Name} elements");
            Assert.Equal(before[i].ParentName, after[i].ParentName);
            Assert.Equal(before[i].ChildNames, after[i].ChildNames);
            Assert.Equal(before[i].CraterCount, after[i].CraterCount);
            Assert.Equal(before[i].HasAtmosphere, after[i].HasAtmosphere);
        }
        Assert.Equal(generation, world.Bodies.Generation);
        Assert.Equal(debrisFields, world.Bodies.DebrisFields.Count);
        Assert.Equal(debrisParticles, world.Bodies.DebrisFields.Sum(f => f.Particles.Count));
    }

    private static Crater ValidCrater(CelestialBody body) =>
        new(new Vec3d(1.0, 0.0, 0.0), body.Radius * 0.01, body.Radius * 0.001, body.Radius * 1e-4);

    // ---- (1) the headline commit: remove Luna, spawn its ring -------------

    [Fact]
    public void Commit_RemoveLunaAndSpawnRing_AppliesEveryStructuralChangeOnce()
    {
        World world = NewWorld();
        CelestialBody luna = world["Luna"], terra = world["Terra"];
        Vessel lander = RegisterLandedVessel(world, luna, "Lander");
        double t = world.Clock.CurrentSeconds;
        OrbitalState landerBefore = Absolute(lander, t);
        // Sanity: Luna's spin gives the lander a real surface velocity, so
        // pin (k)'s ω×r term cannot pass by accident.
        Assert.True(landerBefore.Velocity.Length > 0.0);
        DisruptionPlan plan = PlanRing(world);

        var log = new List<string>();
        world.Bodies.BodyDestroyed += a => log.Add($"destroyed:{a.Body.Name}:{a.FormerParentName}");
        world.Bodies.BodyCreated += a => log.Add($"created:{a.Body.Name}");
        world.Bodies.VesselOrphaned += a => log.Add($"orphaned:{a.Vessel.Name}:{a.FormerParentName}");

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(luna);
        txn.SpawnDebrisFromPlan(plan);
        world.Bodies.Commit(txn);

        // Luna is gone from every reachable index.
        Assert.DoesNotContain(luna, world.System.Bodies);
        Assert.Throws<KeyNotFoundException>(() => world.System["Luna"]);
        Assert.DoesNotContain(luna, terra.Children);
        // …but its own Parent pointer survives, which is what let the
        // orphaning compose the old chain (Task 7's coupling note).
        Assert.Same(terra, luna.Parent);

        // The ring is live, with the plan's own masses (not a uniform draw).
        DebrisField field = Assert.Single(world.Bodies.DebrisFields);
        Assert.Same(terra, field.Parent);
        Assert.Equal(plan.FieldSpec.Seed, field.Seed);
        Assert.Equal(RingParticleCount, field.Particles.Count);
        for (int i = 0; i < RingParticleCount; i++)
        {
            AssertBitEqual(plan.ParticleMasses[i], field.Particles[i].MassKg, $"particle {i} mass");
            AssertBitEqual(plan.ParticleOrbits[i], field.Particles[i].Orbit, $"particle {i} orbit");
        }

        // The lander is orphaned onto Terra, continuous through the commit.
        Assert.Equal(VesselMode.Physics, lander.Mode);
        Assert.Same(terra, lander.Parent);
        OrbitalState landerAfter = Absolute(lander, t);
        double positionError = (landerAfter.Position - landerBefore.Position).Length
            / Math.Max(landerBefore.Position.Length, 1.0);
        double velocityError = (landerAfter.Velocity - landerBefore.Velocity).Length
            / Math.Max(landerBefore.Velocity.Length, 1.0);
        Assert.True(positionError < 1e-9, $"orphaned position moved {positionError:E3} relative");
        Assert.True(velocityError < 1e-9, $"orphaned velocity moved {velocityError:E3} relative");

        // ONE generation bump for the whole transaction (the Task 4 seam).
        Assert.Equal(1L, world.Bodies.Generation);

        // Events: removals, then additions, then orphanings.
        Assert.Equal(["destroyed:Luna:Terra", "orphaned:Lander:Luna"], log);

        // The surviving hierarchy is validator-clean.
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_RemoveLunaAndSpawnRing_ConservesMassAndAngularMomentum()
    {
        World world = NewWorld();
        double t = world.Clock.CurrentSeconds;
        DisruptionPlan plan = PlanRing(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(world["Luna"]);
        txn.SpawnDebrisFromPlan(plan);
        world.Bodies.Commit(txn);

        DebrisField field = Assert.Single(world.Bodies.DebrisFields);
        double totalMass = 0.0;
        var angularMomentum = Vec3d.Zero;
        foreach (DebrisParticle particle in field.Particles)
        {
            totalMass += particle.MassKg;
            OrbitalState state = OrbitalMechanics.ToStateVectors(particle.Orbit, t);
            angularMomentum += particle.MassKg * Vec3d.Cross(state.Position, state.Velocity);
        }

        double massError = Math.Abs(totalMass - plan.PlannedTotalMass) / plan.PlannedTotalMass;
        Assert.True(massError < 1e-12, $"total mass off by {massError:E3} relative (pin is 1e-12)");
        double momentumError = (angularMomentum - plan.PlannedAngularMomentum).Length
            / plan.PlannedAngularMomentum.Length;
        Assert.True(momentumError < 1e-10,
            $"angular momentum off by {momentumError:E3} relative (pin (h) is 1e-10)");
    }

    // ---- (2) AddBody ------------------------------------------------------

    [Fact]
    public void Commit_AddBody_FragmentBecomesARealValidatorCleanChild()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"];
        // Circular in the ecliptic at 1.0e8 m: inside Terra's sphere
        // (9.25e8 m), far outside Luna's (6.62e7 m around a Luna that is
        // 3.8e8 m away), and well above Terra's surface.
        double radius = 1.0e8;
        double speed = Math.Sqrt(terra.GravitationalParameter / radius);
        var spec = new BodySpec(
            "Fragment", terra, GravitationalParameter: 1.0e10, Radius: 5.0e4,
            new OrbitalState(new Vec3d(radius, 0.0, 0.0), new Vec3d(0.0, 0.0, speed)));

        var created = new List<string>();
        world.Bodies.BodyCreated += a => created.Add($"{a.Body.Name}:{a.ParentName}");

        BodyTransaction txn = world.Bodies.BeginTransaction();
        CelestialBody fragment = txn.AddBody(spec);
        // Staged only: nothing is reachable until Commit.
        Assert.Throws<KeyNotFoundException>(() => world.System["Fragment"]);
        Assert.DoesNotContain(fragment, terra.Children);
        world.Bodies.Commit(txn);

        Assert.Same(fragment, world.System["Fragment"]);
        Assert.Contains(fragment, terra.Children);
        Assert.Same(terra, fragment.Parent);
        Assert.Equal(["Fragment:Terra"], created);
        OrbitalElements orbit = Assert.NotNull(fragment.Orbit);
        AssertBitEqual(terra.GravitationalParameter, orbit.GravitationalParameter, "fragment mu");
        AssertBitEqual(world.Clock.CurrentSeconds, orbit.EpochSeconds, "fragment epoch");
        AssertBitEqual(
            LaplaceSoiRadius(orbit.SemiMajorAxis, fragment.GravitationalParameter,
                terra.GravitationalParameter),
            fragment.SoiRadius, "fragment SOI");
        // The state it was specified with is the state it has.
        OrbitalState state = fragment.ParentRelativeState(world.Clock.CurrentSeconds);
        Assert.True((state.Position - spec.ParentRelativeState.Position).Length
            < 1e-9 * radius, "fragment position round trip");
        Assert.True((state.Velocity - spec.ParentRelativeState.Velocity).Length
            < 1e-9 * speed, "fragment velocity round trip");
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    // ---- (1b) the full event ordering, N > 1 in every bucket --------------

    [Fact]
    public void Commit_ManyRemovalsAdditionsAndOrphans_FiresEventsInThePinnedOrder()
    {
        World world = NewWorld(BranchedSystemJson);
        CelestialBody terra = world["Terra"], ares = world["Ares"];
        CelestialBody luna = world["Luna"], selenite = world["Selenite"];

        // Registration order is deliberately NOT alphabetical and NOT the
        // tree order, so "registration order" is distinguishable from both.
        Vessel beta = RegisterLandedVessel(world, luna, "Beta");
        Vessel alpha = RegisterRailsVessel(world, selenite, "Alpha", 3.0e5);

        double terraSpeed = Math.Sqrt(terra.GravitationalParameter / 1.0e8);
        double aresSpeed = Math.Sqrt(ares.GravitationalParameter / 5.0e7);
        var underTerra = new BodySpec(
            "FragmentT", terra, 1.0e10, 5.0e4,
            new OrbitalState(new Vec3d(1.0e8, 0.0, 0.0), new Vec3d(0.0, 0.0, terraSpeed)));
        var underAres = new BodySpec(
            "FragmentA", ares, 1.0e10, 5.0e4,
            new OrbitalState(new Vec3d(5.0e7, 0.0, 0.0), new Vec3d(0.0, 0.0, aresSpeed)));

        var log = new List<string>();
        world.Bodies.BodyDestroyed += a => log.Add($"destroyed:{a.Body.Name}:{a.FormerParentName}");
        world.Bodies.BodyCreated += a => log.Add($"created:{a.Body.Name}:{a.ParentName}");
        world.Bodies.VesselOrphaned += a => log.Add($"orphaned:{a.Vessel.Name}:{a.FormerParentName}");

        BodyTransaction txn = world.Bodies.BeginTransaction();
        // Staged in REVERSE of every pinned order: the deepest removal first,
        // and the addition under the LATER parent first. If any bucket fired
        // in staging order, this test would see it.
        txn.RemoveBody(selenite);
        txn.RemoveBody(luna);
        CelestialBody fragmentA = txn.AddBody(underAres);
        CelestialBody fragmentT = txn.AddBody(underTerra);
        world.Bodies.Commit(txn);

        Assert.Equal(
        [
            // removals: pre-order of the PRE-transaction tree (parent first)
            "destroyed:Luna:Terra",
            "destroyed:Selenite:Luna",
            // additions: pre-order of the RESULT tree (Terra's subtree before
            // Ares's), NOT the staging order they were added in
            "created:FragmentT:Terra",
            "created:FragmentA:Ares",
            // orphanings: vessel REGISTRATION order
            "orphaned:Beta:Luna",
            "orphaned:Alpha:Selenite",
        ], log);

        Assert.Same(terra, beta.Parent);
        Assert.Same(terra, alpha.Parent);
        Assert.Equal(VesselMode.Physics, beta.Mode);
        Assert.Equal(VesselMode.Physics, alpha.Mode);
        Assert.Contains(fragmentT, terra.Children);
        Assert.Contains(fragmentA, ares.Children);
        Assert.Throws<KeyNotFoundException>(() => world.System["Luna"]);
        Assert.Throws<KeyNotFoundException>(() => world.System["Selenite"]);
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    // ---- (2b) §8.3 body reparenting by SOI membership ---------------------

    [Fact]
    public void Commit_BodyInsideASiblingsSphere_IsReparentedWithContinuousAbsoluteState()
    {
        World world = NewWorld(WandererSystemJson, ticks: 0);
        CelestialBody terra = world["Terra"], wanderer = world["Wanderer"], sun = world["Sun"];
        double t = world.Clock.CurrentSeconds;
        OrbitalState before = wanderer.AbsoluteState(t);
        Assert.Same(sun, wanderer.Parent);

        // The transaction itself asks for none of this: §8.3 recomputes SOI
        // membership over the RESULT hierarchy on every commit, and this
        // arrangement was already inside Terra's sphere.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.AddCrater(terra, ValidCrater(terra));
        world.Bodies.Commit(txn);

        Assert.Same(terra, wanderer.Parent);
        Assert.Contains(wanderer, terra.Children);
        Assert.DoesNotContain(wanderer, sun.Children);
        // Elements re-derived under the NEW parent's μ, sphere recomputed
        // from them, and the world did not move (Invariant 3's payoff: the
        // bookkeeping parent changed, the physics did not).
        OrbitalElements orbit = Assert.NotNull(wanderer.Orbit);
        AssertBitEqual(terra.GravitationalParameter, orbit.GravitationalParameter, "wanderer mu");
        AssertBitEqual(
            LaplaceSoiRadius(orbit.SemiMajorAxis, wanderer.GravitationalParameter,
                terra.GravitationalParameter),
            wanderer.SoiRadius, "wanderer SOI");
        OrbitalState after = wanderer.AbsoluteState(t);
        Assert.True((after.Position - before.Position).Length < 1e-9 * before.Position.Length,
            $"reparent moved the body {(after.Position - before.Position).Length} m");
        Assert.True((after.Velocity - before.Velocity).Length < 1e-9 * before.Velocity.Length,
            $"reparent changed velocity by {(after.Velocity - before.Velocity).Length} m/s");
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
        Assert.Equal(1L, world.Bodies.Generation);
    }

    // ---- (2c) SetState ----------------------------------------------------

    [Fact]
    public void Commit_SetState_ReDerivesElementsFromTheStagedStateVectors()
    {
        World world = NewWorld();
        CelestialBody luna = world["Luna"];
        double t = world.Clock.CurrentSeconds;
        OrbitalState before = luna.ParentRelativeState(t);
        var staged = new OrbitalState(before.Position, before.Velocity * 1.01);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetState(luna, staged);
        world.Bodies.Commit(txn);

        OrbitalState after = luna.ParentRelativeState(t);
        Assert.True((after.Position - staged.Position).Length < 1e-9 * staged.Position.Length,
            "the staged position is the state Luna now has");
        Assert.True((after.Velocity - staged.Velocity).Length < 1e-9 * staged.Velocity.Length,
            "the staged velocity is the state Luna now has");
        OrbitalElements orbit = Assert.NotNull(luna.Orbit);
        AssertBitEqual(t, orbit.EpochSeconds, "re-derived epoch");
        AssertBitEqual(
            LaplaceSoiRadius(orbit.SemiMajorAxis, luna.GravitationalParameter,
                world["Terra"].GravitationalParameter),
            luna.SoiRadius, "Luna's recomputed SOI");
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    // ---- (3) pin (g): one test per refusal class --------------------------

    [Fact]
    public void Commit_ResultFailsThePhase11Validator_RefusesAtomically()
    {
        World world = NewWorld();
        CelestialBody luna = world["Luna"];
        double t = world.Clock.CurrentSeconds;
        OrbitalState state = luna.ParentRelativeState(t);
        BodySnapshot[] before = Snapshot(world);

        // 1.35× the orbital velocity keeps Luna bound (escape needs √2×) but
        // throws its apoapsis far outside Terra's sphere of influence — the
        // validator's child-outside-soi ERROR on the RESULT hierarchy.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetState(luna, new OrbitalState(state.Position, state.Velocity * 1.35));
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("child-outside-soi", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_ResultHierarchyContainsACycle_RefusesWithTheRuledErrorId()
    {
        World world = NewWorld(TwinSystemJson, ticks: 0);
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.AddCrater(world["A"], ValidCrater(world["A"]));
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("nbody-hierarchy-cycle", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_PlanEpochDoesNotMatchTheCommitTick_RefusesAtomically()
    {
        World world = NewWorld();
        DisruptionPlan plan = PlanRing(world);
        BodySnapshot[] before = Snapshot(world);
        // One tick later the plan's masses no longer conserve what they
        // solved for: the commit must refuse rather than silently spawn.
        world.Clock.Advance();

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(world["Luna"]);
        txn.SpawnDebrisFromPlan(plan);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("epoch", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_StagedMassChangeTripsTheEightChecks_RefusesAtomically()
    {
        World world = NewWorld();
        BodySnapshot[] before = Snapshot(world);

        // Halving Terra's μ both shrinks its sphere and unbinds Luna — the
        // SAME refusal SetMass makes on its own, reached through staging.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetMass(world["Terra"], 3.986e14 / 2.0);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("Luna", ex.Message);
        Assert.Contains("sphere of influence", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_RemoveBodyWhoseChildrenSurvive_RefusesAtomically()
    {
        World world = NewWorld();
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(world["Terra"]);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("Luna", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_RemoveBodyWithEveryChildAlsoRemoved_Succeeds()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"], luna = world["Luna"], sun = world["Sun"];

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(terra);
        txn.RemoveBody(luna);
        world.Bodies.Commit(txn);

        Assert.Empty(sun.Children);
        Assert.Single(world.System.Bodies);
        Assert.Equal(1L, world.Bodies.Generation);
    }

    [Fact]
    public void Commit_RemovingABodyThatAnExistingDebrisFieldOrbits_RefusesAtomically()
    {
        World world = NewWorld();
        CelestialBody luna = world["Luna"], terra = world["Terra"];
        // A ring around Luna, spawned by an earlier commit.
        BodyTransaction first = world.Bodies.BeginTransaction();
        first.SpawnDebris(new DebrisFieldSpec(
            luna, Seed: 3UL, ParticleCount: 4, TotalMassKg: 1.0e9,
            MinPeriapsis: 3.0e6, MaxApoapsis: 5.0e6, MaxInclination: 0.1,
            MeanParticleRadius: 1.0, DragArea: 3.0));
        world.Bodies.Commit(first);
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(luna);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("Luna", ex.Message);
        AssertUnchanged(world, before, generation: 1, debrisFields: 1, debrisParticles: 4);
        Assert.Contains(luna, terra.Children);
    }

    // ---- (3b) the RESULT-tree vessel-membership predicate (fix round 1,
    // review finding 1) — two repros the per-capture eight checks miss ------

    [Fact]
    public void Commit_StagedStateShrinksASphereOutFromUnderARailsVessel_RefusesAtomically()
    {
        World world = NewWorld();
        CelestialBody luna = world["Luna"];
        double t = world.Clock.CurrentSeconds;
        // Apoapsis 5.8e7 m: comfortably inside Luna's live 6.617e7 m sphere,
        // outside the 5.18e7 m one a slower Luna would have.
        Vessel vessel = RegisterRailsVessel(world, luna, "Ranger", 5.8e7 / 1.05);
        Assert.True(vessel.Orbit.ApoapsisRadius < luna.SoiRadius);
        OrbitalState lunaState = luna.ParentRelativeState(t);
        BodySnapshot[] before = Snapshot(world);

        // SetState stages NO mass change, so not one of SetMass's eight
        // checks runs anywhere — and the Phase 11 validator has no vessel
        // rules. Only the result-tree predicate can see this.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetState(luna, new OrbitalState(lunaState.Position, lunaState.Velocity * 0.85));
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("Ranger", ex.Message);
        Assert.Contains("RESULTING hierarchy", ex.Message);
        AssertUnchanged(world, before, generation: 0);
        Assert.Same(luna, vessel.Parent);
    }

    [Fact]
    public void Commit_TwoStagedMassChangesEachOverestimateTheResultSphere_RefusesAtomically()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"], luna = world["Luna"];
        // Terra ×4 and Luna ×0.5 together collapse Luna's sphere to ≈1.65e7 m,
        // but EACH capture is taken against the other's LIVE μ, so both
        // overestimate it (≈5.0e7 m and ≈2.2e7 m). A vessel between the
        // estimates and the truth passes both eight-check passes.
        Vessel vessel = RegisterRailsVessel(world, luna, "Surveyor", 1.9e7 / 1.05);
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetMass(terra, 4.0 * terra.GravitationalParameter);
        txn.SetMass(luna, 0.5 * luna.GravitationalParameter);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("Surveyor", ex.Message);
        // The RESULT-tree predicate's own wording, not the eight checks'
        // ("recomputed sphere of influence") — this pins WHICH layer caught it.
        Assert.Contains("RESULTING hierarchy", ex.Message);
        AssertUnchanged(world, before, generation: 0);
        Assert.Same(luna, vessel.Parent);
    }

    [Fact]
    public void Commit_SphereShrinksButNoVesselIsAffected_StillCommits()
    {
        World world = NewWorld();
        CelestialBody luna = world["Luna"];
        double t = world.Clock.CurrentSeconds;
        // Same shrink as the first repro, but this vessel's apoapsis
        // (1.05e7 m) stays far inside the resulting 5.18e7 m sphere.
        Vessel vessel = RegisterRailsVessel(world, luna, "Ranger", 1.0e7);
        OrbitalState lunaState = luna.ParentRelativeState(t);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetState(luna, new OrbitalState(lunaState.Position, lunaState.Velocity * 0.85));
        world.Bodies.Commit(txn);

        Assert.Same(luna, vessel.Parent);
        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.True(luna.SoiRadius < 5.5e7, $"Luna's sphere should have shrunk, is {luna.SoiRadius}");
        Assert.True(vessel.Orbit.ApoapsisRadius < luna.SoiRadius);
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    // ---- (3c) the capture pass's membership view is the STAGED RESULT
    // (13b whole-branch review, finding D) ----------------------------------

    [Fact]
    public void Commit_RemoveLunaAndHalveTerrasMass_CommitsInsteadOfRefusingOverTheRemovedChild()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"], luna = world["Luna"], sun = world["Sun"];
        double halved = terra.GravitationalParameter / 2.0;
        // The headline disruption: the moon is destroyed AND most of the
        // parent's mass leaves with it, in ONE atomic transaction. Halving
        // Terra's μ would strand a SURVIVING Luna (that is the refusal the
        // test above pins), but Luna is not in the result hierarchy at all.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(luna);
        txn.SetMass(terra, halved);
        world.Bodies.Commit(txn);

        Assert.Throws<KeyNotFoundException>(() => world.System["Luna"]);
        Assert.Empty(terra.Children);
        AssertBitEqual(halved, terra.GravitationalParameter, "Terra mu");
        AssertBitEqual(
            LaplaceSoiRadius(terra.Orbit!.Value.SemiMajorAxis, halved,
                sun.GravitationalParameter),
            terra.SoiRadius, "Terra's recomputed SOI");
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_RemoveTheChildAVesselOrbits_DoesNotJudgeItAgainstThatChildsRecomputedSphere()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"], luna = world["Luna"];
        // Apoapsis 5.0e7 m: inside Luna's live 6.62e7 m sphere, but OUTSIDE
        // the ≈3.43e7 m sphere the capture pass recomputes for a Luna orbiting
        // a twice-as-heavy Terra — check 5's exact trigger, aimed at a body
        // the same transaction removes. §8.2 step 6 orphans the vessel, and
        // ValidateVesselMembershipAgainstResult skips it for that very reason.
        Vessel vessel = RegisterRailsVessel(world, luna, "Ranger", 5.0e7 / 1.05);
        Assert.True(vessel.Orbit.ApoapsisRadius < luna.SoiRadius,
            "the vessel must start comfortably inside Luna's LIVE sphere");

        var log = new List<string>();
        world.Bodies.VesselOrphaned += a => log.Add($"orphaned:{a.Vessel.Name}:{a.FormerParentName}");

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(luna);
        txn.SetMass(terra, 2.0 * terra.GravitationalParameter);
        world.Bodies.Commit(txn);

        Assert.Same(terra, vessel.Parent);
        Assert.Equal(["orphaned:Ranger:Luna"], log);
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_ShrinkingAParentUntilItsChildLeavesTheSphere_ReparentsInsteadOfRefusing()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"], luna = world["Luna"], sun = world["Sun"];
        double t = world.Clock.CurrentSeconds;
        OrbitalState before = luna.AbsoluteState(t);
        // μ × 0.1 drops Terra's sphere to ≈3.68e8 m, under the ≈3.99e8 m Luna
        // actually sits at, so §8.3's membership recompute hands Luna to the
        // Sun and the result is validator-clean. The capture pass must judge
        // Luna against its RESULT parent (the Sun), not re-derive it under
        // Terra's new μ — where it is hyperbolic and check 1 refuses.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetMass(terra, 0.1 * terra.GravitationalParameter);
        world.Bodies.Commit(txn);

        Assert.Same(sun, luna.Parent);
        Assert.Contains(luna, sun.Children);
        Assert.Empty(terra.Children);
        OrbitalElements orbit = Assert.NotNull(luna.Orbit);
        AssertBitEqual(sun.GravitationalParameter, orbit.GravitationalParameter, "Luna's new mu");
        Assert.False(orbit.IsHyperbolic, "Luna's heliocentric orbit must be closed");
        OrbitalState after = luna.AbsoluteState(t);
        Assert.True((after.Position - before.Position).Length < 1e-9 * before.Position.Length,
            "the reparent must not move Luna");
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_MassChangeOnABodyABodyIsReparentedUnder_JudgesItAgainstTheResultParent()
    {
        World world = NewWorld(WandererSystemJson, ticks: 0);
        CelestialBody terra = world["Terra"], wanderer = world["Wanderer"];
        double halved = terra.GravitationalParameter / 2.0;
        // Terra has no LIVE children at all here — the Wanderer only becomes
        // one through §8.3. Halving Terra's μ still leaves a 7.0e8 m sphere,
        // well outside the Wanderer's 4.0e8 m Terra-relative apoapsis, so the
        // adoption survives the mass change and the capture pass must derive
        // the Wanderer from its RESULT-parent-relative state.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetMass(terra, halved);
        world.Bodies.Commit(txn);

        Assert.Same(terra, wanderer.Parent);
        OrbitalElements orbit = Assert.NotNull(wanderer.Orbit);
        AssertBitEqual(halved, orbit.GravitationalParameter, "wanderer mu");
        AssertBitEqual(
            LaplaceSoiRadius(orbit.SemiMajorAxis, wanderer.GravitationalParameter, halved),
            wanderer.SoiRadius, "wanderer SOI");
        Assert.True(orbit.ApoapsisRadius < terra.SoiRadius,
            $"the Wanderer's {orbit.ApoapsisRadius:R} m apoapsis must fit Terra's " +
            $"{terra.SoiRadius:R} m sphere");
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_RemoveAGrandchild_DoesNotJudgeItAgainstItsParentsRecomputedSphere()
    {
        World world = NewWorld(BranchedSystemJson);
        CelestialBody terra = world["Terra"], luna = world["Luna"], selenite = world["Selenite"];
        // μ × 24 collapses Luna's sphere to ≈9.85e6 m, under Selenite's
        // 1.01e7 m apoapsis — check 2's exact trigger. Selenite leaves in the
        // same transaction, so the grandchild loop must not see it either.
        Assert.True(selenite.Orbit!.Value.ApoapsisRadius < luna.SoiRadius,
            "Selenite must start inside Luna's LIVE sphere");

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(selenite);
        txn.SetMass(terra, 24.0 * terra.GravitationalParameter);
        world.Bodies.Commit(txn);

        Assert.Throws<KeyNotFoundException>(() => world.System["Selenite"]);
        Assert.Empty(luna.Children);
        Assert.Same(terra, luna.Parent);
        Assert.True(luna.SoiRadius < selenite.Orbit!.Value.ApoapsisRadius,
            $"Luna's sphere ({luna.SoiRadius:R} m) must have collapsed under the apoapsis " +
            $"Selenite had ({selenite.Orbit!.Value.ApoapsisRadius:R} m), or this pins nothing");
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_RemovingAnUnrelatedBody_DoesNotExcuseAChildTheMassChangeWouldStrand()
    {
        World world = NewWorld(BranchedSystemJson);
        CelestialBody terra = world["Terra"];
        BodySnapshot[] before = Snapshot(world);

        // Conservativeness pin: the staged-result view skips bodies the
        // transaction ACTUALLY removes, and nothing else. Ares leaving does
        // not make a stranded, surviving Luna acceptable.
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(world["Ares"]);
        txn.SetMass(terra, terra.GravitationalParameter / 2.0);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("Luna", ex.Message);
        Assert.Contains("sphere of influence", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    // ---- (3d) a staged spawn is bounded by the RESULT sphere ONLY
    // (13b whole-branch review, finding E) ----------------------------------

    [Fact]
    public void Commit_MassChangeGrowsTheSphere_AllowsASpawnThatFitsTheResultingOne()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"];
        double liveSoi = terra.SoiRadius;
        // μ × 4 grows the Laplace sphere by 4^0.4 ≈ 1.741, to ≈1.61e9 m. The
        // band sits between the live sphere and the resulting one: the staged
        // spec check must measure it against the sphere Terra will HAVE.
        var spec = new DebrisFieldSpec(
            terra, Seed: 11UL, ParticleCount: 6, TotalMassKg: 1.0e12,
            MinPeriapsis: 1.0e9, MaxApoapsis: 1.2e9, MaxInclination: 0.05,
            MeanParticleRadius: 1.5, DragArea: 4.0);
        Assert.True(spec.MaxApoapsis > liveSoi,
            $"the band must overreach the LIVE sphere ({liveSoi:R} m) or this pins nothing");

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SetMass(terra, 4.0 * terra.GravitationalParameter);
        txn.SpawnDebris(spec);
        world.Bodies.Commit(txn);

        Assert.True(spec.MaxApoapsis < terra.SoiRadius,
            $"the band must fit the RESULTING sphere ({terra.SoiRadius:R} m)");
        DebrisField field = Assert.Single(world.Bodies.DebrisFields);
        Assert.Equal(spec.ParticleCount, field.Particles.Count);
        Assert.Same(terra, field.Parent);
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.False(StarSystem.Validate(HierarchyJson(world.Bodies)).HasErrors);
    }

    [Fact]
    public void Commit_MassChangeShrinksTheSphere_StillRefusesASpawnBeyondTheResultingOne()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"];
        // The shrink direction, which the staged check already covered: the
        // band fits Terra's LIVE 9.25e8 m sphere and overreaches the ≈7.01e8 m
        // one a half-mass Terra has. (Luna leaves in the same transaction so
        // the mass change itself is legal — finding D's fix.)
        var spec = new DebrisFieldSpec(
            terra, Seed: 12UL, ParticleCount: 6, TotalMassKg: 1.0e12,
            MinPeriapsis: 7.5e8, MaxApoapsis: 8.0e8, MaxInclination: 0.05,
            MeanParticleRadius: 1.5, DragArea: 4.0);
        double liveSoi = terra.SoiRadius;
        Assert.True(spec.MaxApoapsis < liveSoi, "the band must fit the LIVE sphere");
        double halved = terra.GravitationalParameter / 2.0;
        double resultSoi = LaplaceSoiRadius(
            terra.Orbit!.Value.SemiMajorAxis, halved, world["Sun"].GravitationalParameter);
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(world["Luna"]);
        txn.SetMass(terra, halved);
        txn.SpawnDebris(spec);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("MaxApoapsis", ex.Message);
        Assert.Contains("RESULTING hierarchy", ex.Message);
        // The RESULT radius is the one it measured against, not the live one.
        Assert.Contains($"{resultSoi:R}", ex.Message);
        Assert.DoesNotContain($"{liveSoi:R}", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_SpawnBeyondAnUnchangedSphere_StillRefusesAtomically()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"];
        // Nothing moves the sphere, so live and result agree: the same
        // refusal the non-transactional spawn path makes
        // (DebrisSpawnTests.SpawnFieldInternal_MaxApoapsisAtOrBeyondParentSoi_
        // RefusedAtomically) must still fire here.
        var spec = new DebrisFieldSpec(
            terra, Seed: 13UL, ParticleCount: 6, TotalMassKg: 1.0e12,
            MinPeriapsis: 9.0e8, MaxApoapsis: 1.2e9, MaxInclination: 0.05,
            MeanParticleRadius: 1.5, DragArea: 4.0);
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.SpawnDebris(spec);
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("MaxApoapsis", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_EmptyTransaction_IsRefused()
    {
        World world = NewWorld();
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("empty", ex.Message);
        AssertUnchanged(world, before, generation: 0);
    }

    [Fact]
    public void Commit_TransactionFromAnotherController_IsRefused()
    {
        World world = NewWorld(), other = NewWorld();
        BodySnapshot[] before = Snapshot(world);

        BodyTransaction txn = other.Bodies.BeginTransaction();
        txn.AddCrater(other["Luna"], ValidCrater(other["Luna"]));
        Assert.Throws<ArgumentException>(() => world.Bodies.Commit(txn));
        AssertUnchanged(world, before, generation: 0);
        AssertUnchanged(other, Snapshot(other), generation: 0);

        // Handing a transaction to the wrong controller is a caller mistake,
        // not a decision about the transaction: it is NOT consumed, and the
        // controller that opened it can still commit it.
        other.Bodies.Commit(txn);
        Assert.Single(other["Luna"].Craters);
        Assert.Equal(1L, other.Bodies.Generation);
    }

    // ---- (4) one-shot semantics -------------------------------------------

    [Fact]
    public void Commit_TransactionReusedAfterASuccessfulCommit_IsRefused()
    {
        World world = NewWorld();
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.AddCrater(world["Luna"], ValidCrater(world["Luna"]));
        world.Bodies.Commit(txn);

        Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Throws<InvalidOperationException>(() => txn.RemoveBody(world["Luna"]));
        Assert.Equal(1L, world.Bodies.Generation);
        Assert.Single(world["Luna"].Craters);
    }

    [Fact]
    public void Commit_TransactionReusedAfterARefusal_IsRefused()
    {
        World world = NewWorld();
        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.RemoveBody(world["Terra"]);
        Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));

        // Consumed by the refusal too: retrying (or amending and retrying)
        // a transaction that has already been decided is not a thing.
        InvalidOperationException ex =
            Assert.Throws<InvalidOperationException>(() => world.Bodies.Commit(txn));
        Assert.Contains("already", ex.Message);
        Assert.Throws<InvalidOperationException>(() => txn.RemoveBody(world["Luna"]));
    }

    // ---- (5) the Generation seam ------------------------------------------

    [Fact]
    public void Commit_ManyStagedMutations_BumpsGenerationExactlyOnce()
    {
        World world = NewWorld();
        CelestialBody terra = world["Terra"], luna = world["Luna"];
        var spec = new DebrisFieldSpec(
            terra, Seed: 7UL, ParticleCount: 16, TotalMassKg: 1.0e12,
            MinPeriapsis: 1.0e8, MaxApoapsis: 2.0e8, MaxInclination: 0.2,
            MeanParticleRadius: 2.0, DragArea: 12.0);

        BodyTransaction txn = world.Bodies.BeginTransaction();
        txn.AddCrater(luna, ValidCrater(luna));
        txn.AddCrater(luna, ValidCrater(luna));
        // Top altitude stays under Terra's DERIVED physics altitude
        // (2% of 6.371e6 m = 127 420 m) — the constructor rule
        // SetAtmosphere re-runs, and the transaction re-runs identically.
        txn.SetAtmosphere(terra, new AtmosphereModel(1.225, 8500.0, 1.0e5, "N2/O2"));
        txn.SpawnDebris(spec);
        world.Bodies.Commit(txn);

        Assert.Equal(2, luna.Craters.Count);
        Assert.NotNull(terra.Atmosphere);
        Assert.Equal(16, Assert.Single(world.Bodies.DebrisFields).Particles.Count);
        Assert.Equal(1L, world.Bodies.Generation);
    }

    // ---- (6) staging refuses the obviously wrong, eagerly -----------------

    [Fact]
    public void AddBody_DuplicateName_IsRefusedAtStagingTime()
    {
        World world = NewWorld();
        BodyTransaction txn = world.Bodies.BeginTransaction();
        Assert.Throws<ArgumentException>(() => txn.AddBody(new BodySpec(
            "Luna", world["Terra"], 1.0e10, 5.0e4,
            new OrbitalState(new Vec3d(1.0e8, 0.0, 0.0), new Vec3d(0.0, 0.0, 2.0e3)))));
    }

    [Fact]
    public void RemoveBody_ForeignOrRootBody_IsRefusedAtStagingTime()
    {
        World world = NewWorld(), other = NewWorld();
        BodyTransaction txn = world.Bodies.BeginTransaction();
        Assert.Throws<ArgumentException>(() => txn.RemoveBody(other["Luna"]));
        Assert.Throws<ArgumentException>(() => txn.RemoveBody(world["Sun"]));
    }
}
