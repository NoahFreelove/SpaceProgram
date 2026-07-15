using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 6 round 2 (PRECISION.md §30): the physics warp cap raised 4→100.
/// The load-bearing claim is that physics warp multiplies SUBSTEPS, never
/// substep length, and that Advance's internal 4-tick chunking keeps the
/// SOI safety net at its Phase-4 cadence — so a higher cap changes
/// wall-clock speed only. Both halves are pinned BIT-EXACTLY here: if
/// either ever drifts, warp would silently change trajectories.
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
