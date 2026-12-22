using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 8 acceptance (a), (c)–(g): vessel lifecycle and mass
/// properties — Separate / SetMassProperties / Remove through the
/// Invariant-7 chokepoint, peak q / heat-flux tracking, save schema v3.
/// Acceptance (b) — HeadlessLoop determinism — lives in
/// Engine.Platform.Tests (it needs the platform loop). Design record:
/// docs/PROPOSAL-VESSEL-LIFECYCLE.md.</summary>
public class VesselLifecycleTests
{
    private const double Mu = 3.986004418e14;
    private const double BodyRadius = 6.371e6;

    private const string SystemJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Homeworld", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                          "topAltitude": 1.4e5, "composition": "N2/O2" }
        }
      ]
    }
    """;

    private static (StarSystem System, SimClock Clock, SimulationModeController Controller,
        CelestialBody Home) NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDeltaTime: 0.02);
        var controller = new SimulationModeController(clock);
        return (system, clock, controller, system["Homeworld"]);
    }

    private static Vessel LeoVessel(CelestialBody home, double massKg = 2000.0)
    {
        // 300 km circular LEO: clear of the 140 km atmosphere top, deep
        // inside the SOI — no transition events to muddy the assertions.
        var orbit = new OrbitalElements(
            home.Radius + 3.0e5, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            home.GravitationalParameter);
        return new Vessel("Alpha", home, orbit, massKg);
    }

    // ---- acceptance (a): momentum-conserving split ----------------------

    [Fact]
    public void Acceptance_A_Separation_ConservesMomentumAndPosition()
    {
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vessel source = LeoVessel(home);
        controller.Register(source);
        controller.SwitchToPhysics(source);

        double mass = source.MassKg;
        Vec3d velocity = source.PhysicsVelocity;
        Vec3d position = source.PhysicsPosition;
        var deltaV = new Vec3d(1.0, 2.0, 3.0);
        const double debrisMass = 300.0;

        Vessel debris = controller.Separate(source, "Stage", debrisMass, deltaV,
            debrisDragArea: 2.0, debrisExhaustVelocity: 2500.0);

        // Positions bit-identical at the separation tick.
        Assert.Equal(position, debris.PhysicsPosition);
        Assert.Equal(position, source.PhysicsPosition);
        // Remainder mass bit-exact.
        Assert.Equal(mass - debrisMass, source.MassKg);
        Assert.Equal(debrisMass, debris.MassKg);
        // The pinned split formulas, bit-identical.
        Assert.Equal(velocity + deltaV * (source.MassKg / mass), debris.PhysicsVelocity);
        Assert.Equal(velocity - deltaV * (debrisMass / mass), source.PhysicsVelocity);
        // Momentum: m·v = m_d·v_d + m_r·v_r to 1e-12 relative.
        Vec3d before = velocity * mass;
        Vec3d after = debris.PhysicsVelocity * debris.MassKg
                    + source.PhysicsVelocity * source.MassKg;
        Assert.True((after - before).Length <= 1e-12 * before.Length,
            $"momentum error {(after - before).Length} of {before.Length}");

        // Debris is a live, registered PHYSICS vessel with the requested
        // properties — and registration scheduled NO event from the
        // placeholder elements.
        Assert.Equal(VesselMode.Physics, debris.Mode);
        Assert.Contains(debris, controller.Vessels);
        Assert.Equal(2.0, debris.DragArea);
        Assert.Equal(2500.0, debris.ExhaustVelocity);
        Assert.Equal(0, controller.Scheduler.PendingCount);
    }

    [Fact]
    public void Separate_RejectsRailsSourceAndBadArguments()
    {
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vessel source = LeoVessel(home);
        controller.Register(source);

        // Rails-mode separation is out of scope (proposal): PHYSICS only.
        Assert.Throws<InvalidOperationException>(
            () => controller.Separate(source, "Stage", 100.0, Vec3d.Zero));

        controller.SwitchToPhysics(source);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.Separate(source, "Stage", 0.0, Vec3d.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.Separate(source, "Stage", source.MassKg, Vec3d.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.Separate(source, "Stage", double.NaN, Vec3d.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.Separate(source, "Stage", 100.0,
                new Vec3d(double.PositiveInfinity, 0.0, 0.0)));
        // Unregistered source.
        Vessel stranger = LeoVessel(home);
        Assert.Throws<ArgumentException>(
            () => controller.Separate(stranger, "Stage", 100.0, Vec3d.Zero));
    }

    // ---- SetMassProperties (ratified: policy-free, increases allowed) ---

    [Fact]
    public void SetMassProperties_MutatesMassAndOptionallyVe_AnyDirection()
    {
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vessel vessel = LeoVessel(home);
        controller.Register(vessel);

        controller.SetMassProperties(vessel, 1500.0);
        Assert.Equal(1500.0, vessel.MassKg);
        Assert.Equal(3000.0, vessel.ExhaustVelocity);   // untouched when omitted

        // Increases allowed (ratified 2026-07-13): future refuel needs no
        // API change. vₑ change models an engine swap.
        controller.SetMassProperties(vessel, 5000.0, exhaustVelocity: 9000.0);
        Assert.Equal(5000.0, vessel.MassKg);
        Assert.Equal(9000.0, vessel.ExhaustVelocity);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.SetMassProperties(vessel, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.SetMassProperties(vessel, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.SetMassProperties(vessel, 1000.0, exhaustVelocity: -1.0));
        Vessel stranger = LeoVessel(home);
        Assert.Throws<ArgumentException>(
            () => controller.SetMassProperties(stranger, 1000.0));
    }

    // ---- acceptance (c): Remove cancels events, un-clamps warp ----------

    [Fact]
    public void Acceptance_C_Remove_CancelsPendingTransitionEvent()
    {
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        // Deorbit ellipse (Ap 250 km, Pe 0): registration schedules the
        // forced atmosphere-entry event.
        double rAp = home.Radius + 2.5e5;
        double rPe = home.Radius;
        var ellipse = new OrbitalElements(
            (rAp + rPe) / 2.0, (rAp - rPe) / (rAp + rPe), 0.05, 0.0, 0.0, Math.PI, 0.0,
            home.GravitationalParameter);
        var vessel = new Vessel("Doomed", home, ellipse);
        controller.Register(vessel);
        Assert.Equal(1, controller.Scheduler.PendingCount);
        Assert.NotNull(controller.Scheduler.NextEventTime);

        controller.Remove(vessel);
        Assert.Equal(0, controller.Scheduler.PendingCount);
        Assert.Null(controller.Scheduler.NextEventTime);
        Assert.DoesNotContain(vessel, controller.Vessels);
        // Double removal is a caller bug, same contract as Register.
        Assert.Throws<ArgumentException>(() => controller.Remove(vessel));
    }

    [Fact]
    public void Acceptance_C_Remove_UnclampsWarpWhenLastPhysicsVesselGoes()
    {
        (_, SimClock clock, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vessel vessel = LeoVessel(home);
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);

        Assert.Equal(SimulationModeController.MaxPhysicsWarpFactor,
            controller.ClampWarp(1_000_000));
        Assert.Equal(SimulationModeController.MaxPhysicsWarpFactor,
            controller.Advance(1_000_000));

        controller.Remove(vessel);
        Assert.Equal(1_000_000, controller.ClampWarp(1_000_000));
        long before = clock.TickCount;
        Assert.Equal(1_000_000, controller.Advance(1_000_000));
        Assert.Equal(before + 1_000_000, clock.TickCount);
    }

    // ---- acceptance (d): maneuver on a removed vessel is a no-op --------

    [Fact]
    public void Acceptance_D_ManeuverOnRemovedVessel_FiresAsNoOp()
    {
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vessel vessel = LeoVessel(home);
        controller.Register(vessel);
        OrbitalElements originalOrbit = vessel.Orbit;
        var node = new ManeuverNode(new SimTime(500), new Vec3d(100.0, 0.0, 0.0));
        SimEventHandle handle = controller.ScheduleManeuver(vessel, node);

        controller.Advance(100);
        controller.Remove(vessel);
        controller.Advance(1_000);   // steps split at tick 500, event fires there

        Assert.True(handle.Fired);
        // World unchanged: the burn did NOT execute (elements bit-identical)
        // and no zombie transition event was re-armed for the unregistered
        // vessel (review wf_ada46826-c17 — the pre-Phase-8 mode-based skip
        // alone would have executed this rails-mode burn).
        Assert.Equal(originalOrbit, vessel.Orbit);
        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.Equal(0, controller.Scheduler.PendingCount);
        Assert.Null(controller.Scheduler.NextEventTime);
    }

    // ---- acceptance (e): save schema v3 round trip -----------------------
    // ---- plus the (f) freeze/zero lifecycle on the same scenario ---------

    [Fact]
    public void Acceptance_E_SaveLoadSave_ByteIdentical_WithDebrisAndPeaks()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller,
            CelestialBody home) = NewWorld();

        // Steep low hop: plunge from 1 km so the source lands within a few
        // hundred ticks with nonzero atmospheric peaks; the debris kicked
        // upward stays airborne — a live PHYSICS vessel in the save.
        Vec3d startPosition = new(home.Radius + 1.0e3, 0.0, 0.0);
        Vec3d startVelocity = new(-200.0, 5.0, 300.0);
        var vessel = new Vessel("Icarus", home,
            OrbitalMechanics.FromStateVectors(
                startPosition, startVelocity, home.GravitationalParameter, 0.0),
            massKg: 1000.0) { DragArea = 2.0 };
        controller.Register(vessel);

        // Rails inside the atmosphere: the forced-entry event fires at the
        // current tick during the first Advance (Phase 7), then physics.
        controller.Advance(1);
        Assert.Equal(VesselMode.Physics, vessel.Mode);

        for (int i = 0; i < 50; i++)
            controller.Advance(1);
        Assert.True(vessel.PeakDynamicPressure > 0.0, "descent recorded no q");
        double peaksBeforeSplit = vessel.PeakDynamicPressure;

        Vessel debris = controller.Separate(
            vessel, "Fairing", 200.0, new Vec3d(150.0, 0.0, 0.0),
            debrisDragArea: 1.0);
        // The split is not a physics entry for the source: peaks survive.
        Assert.Equal(peaksBeforeSplit, vessel.PeakDynamicPressure);
        // The debris is born clean; its own history starts now.
        Assert.Equal(0.0, debris.PeakDynamicPressure);

        long safety = 0;
        while (vessel.Mode == VesselMode.Physics && safety++ < 10_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, vessel.Mode);
        Assert.Equal(VesselMode.Physics, debris.Mode);   // still falling
        Assert.True(debris.PeakDynamicPressure > 0.0);

        // (e): byte-identical round trip with a LANDED vessel carrying
        // frozen peaks and live PHYSICS debris (schema v3).
        var bodyController = new BodyStateController(system, clock, controller, 0UL);
        string first = SaveGame.Save(system, clock, controller, bodyController);
        SaveGame.LoadResult loaded = SaveGame.Load(first);
        string second = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(first, second);

        Vessel loadedVessel = loaded.Controller.Vessels[0];
        Vessel loadedDebris = loaded.Controller.Vessels[1];
        Assert.Equal(vessel.PeakDynamicPressure, loadedVessel.PeakDynamicPressure);
        Assert.Equal(vessel.PeakHeatFluxProxy, loadedVessel.PeakHeatFluxProxy);
        Assert.Equal(VesselMode.Landed, loadedVessel.Mode);
        Assert.Equal(debris.PeakDynamicPressure, loadedDebris.PeakDynamicPressure);
        Assert.Equal(VesselMode.Physics, loadedDebris.Mode);
        Assert.Equal(debris.PhysicsPosition, loadedDebris.PhysicsPosition);
        Assert.Equal(debris.PhysicsVelocity, loadedDebris.PhysicsVelocity);

        // Older saves are rejected without migration (v2 ratified
        // 2026-07-13; v3→v4 with the Phase 9b terrain data package; v4→v5
        // with round 7's mode authority; v5→v6 with Phase 10's attitude;
        // v6→v7 with Phase 13a's craters/generation/masterSeed; v7→v8 with
        // 13b's explicit debris persistence, Task 12).
        string asV7 = first.Replace("\"version\": 9", "\"version\": 7")
                           .Replace("\"Version\": 11", "\"Version\": 7");
        Assert.NotEqual(first, asV7);
        Assert.Throws<System.IO.InvalidDataException>(() => SaveGame.Load(asV7));

        // (f) tail: frozen while LANDED — bit-unchanged across further sim —
        // then zeroed by the next physics entry (takeoff).
        double frozenQ = vessel.PeakDynamicPressure;
        double frozenHeat = vessel.PeakHeatFluxProxy;
        safety = 0;
        while (debris.Mode == VesselMode.Physics && safety++ < 200_000)
            controller.Advance(1_000_000);
        controller.Advance(1_000_000);   // debris down too: full-rate warp while landed
        Assert.Equal(frozenQ, vessel.PeakDynamicPressure);
        Assert.Equal(frozenHeat, vessel.PeakHeatFluxProxy);

        controller.SwitchToPhysics(vessel);
        Assert.Equal(0.0, vessel.PeakDynamicPressure);
        Assert.Equal(0.0, vessel.PeakHeatFluxProxy);
    }

    // ---- acceptance (f): peaks vs offline reference ----------------------

    [Fact]
    public void Acceptance_F_PeakTracking_MatchesOfflineReference()
    {
        // Reference: tools/make_maxq_reference.py (2026-07-13) — pure-python
        // fixed-step RK4, SAME dt and substep sampling convention (the peaks
        // are a discrete max over substep states; the reference must share
        // the discretization). Scenario: r0 = (R+120 km, 0, 0),
        // v0 = (-1500, 300, -7500), CdA = 10, m = 1000, Homeworld
        // atmosphere + rotation as in SystemJson. The peak is distinct: its
        // discrete neighbors sit ~1e-6 relative below it while the
        // cross-implementation trajectory divergence is ~1e-12, so both
        // implementations pick the same argmax substep.
        const double referenceMaxQ = 24698.372263061694;        // Pa, step 2383
        const double referenceAltitudeAtMaxQ = 52305.75680612493; // m
        const double referencePeakHeat = 6716650492.983497;      // sqrt(rho)*v^3

        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vec3d startPosition = new(home.Radius + 1.2e5, 0.0, 0.0);
        Vec3d startVelocity = new(-1500.0, 300.0, -7500.0);
        var vessel = new Vessel("Meteor", home,
            OrbitalMechanics.FromStateVectors(
                startPosition, startVelocity, home.GravitationalParameter, 0.0),
            massKg: 1000.0) { DragArea = 10.0 };
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);   // cancels the pending forced entry

        // Zeroed on physics entry.
        Assert.Equal(0.0, vessel.PeakDynamicPressure);
        Assert.Equal(0.0, vessel.PeakHeatFluxProxy);

        // Warp 1 through the peak region, watching WHERE the running peak
        // last rose — that altitude is the max-q altitude to substep
        // resolution.
        double lastPeak = 0.0;
        double altitudeAtPeak = double.NaN;
        for (int tick = 0; tick < 3_000; tick++)
        {
            controller.Advance(1);
            if (vessel.PeakDynamicPressure > lastPeak)
            {
                lastPeak = vessel.PeakDynamicPressure;
                altitudeAtPeak = vessel.PhysicsPosition.Length - home.Radius;
            }
        }

        Assert.True(Math.Abs(lastPeak - referenceMaxQ) <= 1e-6 * referenceMaxQ,
            $"max q {lastPeak} vs reference {referenceMaxQ}");
        Assert.True(Math.Abs(altitudeAtPeak - referenceAltitudeAtMaxQ)
                        <= 1e-6 * referenceAltitudeAtMaxQ,
            $"max-q altitude {altitudeAtPeak} vs reference {referenceAltitudeAtMaxQ}");

        // Coast the remainder at the physics warp clamp: the peak must not
        // move (it is behind us) and the heat peak must match the reference
        // over the same 20 000-substep horizon.
        long ticksRun = 3_000;
        while (ticksRun < 20_000)
            ticksRun += controller.Advance(
                (long)Math.Min(1_000_000, 20_000 - ticksRun));
        Assert.Equal(VesselMode.Physics, vessel.Mode);   // reference saw no touchdown
        Assert.True(Math.Abs(vessel.PeakDynamicPressure - referenceMaxQ)
                        <= 1e-6 * referenceMaxQ,
            $"final peak q {vessel.PeakDynamicPressure} vs reference {referenceMaxQ}");
        Assert.True(Math.Abs(vessel.PeakHeatFluxProxy - referencePeakHeat)
                        <= 1e-6 * referencePeakHeat,
            $"peak heat {vessel.PeakHeatFluxProxy} vs reference {referencePeakHeat}");
    }

    // ---- review wf_d227e0a1-a6f: coverage pins (3 confirmed findings) ----

    [Fact]
    public void Peaks_TrackForZeroDragAreaVessel()
    {
        // Review wf_d227e0a1-a6f finding 1: the documented DragArea-
        // independence of peak sampling (mirrors the uniform forced-entry
        // rule) had no pinning test — gating the sampling on the drag
        // environment survived the whole suite. A zero-drag vessel falling
        // through the atmosphere must still record peaks, or a game-side
        // burning-up rule keyed on the readout silently never fires.
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        var vessel = new Vessel("BareHull", home,
            OrbitalMechanics.FromStateVectors(
                new Vec3d(home.Radius + 1.2e5, 0.0, 0.0),
                new Vec3d(-1500.0, 300.0, -7500.0),
                home.GravitationalParameter, 0.0),
            massKg: 1000.0);   // DragArea stays the DEFAULT 0
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        Assert.Equal(0.0, vessel.DragArea);

        for (int tick = 0; tick < 500; tick++)
            controller.Advance(1);

        Assert.True(vessel.PeakDynamicPressure > 0.0,
            "zero-DragArea vessel inside the atmosphere recorded no peak q");
        Assert.True(vessel.PeakHeatFluxProxy > 0.0,
            "zero-DragArea vessel inside the atmosphere recorded no peak heat");
    }

    [Fact]
    public void Peaks_FrozenAcrossSwitchToRails()
    {
        // Review wf_d227e0a1-a6f finding 2: "frozen on mode exit" was only
        // pinned for the PHYSICS→LANDED exit. Zeroing peaks in EnterRails
        // (a plausible 'stale state' cleanup) survived the whole suite. An
        // ascending vessel that recorded peaks climbing through the
        // atmosphere must keep them after circularizing to rails.
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        var vessel = new Vessel("Climber", home,
            OrbitalMechanics.FromStateVectors(
                new Vec3d(home.Radius + 1.0e5, 0.0, 0.0),
                new Vec3d(2000.0, 300.0, 7700.0),   // climbing out, near-orbital
                home.GravitationalParameter, 0.0),
            massKg: 1000.0) { DragArea = 2.0 };
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);

        long safety = 0;
        while (vessel.PhysicsPosition.Length < home.AtmosphereTopRadius + 1.0e4
               && safety++ < 100_000)
            controller.Advance(1);
        Assert.True(vessel.PeakDynamicPressure > 0.0, "climb-out recorded no q");
        double peakQ = vessel.PeakDynamicPressure;
        double peakHeat = vessel.PeakHeatFluxProxy;

        controller.SwitchToRails(vessel);
        Assert.Equal(peakQ, vessel.PeakDynamicPressure);
        Assert.Equal(peakHeat, vessel.PeakHeatFluxProxy);

        controller.Advance(500);   // rails coast (well short of any re-entry event)
        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.Equal(peakQ, vessel.PeakDynamicPressure);
        Assert.Equal(peakHeat, vessel.PeakHeatFluxProxy);
    }

    [Fact]
    public void Touchdown_HandlerMayRemoveSiblingLandedInSameChunk()
    {
        // Review wf_d227e0a1-a6f finding 3: the touchdown-invoke guard and
        // Remove's "legal from Touchdown callbacks" promise were exercised
        // by nothing. Two vessels land at the same tick; the first vessel's
        // handler Removes the second — the second's Touchdown must NOT fire
        // and nothing may throw out of Advance.
        (_, _, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vec3d dropPoint = new(home.Radius + 2.0, 0.0, 0.0);
        Vec3d wind = home.Rotation!.Value.SurfaceVelocityAt(dropPoint);
        OrbitalElements dropOrbit = OrbitalMechanics.FromStateVectors(
            dropPoint, wind, home.GravitationalParameter, 0.0);
        var first = new Vessel("First", home, dropOrbit, massKg: 1000.0);
        var second = new Vessel("Second", home, dropOrbit, massKg: 1000.0);
        controller.Register(first);
        controller.Register(second);
        controller.SwitchToPhysics(first);
        controller.SwitchToPhysics(second);

        var touched = new System.Collections.Generic.List<string>();
        controller.Touchdown += args =>
        {
            touched.Add(args.Vessel.Name);
            if (args.Vessel == first)
                controller.Remove(second);   // the documented burning-up-style use
        };

        long safety = 0;
        while (first.Mode == VesselMode.Physics && safety++ < 10_000)
            controller.Advance(1);

        Assert.Equal(VesselMode.Landed, first.Mode);
        Assert.Equal(VesselMode.Landed, second.Mode);   // it DID land...
        Assert.Equal(["First"], touched);               // ...but its event was guarded
        Assert.DoesNotContain(second, controller.Vessels);
    }

    // ---- acceptance (g): debris propagates independently -----------------

    [Fact]
    public void Acceptance_G_Debris_PropagatesIndependentlyOfSourceBurns()
    {
        (_, SimClock clock, SimulationModeController controller, CelestialBody home) = NewWorld();
        Vessel source = LeoVessel(home);
        controller.Register(source);
        controller.SwitchToPhysics(source);

        Vessel debris = controller.Separate(
            source, "Stage", 500.0, new Vec3d(10.0, 0.0, 0.0));

        // Rails recovery uses the DEBRIS state — not the source's, not the
        // placeholder's.
        Vec3d debrisPosition = debris.PhysicsPosition;
        Vec3d debrisVelocity = debris.PhysicsVelocity;
        controller.SwitchToRails(debris);
        OrbitalElements expected = OrbitalMechanics.FromStateVectors(
            debrisPosition, debrisVelocity, home.GravitationalParameter,
            clock.CurrentSeconds);
        Assert.Equal(expected, debris.Orbit);

        // A hard source burn afterwards must not perturb the debris.
        source.ThrustNewtons = 50_000.0;
        source.ThrustDirection = source.PhysicsVelocity.Normalized();
        for (int i = 0; i < 500; i++)
            controller.Advance(1);
        Assert.Equal(expected, debris.Orbit);
        Assert.Equal(VesselMode.Rails, debris.Mode);
        // And the burn itself did something (the test is not vacuous).
        Assert.True(source.MassKg < 1500.0);
    }
}
