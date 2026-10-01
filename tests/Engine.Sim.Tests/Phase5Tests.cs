using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class Phase5Tests
{
    // ---- reflection helper (house pattern; no InternalsVisibleTo — same
    // as MuCascadeTests) ----------------------------------------------------

    private static double LaplaceSoiRadius(double a, double mu, double parentMu) =>
        (double)typeof(CelestialBody)
            .GetMethod("LaplaceSoiRadius", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [a, mu, parentMu])!;

    private static void AssertBitEqual(double expected, double actual, string what) =>
        Assert.True(
            BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
            $"{what}: expected {expected:R} (bits {BitConverter.DoubleToInt64Bits(expected)}), " +
            $"got {actual:R} (bits {BitConverter.DoubleToInt64Bits(actual)})");

    private const string SystemJson = """
        {
          "name": "Helios", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0,
                         "raan": 0.0, "argPe": 1.79, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "children": [
                {
                  "name": "Luna", "mu": 4.9048695e12, "radius": 1.7374e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0898,
                             "raan": 2.18, "argPe": 5.55, "meanAnomalyAtEpoch": 2.36, "epoch": 0.0 }
                }
              ]
            }
          ]
        }
        """;

    private static (StarSystem system, SimClock clock, SimulationModeController controller)
        World()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        return (system, clock, controller);
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (c): an event scheduled across a 1e6x warp fires at the
    // exact tick.
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_EventAcross1e6Warp_FiresAtExactTick()
    {
        (_, SimClock clock, SimulationModeController controller) = World();

        const long eventTick = 123_456_789;          // deliberately warp-misaligned
        long firedAtTick = -1;
        controller.Scheduler.Schedule(new SimTime(eventTick), "test",
            () => firedAtTick = clock.TickCount);

        while (clock.TickCount < eventTick + 5_000_000)
            controller.Advance(1_000_000);

        Assert.Equal(eventTick, firedAtTick);        // EXACT, not "within a warp step"
    }

    [Fact]
    public void MultipleEventsInsideOneWarpJump_EachFiresAtItsOwnTick_InOrder()
    {
        (_, SimClock clock, SimulationModeController controller) = World();
        var fired = new List<(string Name, long Tick)>();

        controller.Scheduler.Schedule(new SimTime(300_000), "b", () => fired.Add(("b", clock.TickCount)));
        controller.Scheduler.Schedule(new SimTime(100_000), "a", () => fired.Add(("a", clock.TickCount)));
        controller.Scheduler.Schedule(new SimTime(100_000), "a2", () => fired.Add(("a2", clock.TickCount)));

        controller.Advance(1_000_000);               // one jump spans all three

        Assert.Equal([("a", 100_000L), ("a2", 100_000L), ("b", 300_000L)], fired);
        Assert.Equal(1_000_000L, clock.TickCount);   // full warp still applied
    }

    [Fact]
    public void Scheduler_CancelAndPastGuards()
    {
        (_, SimClock clock, SimulationModeController controller) = World();
        controller.Advance(100);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.Scheduler.Schedule(new SimTime(50), "past", () => { }));

        bool ran = false;
        SimEventHandle handle = controller.Scheduler.Schedule(new SimTime(500), "x", () => ran = true);
        controller.Scheduler.Cancel(handle);
        controller.Advance(1_000);
        Assert.False(ran);
        Assert.True(handle.Cancelled);
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (a): save → load → save is byte-identical, and the loaded
    // world propagates identically.
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_SaveLoadSave_ByteIdentical_TrajectoriesIdentical()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];

        // Nasty doubles on purpose: non-representable a, tiny e, odd tick count.
        var rails = new Vessel("Rails-1", terra, new OrbitalElements(
            6.771e6 + 1.0 / 3.0, 0.0123456789012345, 0.9, 0.3, 0.7, 0.25, 0.0,
            terra.GravitationalParameter));
        var eccentric = new Vessel("Rails-2", terra, new OrbitalElements(
            1.3e8, 0.95, 0.42, 1.0, 2.4, 3.14, 0.0, terra.GravitationalParameter), massKg: 543.21);
        var physics = new Vessel("Phys-1", terra, new OrbitalElements(
            7.0e6, 0.02, 0.1, 0.0, 0.0, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 1234.5678901234567);
        controller.Register(rails);
        controller.Register(eccentric);
        controller.Register(physics);
        controller.SwitchToPhysics(physics);
        physics.ThrustNewtons = 321.0987654321;
        physics.ThrustDirection = new Vec3d(1.0, 2.0, 3.0).Normalized();
        controller.Advance(12_345);                  // integrate a bit; odd tick count
        var bodyController = new BodyStateController(system, clock, controller, 0UL);

        string save1 = SaveGame.Save(system, clock, controller, bodyController);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);

        Assert.Equal(save1, save2);                  // byte-identical (acceptance a)

        // Identical propagation: advance both worlds identically, compare bitwise.
        controller.Advance(50_000);
        loaded.Controller.Advance(50_000);
        Assert.Equal(clock.TickCount, loaded.Clock.TickCount);
        for (int i = 0; i < controller.Vessels.Count; i++)
        {
            Vessel a = controller.Vessels[i];
            Vessel b = loaded.Controller.Vessels[i];
            Assert.Equal(a.Mode, b.Mode);
            Assert.Equal(a.MassKg, b.MassKg);
            Assert.Equal(a.AbsolutePosition(clock.CurrentSeconds),
                         b.AbsolutePosition(loaded.Clock.CurrentSeconds));   // bitwise Vec3d equality
        }
    }

    [Fact]
    public void Save_RoundTripsPhysicsState_Exactly()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        var vessel = new Vessel("P", system["Terra"], new OrbitalElements(
            7.0e6, 0.02, 0.1, 0.0, 0.0, 0.0, 0.0, system["Terra"].GravitationalParameter));
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        controller.Advance(999);

        var bodyController = new BodyStateController(system, clock, controller, 0UL);
        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller, bodyController));
        Vessel restored = loaded.Controller.Vessels[0];
        Assert.Equal(VesselMode.Physics, restored.Mode);
        Assert.Equal(vessel.PhysicsPosition, restored.PhysicsPosition);
        Assert.Equal(vessel.PhysicsVelocity, restored.PhysicsVelocity);
        Assert.Equal(vessel.MassKg, restored.MassKg);
    }

    // ------------------------------------------------------------------
    // ACCEPTANCE (b): predicted post-burn trajectory matches the actually
    // executed impulsive burn to 1e-6 relative.
    // ------------------------------------------------------------------
    [Fact]
    public void Acceptance_ManeuverPrediction_MatchesExecution()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Burner", terra, new OrbitalElements(
            6.771e6, 0.01, 0.9, 0.3, 0.7, 0.25, 0.0, terra.GravitationalParameter));
        controller.Register(vessel);

        var node = new ManeuverNode(new SimTime(150_000), new Vec3d(200.0, 15.0, -40.0));
        IReadOnlyList<TrajectoryPredictor.Leg> predicted =
            ManeuverPlanner.PredictAfterManeuver(terra, vessel.Orbit, node, clock);

        controller.ScheduleManeuver(vessel, node);
        while (clock.TickCount < 400_000)
            controller.Advance(1_000_000);           // full warp across the burn

        // Executed orbit vs predicted first leg, sampled over the next orbit.
        OrbitalElements actual = vessel.Orbit;
        OrbitalElements expected = predicted[0].Elements;
        for (int i = 0; i <= 8; i++)
        {
            double t = clock.ToSeconds(node.Time) + i * expected.Period / 8.0;
            Vec3d pPred = OrbitalMechanics.ToStateVectors(expected, t).Position;
            Vec3d pActual = OrbitalMechanics.ToStateVectors(actual, t).Position;
            Assert.True((pPred - pActual).Length <= 1e-6 * pPred.Length,
                $"t={t}: prediction/execution diverge by {(pPred - pActual).Length} m");
        }
    }

    [Fact]
    public void Acceptance_PredictedSoiEntryTick_MatchesActualHandoffExactly()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("Transfer", terra, new OrbitalElements(
            6.771e6, 0.01, 0.0, 0.0, 0.0, 0.0, 0.0, terra.GravitationalParameter));
        controller.Register(vessel);

        // Aim the apoapsis at Luna's ANALYTIC position half a transfer from now.
        double t0 = clock.CurrentSeconds;
        const double periapsis = 6.671e6;
        double apoapsis = luna.Orbit!.Value.SemiMajorAxis;
        double a = (periapsis + apoapsis) / 2.0;
        double halfPeriod = Math.PI * Math.Sqrt(a * a * a / terra.GravitationalParameter);
        Vec3d lunaFuture = luna.ParentRelativeState(t0 + halfPeriod).Position;
        double targetLongitude = Math.Atan2(-lunaFuture.Z, lunaFuture.X);
        var transfer = new OrbitalElements(
            a, (apoapsis - periapsis) / (apoapsis + periapsis), 0.0, 0.0,
            OrbitalMechanics.Wrap2Pi(targetLongitude - Math.PI), 0.0, t0,
            terra.GravitationalParameter);

        // Predict the entry tick BEFORE touching the vessel.
        SimTime? predictedEntry = TrajectoryPredictor.NextSoiTransition(
            terra, transfer, clock, clock.Now, out CelestialBody? predictedBody);
        Assert.NotNull(predictedEntry);
        Assert.Same(luna, predictedBody);

        controller.SetRailsOrbit(vessel, transfer);
        while (vessel.Parent == terra && clock.TickCount < predictedEntry!.Value.Ticks + 10_000_000)
            controller.Advance(1_000_000);

        Assert.Same(luna, vessel.Parent);
        // The reparent stamped its epoch at the handoff tick; it must be the
        // predicted tick EXACTLY (same predictor schedules the event).
        Assert.Equal(clock.ToSeconds(predictedEntry!.Value), vessel.Orbit.EpochSeconds);
    }

    [Fact]
    public void Predictor_LeoOrbit_HasNoTransition()
    {
        (StarSystem system, SimClock clock, _) = World();
        var elements = new OrbitalElements(
            6.771e6, 0.01, 0.9, 0.3, 0.7, 0.25, 0.0, system["Terra"].GravitationalParameter);
        IReadOnlyList<TrajectoryPredictor.Leg> legs = TrajectoryPredictor.Predict(
            system["Terra"], elements, clock, clock.Now);

        Leg(legs, 0);
        Assert.Single(legs);
        Assert.Equal(TrajectoryTransition.None, legs[0].Transition);

        static void Leg(IReadOnlyList<TrajectoryPredictor.Leg> legs, int i) =>
            Assert.True(legs.Count > i);
    }

    [Fact]
    public void ManeuverFrame_IsRightHandedOrthonormal_AndCircularRadialPointsOutward()
    {
        var state = new OrbitalState(
            new Vec3d(7.0e6, 0.0, 0.0), new Vec3d(0.0, 0.0, -7500.0));   // circular prograde
        (Vec3d p, Vec3d n, Vec3d r) = ManeuverFrame.FromState(state);

        Assert.True(Math.Abs(p.Length - 1.0) < 1e-15);
        Assert.True(Math.Abs(n.Length - 1.0) < 1e-15);
        Assert.True(Math.Abs(r.Length - 1.0) < 1e-12);
        Assert.True(Math.Abs(Vec3d.Dot(p, n)) < 1e-15);
        Assert.True(Math.Abs(Vec3d.Dot(p, r)) < 1e-15);
        // Radial points outward on a circular orbit.
        Assert.True(Vec3d.Dot(r, state.Position.Normalized()) > 0.999);
    }

    [Fact]
    public void BackgroundPropagation_RailsVesselsUnaffectedByPhysicsVessel()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var background = new Vessel("BG", terra, new OrbitalElements(
            8.0e6, 0.1, 0.5, 1.0, 2.0, 0.0, 0.0, terra.GravitationalParameter));
        var active = new Vessel("Active", terra, new OrbitalElements(
            7.0e6, 0.02, 0.1, 0.0, 0.0, 0.0, 0.0, terra.GravitationalParameter));
        controller.Register(background);
        controller.Register(active);
        OrbitalElements bgOrbit = background.Orbit;

        controller.SwitchToPhysics(active);
        active.ThrustNewtons = 1_000.0;
        active.ThrustDirection = Vec3d.UnitX;
        for (int i = 0; i < 10_000; i++)
            controller.Advance(4);

        Assert.Equal(bgOrbit, background.Orbit);     // bit-identical: pure rails
        Assert.Equal(VesselMode.Physics, active.Mode);
        Assert.True(active.MassKg < 1000.0);
    }

    // ------------------------------------------------------------------
    // Task 8 (Phase 13a, addendum A1/§3.8): save v7 — craters, Generation,
    // MasterSeed. BodyStateController is Invariant 7's second chokepoint
    // (Task 5), so every mutation below goes through it, never CelestialBody
    // directly.
    // ------------------------------------------------------------------

    private static (Crater A, Crater B, Crater C) SampleCraters() => (
        new Crater(Vec3d.UnitX, 2.0e5, 3000.0, 500.0),
        // 0.05 rad off +X: arc separation on Terra (radius 6.371e6 m) is
        // 0.05 * 6.371e6 ≈ 3.19e5 m, LESS than the combined radii
        // (2.0e5 + 1.5e5 = 3.5e5 m) — a genuinely overlapping pair, so the
        // order-sensitivity claim below is real. (Fix round 1, finding 1:
        // the previous direction, normalize(0.98, 0.2, 0), was 0.2013 rad
        // off — 1.283e6 m of arc, 3.7x too far apart to overlap at all;
        // CraterProfile.Evaluate was exactly 0.0 at each other's centers.)
        new Crater(new Vec3d(Math.Cos(0.05), Math.Sin(0.05), 0.0).Normalized(),
            1.5e5, 2000.0, 400.0),
        new Crater(Vec3d.UnitZ, 1.0e5, 1000.0, 200.0));

    /// <summary>Builds the exact mutation sequence Generation=5 requires:
    /// three AddCrater calls (one overlapping pair on Terra, one on Luna),
    /// one SetAtmosphere (replacing Terra's — it starts airless), one SetMass
    /// (a small change on leaf-body Luna, which has nothing registered around
    /// it and so trivially clears SetMass's refusal predicate).</summary>
    private static BodyStateController ApplyTask8Mutations(
        StarSystem system, SimClock clock, SimulationModeController controller, ulong masterSeed)
    {
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var bodies = new BodyStateController(system, clock, controller, masterSeed);
        (Crater a, Crater b, Crater c) = SampleCraters();

        bodies.AddCrater(terra, a);
        bodies.AddCrater(terra, b);
        bodies.AddCrater(luna, c);
        // Terra's PhysicsAltitude is frozen at the 2% default (127 420 m, no
        // atmosphere/terrain/sea level authored above) — comfortably above
        // this candidate's 50 000 m top.
        bodies.SetAtmosphere(terra, new AtmosphereModel(1.2, 8000.0, 50_000.0, "N2"));
        bodies.SetMass(luna, luna.GravitationalParameter * 1.0001);
        return bodies;
    }

    [Fact]
    public void SaveV7_RoundTrip_ByteIdentical()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        BodyStateController bodies = ApplyTask8Mutations(
            system, clock, controller, 0xDEADBEEFCAFEF00DUL);
        Assert.Equal(5, bodies.Generation);   // 3 craters + 1 atmosphere + 1 mass change

        string save1 = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);

        Assert.Equal(save1, save2);
        // Raw bytes, not just string equality: the acceptance bar is
        // byte-identical, and UTF-8 is what File.WriteAllText(path, json)
        // (Demo.Phase5's actual save path) would put on disk.
        Assert.Equal(
            System.Text.Encoding.UTF8.GetBytes(save1),
            System.Text.Encoding.UTF8.GetBytes(save2));
    }

    // ------------------------------------------------------------------
    // Whole-branch review item 4: the existing v7 round-trip mutates a LEAF
    // body only (Luna, via ApplyTask8Mutations) — an empty cascade, since
    // Luna has no children of its own to re-derive. This extends coverage
    // to a SetMass on a body WITH children (Terra <- Luna), where the
    // cascade actually re-derives a child's elements and recomputes SOI
    // radii one level deep (PRECISION §44), exercising the save/load path
    // for the non-trivial branch of the cascade Task 8's test never
    // reached.
    // ------------------------------------------------------------------
    [Fact]
    public void SaveV7_RoundTrip_ByteIdentical_ParentMuMutationWithChildren()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        // Small, legal delta: Terra's recomputed SOI only grows (mu up),
        // and Luna's apoapsis stays comfortably inside it either way — the
        // real-world margin is roughly 9.2e8 m of SOI against a 4.05e8 m
        // apoapsis (Task 8's comment makes the same observation for the
        // symmetric Luna-mu-up case).
        double newTerraMu = terra.GravitationalParameter * 1.0001;
        double heliosMu = terra.Parent!.GravitationalParameter;

        bodies.SetMass(terra, newTerraMu);
        Assert.Equal(1, bodies.Generation);

        // Computed AFTER the cascade: Terra's own semi-major axis (around
        // Helios) is untouched by its own mu change, but Luna's is
        // RE-DERIVED from its captured state vector under the new mu
        // (PRECISION §44 step 3) — using the pre-mutation value here would
        // compare against the wrong 'a' and fail for a reason that has
        // nothing to do with the save/load path this test targets.
        double expectedTerraSoi = LaplaceSoiRadius(
            terra.Orbit!.Value.SemiMajorAxis, newTerraMu, heliosMu);
        double expectedLunaSoi = LaplaceSoiRadius(
            luna.Orbit!.Value.SemiMajorAxis, luna.GravitationalParameter, newTerraMu);

        string save1 = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);

        Assert.Equal(save1, save2);
        Assert.Equal(
            System.Text.Encoding.UTF8.GetBytes(save1),
            System.Text.Encoding.UTF8.GetBytes(save2));

        CelestialBody loadedTerra = loaded.System["Terra"];
        CelestialBody loadedLuna = loaded.System["Luna"];

        AssertBitEqual(newTerraMu, loadedTerra.GravitationalParameter, "loaded Terra mu");
        AssertBitEqual(
            newTerraMu, loadedLuna.Orbit!.Value.GravitationalParameter, "loaded Luna orbit mu");

        AssertBitEqual(expectedTerraSoi, loadedTerra.SoiRadius, "loaded Terra SOI vs Laplace");
        AssertBitEqual(expectedLunaSoi, loadedLuna.SoiRadius, "loaded Luna SOI vs Laplace");
    }

    [Fact]
    public void SaveV7_RestoresCraterOrder_GenerationAndSeed()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        (Crater a, Crater b, Crater c) = SampleCraters();
        BodyStateController bodies = ApplyTask8Mutations(
            system, clock, controller, 0xDEADBEEFCAFEF00DUL);

        SaveGame.LoadResult loaded = SaveGame.Load(
            SaveGame.Save(system, clock, controller, bodies));

        CelestialBody loadedTerra = loaded.System["Terra"];
        CelestialBody loadedLuna = loaded.System["Luna"];
        Assert.Equal(2, loadedTerra.Craters.Count);
        Assert.Equal(a, loadedTerra.Craters[0]);      // exact order, bit-exact fields
        Assert.Equal(b, loadedTerra.Craters[1]);
        Assert.Single(loadedLuna.Craters);
        Assert.Equal(c, loadedLuna.Craters[0]);

        Assert.Equal(5, loaded.BodyController.Generation);
        Assert.Equal(0xDEADBEEFCAFEF00DUL, loaded.BodyController.MasterSeed);
    }

    [Fact]
    public void SaveV7_Rejected()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        string json = SaveGame.Save(system, clock, controller, bodies);

        Assert.Contains("\"Version\": 10", json);
        string asV7 = json.Replace("\"Version\": 10", "\"Version\": 7");
        Assert.NotEqual(json, asV7);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(asV7));
        Assert.Equal("Unsupported save version 7.", ex.Message);
    }

    [Fact]
    public void Load_RejectsAnInvalidCrater_LikeAddCraterWould()
    {
        // Fix round 1, finding 2: Load consumes arbitrary JSON, not
        // necessarily Save's own output (same precedent as the thruster
        // re-validation Load already performs, adversarial review finding
        // 6) — a zero-direction/zero-radius crater must be refused on load,
        // not applied silently. Left unchecked, CraterProfile.Evaluate
        // divides by a zero RadiusMeters (0/0 = NaN) and SurfaceRadiusAt
        // returns NaN for every direction on the body — a hand-edited save
        // poisoning terrain/touchdown with no exception anywhere.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        string json = SaveGame.Save(system, clock, controller, bodies);
        Assert.Contains("\"Craters\": null", json);

        string corrupted = json.Replace("\"Craters\": null",
            "\"Craters\": [ { \"Direction\": { \"X\": 0.0, \"Y\": 0.0, \"Z\": 0.0 }, " +
            "\"Radius\": 0.0, \"Depth\": 0.0, \"RimHeight\": 0.0 } ]");
        Assert.Contains("\"Radius\": 0.0", corrupted);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("crater[0]", ex.Message);
    }

    [Fact]
    public void Load_RejectsAnOverDeepCrater_LikeAddCraterWould_B4()
    {
        // The SAME shared predicate (CraterValidation.FirstViolation) that
        // guards AddCrater guards load too (13b hygiene, addendum B4) — a
        // depth at or beyond the body's own radius must be refused on load,
        // not applied silently.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        string json = SaveGame.Save(system, clock, controller, bodies);
        Assert.Contains("\"Craters\": null", json);

        // Same blind global replace as Load_RejectsAnInvalidCrater_LikeAdd
        // CraterWould above: EVERY body's null Craters becomes this one
        // crater. Root ("Helios", radius 6.96e8 m) is legal against it (a
        // depth of Terra's radius clears Helios' own much larger one), so
        // ApplyCraters accepts Root's copy harmlessly and recurses into
        // Terra next — where depth == Terra.Radius trips the new B4 bound.
        string corrupted = json.Replace("\"Craters\": null",
            "\"Craters\": [ { \"Direction\": { \"X\": 1.0, \"Y\": 0.0, \"Z\": 0.0 }, " +
            $"\"Radius\": 1000.0, \"Depth\": {terra.Radius:R}, \"RimHeight\": 100.0 }} ]");

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("Terra", ex.Message);
        Assert.Contains("crater[0]", ex.Message);
        Assert.Contains("depth", ex.Message);
    }

    // ------------------------------------------------------------------
    // 13b hygiene (addendum B6): SaveGame.Save refuses a BodyStateController
    // built over a DIFFERENT StarSystem than the one being saved.
    // ------------------------------------------------------------------
    [Fact]
    public void Save_RefusesSystemControllerMismatch_ButMatchedPairSavesFine()
    {
        (StarSystem systemA, SimClock clockA, SimulationModeController controllerA) = World();
        var bodiesA = new BodyStateController(systemA, clockA, controllerA, 0UL);
        (StarSystem systemB, SimClock clockB, SimulationModeController controllerB) = World();

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => SaveGame.Save(systemB, clockB, controllerB, bodiesA));
        Assert.Contains("bodyController", ex.Message);
        Assert.Equal("bodyController", ex.ParamName);

        // The matched pair still saves fine — the guard refuses a genuine
        // mismatch, not every call.
        string json = SaveGame.Save(systemA, clockA, controllerA, bodiesA);
        Assert.NotNull(SaveGame.Load(json));
    }

    // ------------------------------------------------------------------
    // 13b hygiene (addendum B6): the ledgered 13a finding, extended into a
    // pin. A PHYSICS vessel's display Orbit used to keep whatever mu was
    // frozen at mode entry until the NEXT save/load silently rewrote it —
    // OrbitDto.ToElements always applies the parent's CURRENT mu, so a
    // reload moved the displayed Period by ~9% with no real state change.
    // This pins BOTH halves: the live refresh is immediate (no reload
    // needed — MuCascadeTests.SetMass_PhysicsVessel_DisplayOrbitRefreshes_
    // ToNewMu pins that half directly), and a save/load round trip no
    // longer moves the Period AGAIN on top of it.
    // ------------------------------------------------------------------
    [Fact]
    public void SetMass_PhysicsVessel_DisplayOrbitPeriod_DoesNotJumpAcrossSaveLoad()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        var elements = new OrbitalElements(
            1.0e7, 0.1, 0.2, 0.3, 0.4, 0.0, clock.CurrentSeconds, terra.GravitationalParameter);
        var vessel = new Vessel("Orbiter", terra, elements);
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        Assert.Equal(VesselMode.Physics, vessel.Mode);

        // Small, legal delta — same fixture as
        // SaveV7_RoundTrip_ByteIdentical_ParentMuMutationWithChildren.
        double newTerraMu = terra.GravitationalParameter * 1.0001;
        bodies.SetMass(terra, newTerraMu);
        AssertBitEqual(newTerraMu, vessel.Orbit.GravitationalParameter, "live Orbiter orbit mu");
        double periodAfterMutation = vessel.Orbit.Period;

        string save1 = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        Vessel loadedVessel = loaded.Controller.Vessels[0];

        Assert.Equal(VesselMode.Physics, loadedVessel.Mode);
        AssertBitEqual(newTerraMu, loadedVessel.Orbit.GravitationalParameter, "loaded Orbiter orbit mu");
        // The pin: reload must not move the Period AGAIN. Before this fix,
        // the live Orbit kept the OLD mu until Load's OrbitDto.ToElements
        // forced the CURRENT one onto the SAME (a, e, i, ...) — a jump with
        // no real state change. Now the live value already carries mu', so
        // there is nothing left for reload to silently rewrite.
        AssertBitEqual(periodAfterMutation, loadedVessel.Orbit.Period, "Orbiter orbit Period");

        // Byte-identical round trip still holds (Task 8's own pin) with a
        // PHYSICS vessel's display orbit in the mix.
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(save1, save2);
    }

    // ------------------------------------------------------------------
    // Task 12 (Phase 13b, B1, pins m/n): save v8 — explicit debris
    // persistence. Debris fields are rebuilt strictly through
    // DebrisField's/DebrisParticle's own restore-only constructors (B7),
    // never through BodyStateController's public spawn API — reached here
    // by reflection (house pattern, no InternalsVisibleTo) exactly like
    // DebrisCollisionTests/DebrisAblationTests.
    // ------------------------------------------------------------------

    [Fact]
    public void SaveV8_NoDebrisFields_SerializesNull_AndRoundTrips()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        string json = SaveGame.Save(system, clock, controller, bodies);
        Assert.Contains("\"DebrisFields\": null", json);

        SaveGame.LoadResult loaded = SaveGame.Load(json);
        Assert.Empty(loaded.BodyController.DebrisFields);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(json, save2);
    }

    [Fact]
    public void SaveV8_DebrisField_RoundTrip_ByteIdentical_MixedRailsAndPhysicsParticles()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(
            terra, 0xABCD1234UL, 3, 300.0, 1.0e7, 2.0e7, 0.2, 1.0, 1.0));
        bodies.Commit(tx);
        DebrisField field = bodies.DebrisFields[0];

        // Promote the middle particle to PHYSICS so this save carries BOTH
        // representations at once — every double here is deliberately
        // non-representable/odd, mirroring Acceptance_SaveLoadSave's own
        // "nasty doubles on purpose" discipline.
        PromoteDebrisParticle(field, field.Particles[1], new OrbitalState(
            new Vec3d(1.23456789e7 + 1.0 / 3.0, -2.3e6, 4.5e5),
            new Vec3d(1234.56789, -678.90123, 12.345)));

        string save1 = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(save1, save2);

        Assert.Single(loaded.BodyController.DebrisFields);
        DebrisField loadedField = loaded.BodyController.DebrisFields[0];
        Assert.Equal(field.Particles.Count, loadedField.Particles.Count);
        for (int i = 0; i < field.Particles.Count; i++)
            AssertParticlesBitIdentical(field.Particles[i], loadedField.Particles[i]);

        AssertBitEqual(field.MinRadius, loadedField.MinRadius, "MinRadius");
        AssertBitEqual(field.MaxRadius, loadedField.MaxRadius, "MaxRadius");
        AssertBitEqual(field.MaxInclination, loadedField.MaxInclination, "MaxInclination");
    }

    /// <summary>Every particle in the field is PHYSICS (none RAILS) — the
    /// opposite extreme from the all-RAILS case every other round-trip test
    /// here exercises, and the one where <see cref="OrbitDto"/> never
    /// appears in the serialized field at all.</summary>
    [Fact]
    public void SaveV8_DebrisField_RoundTrip_ByteIdentical_EveryParticlePhysics()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(
            terra, 0x77EE99UL, 2, 200.0, 1.0e7, 2.0e7, 0.2, 1.0, 1.0));
        bodies.Commit(tx);
        DebrisField field = bodies.DebrisFields[0];

        PromoteDebrisParticle(field, field.Particles[0], new OrbitalState(
            new Vec3d(1.1e7, 2.2e6, -3.3e5), new Vec3d(-1000.0, 2000.5, 300.25)));
        PromoteDebrisParticle(field, field.Particles[1], new OrbitalState(
            new Vec3d(-4.4e6, 5.5e6, 6.6e5), new Vec3d(500.5, -750.75, 100.0)));
        Assert.All(field.Particles, p => Assert.Equal(DebrisMode.Physics, p.Mode));

        string save1 = SaveGame.Save(system, clock, controller, bodies);
        Assert.DoesNotContain("\"Mode\": \"Rails\"", save1);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(save1, save2);

        DebrisField loadedField = loaded.BodyController.DebrisFields[0];
        Assert.Equal(2, loadedField.Particles.Count);
        for (int i = 0; i < field.Particles.Count; i++)
            AssertParticlesBitIdentical(field.Particles[i], loadedField.Particles[i]);
    }

    // ---- carry 1 (Task 4 carry): _nextDebrisFieldId restore seam ----------

    [Fact]
    public void SaveV8_RestoresNextDebrisFieldId_PostLoadSpawnNeverCollidesWithSavedIds()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        BodyTransaction tx0 = bodies.BeginTransaction();
        tx0.SpawnDebris(new DebrisFieldSpec(terra, 1UL, 4, 400.0, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx0);
        BodyTransaction tx1 = bodies.BeginTransaction();
        tx1.SpawnDebris(new DebrisFieldSpec(terra, 2UL, 4, 400.0, 2.5e7, 3.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx1);
        Assert.Equal(2, bodies.DebrisFields.Count);
        int maxSavedId = Math.Max(bodies.DebrisFields[0].Id, bodies.DebrisFields[1].Id);

        SaveGame.LoadResult loaded = SaveGame.Load(
            SaveGame.Save(system, clock, controller, bodies));

        BodyTransaction tx2 = loaded.BodyController.BeginTransaction();
        tx2.SpawnDebris(new DebrisFieldSpec(
            loaded.System["Terra"], 3UL, 1, 10.0, 4.0e7, 5.0e7, 0.1, 1.0, 1.0));
        loaded.BodyController.Commit(tx2);

        DebrisField newField = loaded.BodyController.DebrisFields[^1];
        Assert.True(newField.Id > maxSavedId,
            $"new field id {newField.Id} collided with or reused a saved id " +
            $"(max saved {maxSavedId}).");
    }

    /// <summary>
    /// The scenario that PROVES an explicit saved counter is necessary, not
    /// merely convenient: field 1 (higher id) is spawned AFTER field 0
    /// (lower id) but is fully culled to zero and removed BEFORE the save —
    /// so <c>max(saved field ids) + 1</c> would derive 1 (from the surviving
    /// field 0's id 0), colliding with the id field 1's own spawn already
    /// used and retired. An explicit saved counter lands on 2 instead.
    /// </summary>
    [Fact]
    public void SaveV8_NextDebrisFieldId_SurvivesAFieldFullyCulledBeforeSave()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        // Field 0 (id 0): 2048 "heavy" particles (mass 1000 each) — fills
        // MaxDebrisParticles exactly.
        BodyTransaction tx0 = bodies.BeginTransaction();
        tx0.SpawnDebris(new DebrisFieldSpec(
            terra, 1UL, 2048, 1000.0 * 2048, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx0);
        Assert.Single(bodies.DebrisFields);
        Assert.Equal(0, bodies.DebrisFields[0].Id);
        Assert.Equal(2048, bodies.DebrisFields[0].Particles.Count);

        // Field 1 (id 1): 50 "light" particles (mass 1.0 each) — pushes the
        // system-wide total 50 over the cap. Cull removes the 50
        // LOWEST-MASS particles, which are exactly field 1's (every one
        // lighter than field 0's), so field 1 is culled to zero and removed
        // entirely — but its id was still genuinely assigned and used.
        BodyTransaction tx1 = bodies.BeginTransaction();
        tx1.SpawnDebris(new DebrisFieldSpec(terra, 2UL, 50, 50.0, 3.0e7, 4.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx1);
        Assert.Single(bodies.DebrisFields);              // field 1 fully culled away
        Assert.Equal(0, bodies.DebrisFields[0].Id);       // only field 0 remains
        Assert.Equal(2048, bodies.DebrisFields[0].Particles.Count);

        SaveGame.LoadResult loaded = SaveGame.Load(
            SaveGame.Save(system, clock, controller, bodies));
        Assert.Single(loaded.BodyController.DebrisFields);
        Assert.Equal(0, loaded.BodyController.DebrisFields[0].Id);

        // Mass 5000 (> field 0's 1000/particle): the system is already AT
        // the cap (2048), so this spawn pushes it to 2049 and triggers one
        // more cull — a HEAVIER new particle survives it (one of field 0's
        // is removed instead), so the new field is not itself emptied back
        // out before this test ever gets to read its id.
        BodyTransaction tx2 = loaded.BodyController.BeginTransaction();
        tx2.SpawnDebris(new DebrisFieldSpec(
            loaded.System["Terra"], 3UL, 1, 5000.0, 5.0e7, 6.0e7, 0.1, 1.0, 1.0));
        loaded.BodyController.Commit(tx2);

        DebrisField newField = loaded.BodyController.DebrisFields[^1];
        Assert.Equal(2, newField.Id);   // NOT 1 — the hole max(saved)+1 would fall into
        Assert.Single(newField.Particles);
    }

    // ---- carry 3 (Task 11 carry): forced-entry re-arm on load --------------

    [Fact]
    public void SaveV8_ForcedEntry_RearmsAtIdenticalTick_AndPromotesAtSameTickInBothWorlds()
    {
        const string airlessJson = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
              "children": [
                { "name": "P", "mu": 1.0e14, "radius": 5.0e5,
                  "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } }
              ] }
            """;
        StarSystem system = StarSystem.LoadFromJson(airlessJson);
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        CelestialBody p = system["P"];

        // Band entirely BELOW P's DebrisPhysicsFloor (== P.Radius, airless):
        // both draws (periapsis and apoapsis) land under 5.0e5 m, so the
        // one particle is armed regardless of the seed's draw.
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(p, 99UL, 1, 500.0, 4.0e5, 4.9e5, 0.2, 1.0, 1.0));
        bodies.Commit(tx);

        Assert.Equal(1, controller.Scheduler.PendingCount);
        SimTime livePredictedTick = controller.Scheduler.NextEventTime!.Value;

        string save = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save);

        // Pin: the re-derivation is a pure function of elements + body, so
        // it lands on the IDENTICAL tick — no drift permitted.
        Assert.Equal(1, loaded.Controller.Scheduler.PendingCount);
        Assert.Equal(
            livePredictedTick.Ticks, loaded.Controller.Scheduler.NextEventTime!.Value.Ticks);

        DebrisParticle liveParticle = bodies.DebrisFields[0].Particles[0];
        DebrisParticle loadedParticle = loaded.BodyController.DebrisFields[0].Particles[0];
        Assert.Equal(DebrisMode.Rails, liveParticle.Mode);
        Assert.Equal(DebrisMode.Rails, loadedParticle.Mode);

        // Warp both worlds across the armed tick and confirm both promote at
        // the SAME tick — not merely "eventually".
        long targetTick = livePredictedTick.Ticks + 1000;
        while (clock.TickCount < targetTick)
            controller.Advance(1_000_000);
        while (loaded.Clock.TickCount < targetTick)
            loaded.Controller.Advance(1_000_000);

        Assert.Equal(DebrisMode.Physics, liveParticle.Mode);
        Assert.Equal(DebrisMode.Physics, loadedParticle.Mode);
    }

    /// <summary>
    /// Review fix round 1, Important finding 2: carry 3's VESSEL-side half —
    /// a RAILS vessel's own debris-band-crossing prediction
    /// (<c>RescheduleDebrisCrossing</c>, armed through
    /// <see cref="SimulationModeController.Register"/>) — had no test with
    /// BOTH a rails vessel and a debris field in the same save; the forced-
    /// entry test above has zero vessels, and the consumption tests use a
    /// PHYSICS vessel (<c>RescheduleDebrisCrossing</c> early-returns for
    /// anything not <see cref="VesselMode.Rails"/>). A rails vessel's band
    /// crossing is a STATIC fact about a fixed conic (see that method's own
    /// remarks) unless the conic is hyperbolic, so this uses a hyperbolic
    /// flyby — the one shape that genuinely arms a future crossing — mirroring
    /// <c>DebrisWarpRuleTests</c>' own fixture.
    /// </summary>
    [Fact]
    public void SaveV8_RailsVesselDebrisBandCrossing_RearmsAtIdenticalTick_LiveVsReloaded()
    {
        const string json = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
              "children": [
                { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
                  "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                             "meanAnomalyAtEpoch": 0, "epoch": 0 } }
              ] }
            """;
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        CelestialBody p = system["P"];

        // Every draw lands in [2.0e6, 3.0e6) regardless of seed (the hard
        // MinPeriapsis/MaxApoapsis bounds), so the band midpoint is a safe,
        // seed-independent periapsis to aim the flyby at.
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(p, 6UL, 1, 100.0, 2.0e6, 3.0e6, 0.3, 1.0, 1.0));
        bodies.Commit(tx);
        DebrisField field = bodies.DebrisFields[0];
        double periapsis = (field.MinRadius + field.MaxRadius) / 2.0;   // inside the band

        // Hyperbolic, approaching from far away (negative mean anomaly =
        // before periapsis) — the one conic shape whose band crossing is a
        // real future event rather than a permanent fact about a fixed orbit.
        const double eccentricity = 1.2;
        var orbit = new OrbitalElements(
            periapsis / (1.0 - eccentricity), eccentricity, 0.0, 0.0, 0.0, -0.3, 0.0,
            p.GravitationalParameter);
        var vessel = new Vessel("Flyby", p, orbit, massKg: 500.0);
        controller.Register(vessel);

        Assert.NotNull(controller.Scheduler.NextEventTime);
        SimTime livePredicted = controller.Scheduler.NextEventTime!.Value;

        string save = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save);

        // The pin: a rails vessel's OWN band-crossing prediction survives
        // save/load at the IDENTICAL tick — not merely the per-particle
        // forced-entry prediction the test above already covers.
        Assert.NotNull(loaded.Controller.Scheduler.NextEventTime);
        Assert.Equal(
            livePredicted.Ticks, loaded.Controller.Scheduler.NextEventTime!.Value.Ticks);
    }

    // ---- carry 2 (Task 10 carry): consumed particle absent from save -------

    private const string InterceptSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e14, "radius": 5.0e5,
              "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    // The same 12 km/s intercept shape as DebrisCollisionTests (that file's
    // own world setup): closest approach at 6.5 substeps in, a hit at tick 7.
    private const double InterceptDt = 0.02;
    private static readonly Vec3d InterceptRelativeVelocity = new(-12000.0, -1200.0, 600.0);

    [Fact]
    public void SaveV8_ConsumedParticle_AbsentFromField_LoadReproducesReducedPopulationBitIdentically()
    {
        StarSystem system = StarSystem.LoadFromJson(InterceptSystemJson);
        var clock = new SimClock(InterceptDt);
        var vessels = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, vessels, 0UL);
        CelestialBody parent = system["P"];

        var vessel = new Vessel("V", parent, Circular(parent, 1.0e6), massKg: 2500.0);
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);
        vessel.DragArea = 12.0;

        DebrisParticle hitParticle = NewDebrisParticle(
            0, parent, Circular(parent, 1.0e6), massKg: 12.0, radiusMeters: 0.5, dragArea: 0.0);
        DebrisParticle safeParticle = NewDebrisParticle(
            1, parent,
            new OrbitalElements(5.0e7, 0.2, 0.3, 0.5, 0.7, 1.0, 0.0, parent.GravitationalParameter),
            massKg: 30.0, radiusMeters: 2.0, dragArea: 1.5);
        DebrisField field = InjectDebrisField(bodies, 0, parent, [hitParticle, safeParticle]);

        Vec3d relativeDisplacement = -InterceptRelativeVelocity * InterceptDt;
        Vec3d perpendicular = new(0.0, 0.4, 0.8);
        Vec3d startSeparation = relativeDisplacement * -6.5 + perpendicular;
        PromoteDebrisParticle(field, hitParticle, new OrbitalState(
            vessel.PhysicsPosition - startSeparation,
            vessel.PhysicsVelocity + InterceptRelativeVelocity));

        var impacts = new List<DebrisImpactEventArgs>();
        vessels.DebrisImpact += impacts.Add;
        for (int tick = 1; tick <= 7; tick++)
            vessels.Advance(1);

        Assert.Single(impacts);
        Assert.True(hitParticle.Consumed);
        Assert.Single(field.Particles);
        Assert.Same(safeParticle, field.Particles[0]);

        string save = SaveGame.Save(system, clock, vessels, bodies);

        // The particle id is absent from the SERIALIZED field, not merely
        // from the live object graph.
        JsonNode root = JsonNode.Parse(save) ?? throw new InvalidOperationException("bad json");
        JsonArray particlesJson = root["DebrisFields"]![0]!["Particles"]!.AsArray();
        Assert.Single(particlesJson);
        Assert.Equal(1, particlesJson[0]!["Id"]!.GetValue<int>());

        SaveGame.LoadResult loaded = SaveGame.Load(save);
        Assert.Single(loaded.BodyController.DebrisFields);
        DebrisField loadedField = loaded.BodyController.DebrisFields[0];
        Assert.Single(loadedField.Particles);
        AssertParticlesBitIdentical(safeParticle, loadedField.Particles[0]);
    }

    /// <summary>
    /// A field emptied by CONSUMPTION, not cap culling, is a different edge
    /// case: <see cref="BodyStateController.CullDebrisToCapInternal"/> drops
    /// an emptied field from its own registry, but
    /// <see cref="SimulationModeController"/> can never do the same —
    /// it only ever sees the field object through
    /// <see cref="DebrisField.RemoveConsumedInternal"/>, never
    /// <see cref="BodyStateController"/>'s own list — so a field whose SOLE
    /// particle is consumed by a vessel hit survives, as a zero-particle
    /// husk, in <see cref="BodyStateController.DebrisFields"/>. The save
    /// format has to round-trip that shape too: an empty
    /// <c>Particles</c> array, not a dropped field.
    /// </summary>
    [Fact]
    public void SaveV8_FieldEmptiedByConsumption_RoundTripsAsAZeroParticleField()
    {
        StarSystem system = StarSystem.LoadFromJson(InterceptSystemJson);
        var clock = new SimClock(InterceptDt);
        var vessels = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, vessels, 0UL);
        CelestialBody parent = system["P"];

        var vessel = new Vessel("V", parent, Circular(parent, 1.0e6), massKg: 2500.0);
        vessels.Register(vessel);
        vessels.SwitchToPhysics(vessel);
        vessel.DragArea = 12.0;

        DebrisParticle hitParticle = NewDebrisParticle(
            0, parent, Circular(parent, 1.0e6), massKg: 12.0, radiusMeters: 0.5, dragArea: 0.0);
        DebrisField field = InjectDebrisField(bodies, 0, parent, [hitParticle]);

        Vec3d relativeDisplacement = -InterceptRelativeVelocity * InterceptDt;
        Vec3d perpendicular = new(0.0, 0.4, 0.8);
        Vec3d startSeparation = relativeDisplacement * -6.5 + perpendicular;
        PromoteDebrisParticle(field, hitParticle, new OrbitalState(
            vessel.PhysicsPosition - startSeparation,
            vessel.PhysicsVelocity + InterceptRelativeVelocity));

        var impacts = new List<DebrisImpactEventArgs>();
        vessels.DebrisImpact += impacts.Add;
        for (int tick = 1; tick <= 7; tick++)
            vessels.Advance(1);

        Assert.Single(impacts);
        // The husk: the field survives, empty, in the registry — NOT culled
        // away (that path is CullDebrisToCapInternal's alone).
        Assert.Single(bodies.DebrisFields);
        Assert.Empty(bodies.DebrisFields[0].Particles);

        string save1 = SaveGame.Save(system, clock, vessels, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(save1, save2);

        Assert.Single(loaded.BodyController.DebrisFields);
        Assert.Empty(loaded.BodyController.DebrisFields[0].Particles);
        Assert.Equal(0, loaded.BodyController.DebrisFields[0].Id);
    }

    // ---- pins (m) and (n) ---------------------------------------------------

    [Fact]
    public void Acceptance_M_ByteIdentical_2048ParticleFieldPlusCratersPlusCommittedTransactionRemovingLuna()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var bodies = new BodyStateController(system, clock, controller, 0xC0FFEEUL);

        (Crater a, Crater b, _) = SampleCraters();
        bodies.AddCrater(terra, a);
        bodies.AddCrater(terra, b);

        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(
            terra, 0x1234ABCDUL, 2048, 2048.0 * 750.0, 1.0e7, 3.0e7, 0.4, 1.0, 1.0));
        tx.RemoveBody(luna);
        bodies.Commit(tx);

        Assert.Single(bodies.DebrisFields);
        Assert.Equal(2048, bodies.DebrisFields[0].Particles.Count);   // cap hit exactly

        string save1 = SaveGame.Save(system, clock, controller, bodies);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(
            loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);

        Assert.Equal(save1, save2);
        Assert.Equal(
            System.Text.Encoding.UTF8.GetBytes(save1),
            System.Text.Encoding.UTF8.GetBytes(save2));

        Assert.Throws<KeyNotFoundException>(() => loaded.System["Luna"]);
        Assert.Equal(2, loaded.System["Terra"].Craters.Count);
        Assert.Single(loaded.BodyController.DebrisFields);
        Assert.Equal(2048, loaded.BodyController.DebrisFields[0].Particles.Count);
    }

    [Fact]
    public void Acceptance_N_SameSeedSpawn_SaveLoad_BitIdenticalParticlePopulations()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(
            terra, 0x9E3779B97F4A7C15UL, 500, 500.0 * 137.0, 8.0e6, 4.0e7, 0.6, 1.0, 1.0));
        bodies.Commit(tx);

        SaveGame.LoadResult loaded = SaveGame.Load(
            SaveGame.Save(system, clock, controller, bodies));

        Assert.Equal(bodies.DebrisFields.Count, loaded.BodyController.DebrisFields.Count);
        for (int fi = 0; fi < bodies.DebrisFields.Count; fi++)
        {
            DebrisField live = bodies.DebrisFields[fi];
            DebrisField reloaded = loaded.BodyController.DebrisFields[fi];
            Assert.Equal(live.Id, reloaded.Id);
            Assert.Equal(live.Particles.Count, reloaded.Particles.Count);
            for (int pi = 0; pi < live.Particles.Count; pi++)
                AssertParticlesBitIdentical(live.Particles[pi], reloaded.Particles[pi]);
            AssertBitEqual(live.MinRadius, reloaded.MinRadius, $"field[{fi}].MinRadius");
            AssertBitEqual(live.MaxRadius, reloaded.MaxRadius, $"field[{fi}].MaxRadius");
            AssertBitEqual(live.MaxInclination, reloaded.MaxInclination, $"field[{fi}].MaxInclination");
        }
    }

    // ---- hand-corrupted saves: load must reject as loudly as AddCrater ----

    [Fact]
    public void Load_RejectsAHandCorruptedNaNMassParticle()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(terra, 5UL, 1, 500.0, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx);

        string json = SaveGame.Save(system, clock, controller, bodies);
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        root["DebrisFields"]![0]!["Particles"]![0]!["MassKg"] = "NaN";
        string corrupted = root.ToJsonString();
        Assert.NotEqual(json, corrupted);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("MassKg", ex.Message);
    }

    [Fact]
    public void Load_RejectsADebrisFieldParentedToABodyThatDoesNotExist()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(terra, 6UL, 1, 500.0, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx);

        string json = SaveGame.Save(system, clock, controller, bodies);
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        root["DebrisFields"]![0]!["Parent"] = "Ceres";
        root["DebrisFields"]![0]!["Particles"]![0]!["Parent"] = "Ceres";
        string corrupted = root.ToJsonString();
        Assert.NotEqual(json, corrupted);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("Ceres", ex.Message);
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public void Load_RejectsAParticleWhoseParentDiffersFromItsField()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(terra, 7UL, 1, 500.0, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx);

        string json = SaveGame.Save(system, clock, controller, bodies);
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        // The field's own Parent is left "Terra"; only the particle's is
        // corrupted, to a body that genuinely exists (Luna) — isolating the
        // mismatch check from the separate "does not exist" one above.
        root["DebrisFields"]![0]!["Particles"]![0]!["Parent"] = "Luna";
        string corrupted = root.ToJsonString();
        Assert.NotEqual(json, corrupted);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("does not match", ex.Message);
    }

    [Fact]
    public void Load_RejectsARailsParticleThatAlsoCarriesPhysicsStateVectors()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(terra, 8UL, 1, 500.0, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx);

        string json = SaveGame.Save(system, clock, controller, bodies);
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        JsonObject particle = root["DebrisFields"]![0]!["Particles"]![0]!.AsObject();
        Assert.Null(particle["Position"]);   // RAILS: genuinely null before corruption
        particle["Position"] = new JsonObject { ["X"] = 1.0, ["Y"] = 2.0, ["Z"] = 3.0 };
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("exactly one representation", ex.Message);
    }

    /// <summary>A one-particle, PHYSICS-mode save — the fixture the three
    /// PHYSICS-side rejection tests below all corrupt.</summary>
    private static string PhysicsParticleSaveJson()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(terra, 9UL, 1, 500.0, 1.0e7, 2.0e7, 0.1, 1.0, 1.0));
        bodies.Commit(tx);
        PromoteDebrisParticle(bodies.DebrisFields[0], bodies.DebrisFields[0].Particles[0],
            new OrbitalState(new Vec3d(1.5e7, 0.0, 0.0), new Vec3d(0.0, 3000.0, 0.0)));
        return SaveGame.Save(system, clock, controller, bodies);
    }

    [Fact]
    public void Load_RejectsAPhysicsParticleThatAlsoCarriesOrbitElements()
    {
        JsonNode root = JsonNode.Parse(PhysicsParticleSaveJson())
            ?? throw new InvalidOperationException("bad json");
        JsonObject particle = root["DebrisFields"]![0]!["Particles"]![0]!.AsObject();
        Assert.Null(particle["Orbit"]);   // PHYSICS: genuinely null before corruption
        particle["Orbit"] = new JsonObject
        {
            ["A"] = 1.5e7, ["E"] = 0.0, ["I"] = 0.0, ["Raan"] = 0.0,
            ["ArgPe"] = 0.0, ["MeanAnomalyAtEpoch"] = 0.0, ["Epoch"] = 0.0,
        };
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("exactly one representation", ex.Message);
    }

    [Fact]
    public void Load_RejectsAPhysicsParticleMissingAStateVector()
    {
        JsonNode root = JsonNode.Parse(PhysicsParticleSaveJson())
            ?? throw new InvalidOperationException("bad json");
        JsonObject particle = root["DebrisFields"]![0]!["Particles"]![0]!.AsObject();
        Assert.NotNull(particle["Velocity"]);   // PHYSICS: genuinely present before corruption
        particle["Velocity"] = null;
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("lacks a full state", ex.Message);
    }

    [Fact]
    public void Load_RejectsAnUnrecognizedDebrisMode()
    {
        JsonNode root = JsonNode.Parse(PhysicsParticleSaveJson())
            ?? throw new InvalidOperationException("bad json");
        JsonObject particle = root["DebrisFields"]![0]!["Particles"]![0]!.AsObject();
        particle["Mode"] = "Landed";   // not a DebrisMode value at all
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("unrecognized Mode", ex.Message);
        Assert.Contains("Landed", ex.Message);
    }

    // ------------------------------------------------------------------
    // Whole-branch review, finding B: two invariants EVERY other debris
    // entry path enforces were missing on load.
    //
    // (1) Band coverage. DebrisField's own remarks call a band that is too
    //     narrow "unsafe, not merely loose" — the broadphase would silently
    //     reject a field a vessel is actually inside, and the warp clamp
    //     would never engage. Live, the band is a proven superset of every
    //     particle's radial interval (computed as the exact hull at spawn,
    //     widened by AbsorbIntoBand on every orbit rewrite); a hand-narrowed
    //     save walked straight past that.
    // (2) The system-wide MaxDebrisParticles cap, enforced on every spawn by
    //     CullDebrisToCapInternal and by nothing at all on load.
    //
    // Both are REFUSED, not silently repaired: loud refusal is this file's
    // precedent (craters and thrusters are re-validated on load for exactly
    // this reason), and culling or widening on load would make a reload
    // change the world it claims to restore.
    // ------------------------------------------------------------------

    /// <summary>A seeded 64-particle spawn — the honest fixture the band
    /// rejections below narrow by hand. Returns the save text and the LIVE
    /// field, so a test can shave the saved band relative to the real
    /// edges.</summary>
    private static (string Json, DebrisField Field) SpawnedDebrisFieldSaveJson()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(
            terra, 0xBADBA11DUL, 64, 64.0 * 250.0, 1.0e7, 3.0e7, 0.5, 1.0, 1.0));
        bodies.Commit(tx);
        return (SaveGame.Save(system, clock, controller, bodies), bodies.DebrisFields[0]);
    }

    [Fact]
    public void Load_RejectsADebrisBandNarrowerThanItsParticlesApoapses()
    {
        (string json, DebrisField field) = SpawnedDebrisFieldSaveJson();
        Assert.NotNull(SaveGame.Load(json));         // the honest band loads fine

        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        // Halfway between the two edges: still finite and >= MinRadius, so
        // the pre-existing ordering check passes and the NEW coverage check
        // is what fires — but below the apoapsis of the particle that set
        // the outer edge in the first place.
        root["DebrisFields"]![0]!["MaxRadius"] =
            field.MinRadius + ((field.MaxRadius - field.MinRadius) * 0.5);
        string corrupted = root.ToJsonString();
        Assert.NotEqual(json, corrupted);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("MaxRadius", ex.Message);
        Assert.Contains("apoapsis", ex.Message);
    }

    [Fact]
    public void Load_RejectsADebrisBandNarrowerThanItsParticlesPeriapses()
    {
        (string json, DebrisField field) = SpawnedDebrisFieldSaveJson();

        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        root["DebrisFields"]![0]!["MinRadius"] =
            field.MinRadius + ((field.MaxRadius - field.MinRadius) * 0.5);
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("MinRadius", ex.Message);
        Assert.Contains("periapsis", ex.Message);
    }

    [Fact]
    public void Load_RejectsADebrisBandInclinationNarrowerThanItsParticles()
    {
        // The live band widens on inclination too (AbsorbIntoBand), "even
        // though 13b's broadphase does not read it: a band that is a superset
        // in two of three components is not a superset" — so load checks the
        // same three.
        (string json, DebrisField field) = SpawnedDebrisFieldSaveJson();
        Assert.True(field.MaxInclination > 0.0);

        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        root["DebrisFields"]![0]!["MaxInclination"] = 0.0;   // still inside [0, pi]
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("MaxInclination", ex.Message);
        Assert.Contains("inclination", ex.Message);
    }

    [Fact]
    public void Load_RejectsASaveOverTheSystemWideDebrisCap()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        BodyTransaction tx = bodies.BeginTransaction();
        tx.SpawnDebris(new DebrisFieldSpec(
            terra, 0x5EEDUL, BodyStateController.MaxDebrisParticles,
            BodyStateController.MaxDebrisParticles * 750.0, 1.0e7, 3.0e7, 0.4, 1.0, 1.0));
        bodies.Commit(tx);
        Assert.Equal(BodyStateController.MaxDebrisParticles,
            bodies.DebrisFields[0].Particles.Count);

        string json = SaveGame.Save(system, clock, controller, bodies);
        Assert.NotNull(SaveGame.Load(json));         // exactly at the cap: accepted

        // One particle over, built by cloning the legitimate field: same
        // band (still a superset of the one particle kept), a fresh field
        // id, and the counter moved past it so the id invariants stay clean
        // — the cap is the ONLY thing wrong with this save.
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        JsonArray fields = root["DebrisFields"]!.AsArray();
        JsonNode clone = fields[0]!.DeepClone();
        clone["Id"] = 1;
        JsonArray cloneParticles = clone["Particles"]!.AsArray();
        while (cloneParticles.Count > 1) cloneParticles.RemoveAt(cloneParticles.Count - 1);
        fields.Add(clone);
        root["NextDebrisFieldId"] = 2;
        string corrupted = root.ToJsonString();

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains($"{BodyStateController.MaxDebrisParticles + 1}", ex.Message);
        Assert.Contains($"{BodyStateController.MaxDebrisParticles}", ex.Message);
    }

    /// <summary>
    /// Review fix round 1, Important finding 1: sharing one
    /// <c>JsonSerializerOptions</c> instance between Serialize and
    /// Deserialize would have silently legalized NaN on the WRITE side too
    /// the moment the read side gained
    /// <c>JsonNumberHandling.AllowNamedFloatingPointLiterals</c> — a world
    /// holding a NaN double (always a bug, never legitimate sim state) would
    /// write <c>"NaN"</c> and succeed instead of throwing. Pinned here via
    /// the cheapest injectable path: a registered vessel's own
    /// <see cref="Vessel.ThrustDirection"/>, a plain unvalidated
    /// <c>{ get; set; }</c> (unlike <see cref="Vessel.ThrustNewtons"/> /
    /// <see cref="Vessel.DragArea"/>, which both already guard
    /// <c>double.IsFinite</c> at the setter and so cannot carry a NaN this
    /// far in the first place).
    /// </summary>
    [Fact]
    public void Save_StillThrows_WhenAWorldHoldsANaNDouble()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        var vessel = new Vessel("N", system["Terra"], new OrbitalElements(
            7.0e6, 0.01, 0.0, 0.0, 0.0, 0.0, 0.0, system["Terra"].GravitationalParameter));
        controller.Register(vessel);
        vessel.ThrustDirection = new Vec3d(double.NaN, 0.0, 0.0);
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        Assert.Throws<ArgumentException>(
            () => SaveGame.Save(system, clock, controller, bodies));
    }

    // ------------------------------------------------------------------
    // Whole-branch review, finding A: the READ side's other half. ReadOptions
    // legalizes a quoted "NaN"/"Infinity" in EVERY numeric slot — it exists
    // so a corrupted number REACHES validation instead of dying in the
    // parser with an opaque JsonException — but the compensating finite
    // checks were added for debris state vectors only. A v8 save hand-edited
    // so a PHYSICS vessel's Position.X reads "NaN" loaded successfully: the
    // vessel loop checked PRESENCE only, EnterPhysics stored the NaN
    // unchecked, and it reached RK4 on the first Advance. Every vessel-side
    // slot the load path writes without a guard of its own is pinned here.
    // ------------------------------------------------------------------

    /// <summary>A save holding one vessel in each mode with every numeric
    /// slot carrying real state: PHYSICS ("Phys" — integrated state, rigid
    /// properties, attitude, thrust command, peaks), LANDED ("Lander" —
    /// body-fixed seat, touchdown speed, frozen pose, reached by actually
    /// falling onto the surface, no test seam), RAILS ("Railed" — a frozen
    /// attitude is still state, per VesselDto's own comment).</summary>
    private static string ThreeModeVesselSaveJson()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody terra = system["Terra"];
        // A genuinely asymmetric, invertible tensor — without one, attitude
        // is not simulated at all (Phase 10 decision 8) and every pose would
        // collapse to identity before it could be saved.
        var rigid = new MassProperties(
            2000.0, new Vec3d(0.0, 0.0, 0.5),
            InertiaTensor.FromPrincipalMoments(24_000.0, 24_000.0, 2_250.0));

        var phys = new Vessel("Phys", terra, new OrbitalElements(
            terra.Radius + 4.0e5, 0.001, 0.3, 0.4, 0.5, 0.6, 0.0,
            terra.GravitationalParameter));
        controller.Register(phys);
        controller.SetMassProperties(phys, rigid);
        controller.SwitchToPhysics(phys);
        controller.SetAttitude(phys, new QuatD(0.1, 0.2, 0.3, 0.9).Normalized(),
            new Vec3d(0.01, -0.02, 0.03));
        phys.ThrustNewtons = 500.0;
        phys.ThrustDirection = new Vec3d(1.0, 2.0, 3.0).Normalized();

        var railed = new Vessel("Railed", terra, new OrbitalElements(
            terra.Radius + 9.0e5, 0.01, 0.2, 0.1, 0.9, 1.1, 0.0,
            terra.GravitationalParameter));
        controller.Register(railed);
        controller.SetMassProperties(railed, rigid);
        controller.SetAttitude(railed, new QuatD(0.0, 0.4, 0.0, 0.9).Normalized(),
            new Vec3d(0.0, 0.05, 0.0));

        var lander = new Vessel("Lander", terra, OrbitalMechanics.FromStateVectors(
            new Vec3d(terra.Radius + 300.0, 0.0, 0.0), new Vec3d(0.0, 100.0, 0.0),
            terra.GravitationalParameter, 0.0));
        controller.Register(lander);
        controller.SetMassProperties(lander, rigid);
        controller.SwitchToPhysics(lander);
        controller.SetAttitude(lander, new QuatD(0.3, 0.0, 0.0, 0.9).Normalized(), Vec3d.Zero);
        long safety = 0;
        while (lander.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, lander.Mode);
        Assert.True(lander.TouchdownSpeed > 0.0);

        var bodies = new BodyStateController(system, clock, controller, 0UL);
        return SaveGame.Save(system, clock, controller, bodies);
    }

    /// <summary>Replaces one vessel slot — <c>"Peak..."</c> or a component of
    /// a vector/quaternion, addressed as <c>"Position/X"</c> — with a quoted
    /// floating-point literal, the only valid JSON spelling of a NaN and the
    /// exact shape ReadOptions accepts.</summary>
    private static string CorruptVesselSlot(
        string json, string vesselName, string slot, string literal)
    {
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidOperationException("bad json");
        JsonNode? vessel = null;
        foreach (JsonNode? candidate in root["Vessels"]!.AsArray())
            if ((string?)candidate!["Name"] == vesselName)
                vessel = candidate;
        Assert.NotNull(vessel);

        string[] parts = slot.Split('/');
        JsonNode node = vessel!;
        for (int i = 0; i < parts.Length - 1; i++)
            node = node[parts[i]] ?? throw new InvalidOperationException($"'{slot}' absent");
        Assert.NotNull(node[parts[^1]]);   // genuinely present before corruption
        node[parts[^1]] = literal;
        return root.ToJsonString();
    }

    [Theory]
    // PHYSICS: straight into the integrator on the first Advance.
    [InlineData("Phys", "Position/X")]
    [InlineData("Phys", "Velocity/Y")]
    [InlineData("Phys", "AngularVelocity/Z")]
    [InlineData("Phys", "Orientation/W")]
    [InlineData("Phys", "CenterOfMass/X")]
    [InlineData("Phys", "ThrustDirection/Z")]
    [InlineData("Phys", "PeakDynamicPressure")]
    [InlineData("Phys", "PeakHeatFluxProxy")]
    // LANDED: the analytic surface state, evaluated at any warp.
    [InlineData("Lander", "LandedBodyFixed/X")]
    [InlineData("Lander", "LandedOrientation/Y")]
    [InlineData("Lander", "TouchdownSpeed")]
    // RAILS: frozen attitude, and a frozen value is still state.
    [InlineData("Railed", "Orientation/X")]
    [InlineData("Railed", "AngularVelocity/Y")]
    public void Load_RejectsAHandCorruptedNaN_InAnyVesselSlot(string vesselName, string slot)
    {
        string json = ThreeModeVesselSaveJson();
        Assert.NotNull(SaveGame.Load(json));         // the honest save loads fine

        string corrupted = CorruptVesselSlot(json, vesselName, slot, "NaN");
        Assert.NotEqual(json, corrupted);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains(vesselName, ex.Message);
        Assert.Contains(slot.Split('/')[0], ex.Message);
    }

    [Fact]
    public void Load_RejectsAHandCorruptedInfinity_InAVesselStateVector()
    {
        // AllowNamedFloatingPointLiterals legalizes "Infinity" alongside
        // "NaN"; both are refused, and neither reaches the integrator.
        string corrupted = CorruptVesselSlot(
            ThreeModeVesselSaveJson(), "Phys", "Velocity/X", "Infinity");

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(corrupted));
        Assert.Contains("Phys", ex.Message);
        Assert.Contains("Velocity", ex.Message);
    }

    // ---- reflection helpers (house pattern; no InternalsVisibleTo) --------

    private static DebrisParticle NewDebrisParticle(
        int id, CelestialBody parent, in OrbitalElements orbit,
        double massKg, double radiusMeters, double dragArea)
    {
        ConstructorInfo ctor = typeof(DebrisParticle).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(int), typeof(CelestialBody), typeof(OrbitalElements).MakeByRefType(),
             typeof(double), typeof(double), typeof(double)], null)
            ?? throw new InvalidOperationException("DebrisParticle ctor not found.");
        return (DebrisParticle)ctor.Invoke([id, parent, orbit, massKg, radiusMeters, dragArea]);
    }

    private static DebrisField InjectDebrisField(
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

        // A real spawn bumps _nextDebrisFieldId past the id it just used
        // (SpawnFieldNoBumpInternal); this reflection-injected field bypasses
        // that, so mirror it here — otherwise a save taken after injection
        // fails Load's own id-invariant check (review fix round 1, fold-in 1:
        // NextDebrisFieldId must exceed every saved field id).
        FieldInfo counter = typeof(BodyStateController).GetField(
            "_nextDebrisFieldId", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("_nextDebrisFieldId not found.");
        int current = (int)counter.GetValue(controller)!;
        if (id >= current) counter.SetValue(controller, id + 1);
        return field;
    }

    private static void PromoteDebrisParticle(
        DebrisField field, DebrisParticle particle, in OrbitalState state)
    {
        MethodInfo method = typeof(DebrisField).GetMethod(
            "PromoteParticleInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("PromoteParticleInternal not found.");
        method.Invoke(field, [particle, state]);
    }

    private static OrbitalElements Circular(CelestialBody parent, double radius) =>
        new(radius, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, parent.GravitationalParameter);

    private static void AssertBitEqual(in Vec3d expected, in Vec3d actual, string what)
    {
        AssertBitEqual(expected.X, actual.X, $"{what}.X");
        AssertBitEqual(expected.Y, actual.Y, $"{what}.Y");
        AssertBitEqual(expected.Z, actual.Z, $"{what}.Z");
    }

    private static void AssertParticlesBitIdentical(DebrisParticle expected, DebrisParticle actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Mode, actual.Mode);
        Assert.Equal(expected.Parent.Name, actual.Parent.Name);
        AssertBitEqual(expected.MassKg, actual.MassKg, "MassKg");
        AssertBitEqual(expected.RadiusMeters, actual.RadiusMeters, "RadiusMeters");
        AssertBitEqual(expected.DragArea, actual.DragArea, "DragArea");
        if (expected.Mode == DebrisMode.Rails)
        {
            AssertBitEqual(expected.Orbit.SemiMajorAxis, actual.Orbit.SemiMajorAxis, "Orbit.a");
            AssertBitEqual(expected.Orbit.Eccentricity, actual.Orbit.Eccentricity, "Orbit.e");
            AssertBitEqual(expected.Orbit.Inclination, actual.Orbit.Inclination, "Orbit.i");
            AssertBitEqual(
                expected.Orbit.LongitudeOfAscendingNode, actual.Orbit.LongitudeOfAscendingNode,
                "Orbit.raan");
            AssertBitEqual(
                expected.Orbit.ArgumentOfPeriapsis, actual.Orbit.ArgumentOfPeriapsis, "Orbit.argPe");
            AssertBitEqual(
                expected.Orbit.MeanAnomalyAtEpoch, actual.Orbit.MeanAnomalyAtEpoch, "Orbit.M0");
            AssertBitEqual(expected.Orbit.EpochSeconds, actual.Orbit.EpochSeconds, "Orbit.epoch");
        }
        else
        {
            AssertBitEqual(expected.PhysicsPosition, actual.PhysicsPosition, "PhysicsPosition");
            AssertBitEqual(expected.PhysicsVelocity, actual.PhysicsVelocity, "PhysicsVelocity");
            AssertBitEqual(
                expected.PreviousPhysicsPosition, actual.PreviousPhysicsPosition,
                "PreviousPhysicsPosition");
        }
    }
}
