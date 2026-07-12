using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class Phase5Tests
{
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

        string save1 = SaveGame.Save(system, clock, controller);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller);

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

        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller));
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
}
