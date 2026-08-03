using System;
using System.Collections.Generic;
using System.Reflection;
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
    public void SaveV6_Rejected()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        string json = SaveGame.Save(system, clock, controller, bodies);

        Assert.Contains("\"Version\": 7", json);
        string asV6 = json.Replace("\"Version\": 7", "\"Version\": 6");
        Assert.NotEqual(json, asV6);

        System.IO.InvalidDataException ex = Assert.Throws<System.IO.InvalidDataException>(
            () => SaveGame.Load(asV6));
        Assert.Equal("Unsupported save version 6.", ex.Message);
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
}
