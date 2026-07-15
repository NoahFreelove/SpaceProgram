using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 6 round 2 (PRECISION.md §30): the physics warp cap raised 4→100.
/// The load-bearing claim is that physics warp multiplies SUBSTEPS, never
/// substep length, and that Advance's internal 4-tick chunking keeps the
/// SOI safety net at its Phase-4 cadence — so raising the CAP changes
/// wall-clock speed only (bit-identity holds between warps on the same
/// 4-tick chunk grid, and between ANY warps over crossing-free windows;
/// warp 1 samples the safety net more finely than the grid). Pinned
/// BIT-EXACTLY here: if either half drifts, warp silently changes
/// trajectories. Also pinned: the §30 throw semantics — a depletion
/// throw discards ONLY the failing chunk; committed ticks stand.
/// </summary>
public class PhysicsWarpCapTests
{
    private const string SystemJson = """
        {
          "name": "Helios", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0,
                         "raan": 0.0, "argPe": 1.79, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
              "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                              "topAltitude": 1.4e5, "composition": "N2/O2" },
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

    [Fact]
    public void MaxPhysicsWarp_SitsOnATimeWarpLadderRung()
    {
        // The cap must be directly requestable from the warp UI — a cap
        // between rungs would show the player a factor they never asked for
        // on every physics flight, not just clamped ones.
        Assert.Contains(SimulationModeController.MaxPhysicsWarpFactor,
            TimeWarp.Factors.ToArray());
    }

    // ------------------------------------------------------------------
    // Warp bit-neutrality, no events in the window: one Advance at the
    // full cap ≡ the same ticks advanced one at a time. Runs through an
    // atmosphere skim with thrust and drag live so integration, mass
    // depletion, AND peak sampling are all exercised.
    // ------------------------------------------------------------------
    [Fact]
    public void MaxWarpAdvance_BitIdentical_ToRepeatedWarp1()
    {
        const long window = 4_000;   // 80 s: skims the atmosphere, no touchdown

        (Vessel fast, SimulationModeController fastCtl) = AtmosphereSkimmer();
        long advanced = 0;
        while (advanced < window)
            advanced += fastCtl.Advance(SimulationModeController.MaxPhysicsWarpFactor);
        Assert.Equal(window, advanced);   // cap divides the window exactly

        (Vessel slow, SimulationModeController slowCtl) = AtmosphereSkimmer();
        for (long i = 0; i < window; i++)
            slowCtl.Advance(1);

        Assert.Equal(VesselMode.Physics, fast.Mode);
        Assert.Equal(VesselMode.Physics, slow.Mode);
        Assert.Equal(slow.PhysicsPosition, fast.PhysicsPosition);
        Assert.Equal(slow.PhysicsVelocity, fast.PhysicsVelocity);
        Assert.Equal(slow.MassKg, fast.MassKg);
        Assert.True(fast.PeakDynamicPressure > 0.0, "skim never entered the atmosphere");
        Assert.Equal(slow.PeakDynamicPressure, fast.PeakDynamicPressure);
        Assert.Equal(slow.PeakHeatFluxProxy, fast.PeakHeatFluxProxy);
    }

    private static (Vessel, SimulationModeController) AtmosphereSkimmer()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        CelestialBody terra = system["Terra"];
        var controller = new SimulationModeController(new SimClock(0.02));
        // 110 km up (inside the 140 km atmosphere), slightly super-orbital
        // and climbing: dips through drag, then climbs back out — no
        // touchdown inside the window.
        var vessel = new Vessel("Skimmer", terra,
            OrbitalMechanics.FromStateVectors(
                new Vec3d(terra.Radius + 1.1e5, 0.0, 0.0),
                new Vec3d(120.0, 250.0, 7_900.0),
                terra.GravitationalParameter, 0.0),
            massKg: 2_000.0) { DragArea = 3.0 };
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        vessel.ThrustNewtons = 4_000.0;         // constant command: identical
        vessel.ThrustDirection = Vec3d.UnitY;   // in both runs by construction
        return (vessel, controller);
    }

    // ------------------------------------------------------------------
    // SOI-cadence preservation: one Advance at the full cap ≡ the same
    // ticks at the ORIGINAL 4x cap, bit-exactly, ACROSS a live Luna SOI
    // handoff. Without the internal 4-tick chunking the 100x run would
    // check the safety net 25x less often, reparent late, integrate the
    // gap in the wrong gravity field, and this comparison would diverge.
    // ------------------------------------------------------------------
    [Fact]
    public void MaxWarpAdvance_BitIdentical_To4xWarp_AcrossSoiHandoff()
    {
        const long window = 8_000;   // 160 s: crossing happens mid-window

        (Vessel fast, SimulationModeController fastCtl, CelestialBody fastLuna) = LunaApproacher();
        long advanced = 0;
        while (advanced < window)
            advanced += fastCtl.Advance(SimulationModeController.MaxPhysicsWarpFactor);
        Assert.Equal(window, advanced);

        (Vessel slow, SimulationModeController slowCtl, CelestialBody slowLuna) = LunaApproacher();
        for (long i = 0; i < window / 4; i++)
            slowCtl.Advance(4);

        Assert.Same(fastLuna, fast.Parent);   // the handoff actually happened
        Assert.Same(slowLuna, slow.Parent);
        Assert.Equal(slow.PhysicsPosition, fast.PhysicsPosition);
        Assert.Equal(slow.PhysicsVelocity, fast.PhysicsVelocity);
        Assert.Equal(slow.MassKg, fast.MassKg);
    }

    // ------------------------------------------------------------------
    // §30 throw semantics (review wf_fb5afbc0-9f1): a depletion throw
    // mid-call discards ONLY the failing ≤4-tick chunk. Chunks already
    // committed in that call stand — "throw ⇒ nothing happened" is a
    // single-chunk (warp ≤ 4, no event split) guarantee, pinned separately
    // in ModeControllerTests at warp 1. The committed prefix must be
    // bit-identical to a clean run of the same tick count.
    // ------------------------------------------------------------------
    [Fact]
    public void DepletionThrowAtMaxWarp_DiscardsOnlyTheFailingChunk()
    {
        (Vessel vessel, SimulationModeController controller, SimClock clock) = LeoBurner();
        long before = clock.TickCount;
        // ṁ·dt = 20 kg/tick from 1000 kg: depletes on substep 49, inside
        // the 13th 4-tick chunk of a full-cap call.
        Assert.Throws<InvalidOperationException>(() => controller.Advance(100));

        long committed = clock.TickCount - before;
        Assert.InRange(committed, 1, 99);        // partial commit, loud failure
        Assert.Equal(0, committed % 4);          // whole chunks only (§30)

        (Vessel twin, SimulationModeController twinCtl, _) = LeoBurner();
        for (long i = 0; i < committed; i++)
            twinCtl.Advance(1);                  // clean run, never throws

        Assert.Equal(twin.PhysicsPosition, vessel.PhysicsPosition);
        Assert.Equal(twin.PhysicsVelocity, vessel.PhysicsVelocity);
        Assert.Equal(twin.MassKg, vessel.MassKg);
    }

    private static (Vessel, SimulationModeController, SimClock) LeoBurner()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        CelestialBody terra = system["Terra"];
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);
        // Circular 400 km orbit — above the 140 km atmosphere, no events.
        double r = terra.Radius + 4.0e5;
        double v = Math.Sqrt(terra.GravitationalParameter / r);
        var vessel = new Vessel("Guzzler", terra,
            OrbitalMechanics.FromStateVectors(
                new Vec3d(r, 0.0, 0.0), new Vec3d(0.0, 0.0, v),
                terra.GravitationalParameter, 0.0),
            massKg: 1_000.0);
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        vessel.ThrustNewtons = 3.0e6;            // ṁ = 1000 kg/s at vₑ 3000
        vessel.ThrustDirection = Vec3d.UnitZ;
        return (vessel, controller, clock);
    }

    private static (Vessel, SimulationModeController, CelestialBody) LunaApproacher()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        CelestialBody terra = system["Terra"];
        CelestialBody luna = system["Luna"];
        var clock = new SimClock(0.02);
        var controller = new SimulationModeController(clock);

        // Just OUTSIDE Luna's ~6.62e7 m SOI, closing at ~800 m/s relative:
        // the physics-mode safety net (not a scheduled rails event) must
        // catch the crossing roughly 100 s in.
        double t = clock.CurrentSeconds;
        OrbitalState lunaRel = luna.ParentRelativeState(t);
        Vec3d offset = new Vec3d(3.0, 2.0, -1.0).Normalized() * (luna.SoiRadius + 8.0e4);
        Vec3d position = lunaRel.Position + offset;
        Vec3d velocity = lunaRel.Velocity - offset.Normalized() * 800.0;
        var vessel = new Vessel("Approacher", terra,
            OrbitalMechanics.FromStateVectors(
                position, velocity, terra.GravitationalParameter, t));
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        return (vessel, controller, luna);
    }
}
