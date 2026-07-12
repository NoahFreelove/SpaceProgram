using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 7 end-to-end: the Demo.Phase7 walk, headless — deorbit
/// ellipse on rails, exact-tick forced entry under max warp, capped-warp
/// descent through drag, touchdown. Pins that the reentry PROGRESSES under
/// the 4x physics warp clamp (Noah's UAT read the slow thin-air coast as
/// frozen) and measures how long it takes.</summary>
public class ReentryScenarioTests
{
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

    [Theory]
    [InlineData(6.0e4)]   // the original demo target: Pe 60 km
    [InlineData(0.0)]     // steepened target: Pe 0 km
    public void DeorbitEllipse_EntersDescendsAndLands_UnderCappedWarp(double periapsisAltitude)
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDeltaTime: 0.02);
        var controller = new SimulationModeController(clock);
        CelestialBody home = system["Homeworld"];

        // Post-deorbit-burn ellipse: apoapsis at the 250 km LEO, periapsis
        // per the scenario; start at apoapsis like the demo does.
        double rAp = home.Radius + 2.5e5;
        double rPe = home.Radius + periapsisAltitude;
        var ellipse = new OrbitalElements(
            (rAp + rPe) / 2.0, (rAp - rPe) / (rAp + rPe), 0.05, 0.0, 0.0, Math.PI, 0.0,
            home.GravitationalParameter);
        var vessel = new Vessel("Icarus", home, ellipse, massKg: 2000.0) { DragArea = 8.0 };
        controller.Register(vessel);

        // Warp to the forced entry.
        long safety = 0;
        while (vessel.Mode == VesselMode.Rails && safety++ < 10_000)
            controller.Advance(1_000_000);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        double entrySimSeconds = clock.CurrentSeconds;

        // Descend under the capped warp. The ship must make monotonic-ish
        // downward progress and land well within an hour of sim time.
        double lastAltitude = vessel.PhysicsPosition.Length - home.Radius;
        double highWaterMark = lastAltitude;
        safety = 0;
        while (vessel.Mode == VesselMode.Physics && safety++ < 400_000)
        {
            controller.Advance(1_000_000);   // clamps to 4 ticks per call
            if (vessel.Mode != VesselMode.Physics)
                break;
            double altitude = vessel.PhysicsPosition.Length - home.Radius;
            highWaterMark = Math.Max(highWaterMark, altitude);
            lastAltitude = altitude;
        }

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        // It never climbed meaningfully above the entry interface.
        Assert.True(highWaterMark < 1.5e5, $"ballooned to {highWaterMark} m");
        double descentSimSeconds = clock.CurrentSeconds - entrySimSeconds;
        Assert.InRange(descentSimSeconds, 10.0, 3600.0);
        // Landed gently thanks to drag, whatever the entry steepness.
        Assert.InRange(vessel.TouchdownSpeed, 0.0, 400.0);
    }

    /// <summary>
    /// The Demo.Phase7 takeoff hop, headless (Noah's UAT round 3: with the
    /// blunt 8 m² drag area, sea-level drag EXCEEDED thrust and the ascent
    /// stalled at ~5 km until the tank ran dry). Nose-first (1 m²) at
    /// 60 kN with a 500 kg fuel floor must punch well out of the dense
    /// atmosphere, arc over, reenter blunt-side, and land again.
    /// </summary>
    [Fact]
    public void TakeoffHop_NoseFirst_ClimbsArcsAndLandsAgain()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDeltaTime: 0.02);
        var controller = new SimulationModeController(clock);
        CelestialBody home = system["Homeworld"];

        // Start landed: gentle drop with the wind, like the demo's arrival.
        Vec3d dropPoint = new(home.Radius + 200.0, 0.0, 0.0);
        Vec3d wind = home.Rotation!.Value.SurfaceVelocityAt(dropPoint);
        var vessel = new Vessel("Icarus", home,
            OrbitalMechanics.FromStateVectors(dropPoint, wind, home.GravitationalParameter, 0.0),
            massKg: 1900.0, exhaustVelocity: 3000.0) { DragArea = 8.0 };
        controller.Register(vessel);
        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, vessel.Mode);

        // Takeoff: nose-first, thrust radially up (tick-rate steering, the
        // demo's convention), cut at the 500 kg floor -> blunt again.
        controller.SwitchToPhysics(vessel);
        vessel.DragArea = 1.0;
        vessel.ThrustNewtons = 60_000.0;
        double maxAltitude = 0.0;
        safety = 0;
        while (vessel.Mode == VesselMode.Physics && safety++ < 400_000)
        {
            if (vessel.ThrustNewtons > 0.0)
            {
                if (vessel.MassKg <= 500.0)
                {
                    vessel.ThrustNewtons = 0.0;
                    vessel.DragArea = 8.0;
                }
                else
                {
                    vessel.ThrustDirection = vessel.PhysicsPosition.Normalized();
                }
            }
            controller.Advance(1_000_000);   // physics-clamped
            if (vessel.Mode == VesselMode.Physics)
                maxAltitude = Math.Max(maxAltitude, vessel.PhysicsPosition.Length - home.Radius);
        }

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        // ~50 km is this capsule's honest ceiling (terminal-balance climb
        // burns (T/m − g) against drag continuously — single-stage capsules
        // do not reach orbit). The regression guarded here is the 5 km
        // blunt-attitude stall.
        Assert.True(maxAltitude > 3.0e4,
            $"hop peaked at {maxAltitude / 1000.0:N1} km — ascent drag still wins");
        Assert.InRange(vessel.TouchdownSpeed, 0.0, 200.0);
    }
}
