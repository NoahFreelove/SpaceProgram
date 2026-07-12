using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 7 acceptance (c), (d), (e): exact-tick forced atmosphere
/// entry, LANDED analytic under warp with exact takeoff, and byte-identical
/// saves with landed and mid-reentry vessels. Every state is reached through
/// the public chokepoint APIs — no test seams.</summary>
public class LandingAndEntryTests
{
    private const string SystemJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Homeworld", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0, "epochAngle": 0.0, "epoch": 0.0 },
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                          "topAltitude": 1.4e5, "composition": "N2/O2" }
        }
      ]
    }
    """;

    private static (StarSystem System, SimClock Clock, SimulationModeController Controller)
        World()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDeltaTime: 0.02);
        var controller = new SimulationModeController(clock);
        return (system, clock, controller);
    }

    /// <summary>Elements whose state at t equals (position, velocity) —
    /// registering a vessel on them inside the atmosphere triggers the
    /// immediate forced-entry event, putting it in PHYSICS at that state
    /// (to Kepler round-trip precision) on the first Advance.</summary>
    private static OrbitalElements ElementsAt(
        CelestialBody parent, in Vec3d position, in Vec3d velocity, double t) =>
        OrbitalMechanics.FromStateVectors(position, velocity, parent.GravitationalParameter, t);

    [Fact]
    public void AtmosphereEntry_ForcesPhysics_AtTheExactScheduledTick_UnderMaxWarp()
    {
        // Acceptance (c): rails orbit dipping to 100 km periapsis (inside
        // the 140 km atmosphere). The controller must schedule the forced
        // entry at exactly the predicted tick, warp must stop ON it to fire
        // it, and the remainder of that Advance call must re-clamp to the
        // physics warp limit.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];

        double rPe = home.Radius + 1.0e5;
        double rAp = 1.0e7;
        var orbit = new OrbitalElements(
            (rPe + rAp) / 2.0, (rAp - rPe) / (rAp + rPe), 0.3, 0.1, 0.2, Math.PI, 0.0,
            home.GravitationalParameter);
        var vessel = new Vessel("Reentry", home, orbit);
        controller.Register(vessel);

        SimTime? predicted = TrajectoryPredictor.NextAtmosphereEntry(home, orbit, clock, clock.Now);
        Assert.NotNull(predicted);
        // The controller scheduled the forced entry at exactly that tick.
        Assert.Equal(predicted!.Value.Ticks, controller.Scheduler.NextEventTime!.Value.Ticks);

        long safety = 0;
        while (vessel.Mode == VesselMode.Rails && safety++ < 10_000)
            controller.Advance(1_000_000);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        // Mid-call re-clamp: at most MaxPhysicsWarpFactor ticks past the event.
        Assert.InRange(clock.TickCount - predicted.Value.Ticks,
            0, SimulationModeController.MaxPhysicsWarpFactor);

        // First-tick-inside semantics of the prediction itself.
        double atEntry = OrbitalMechanics.ToStateVectors(
            orbit, clock.ToSeconds(predicted.Value)).Position.Length;
        double oneBefore = OrbitalMechanics.ToStateVectors(
            orbit, clock.ToSeconds(new SimTime(predicted.Value.Ticks - 1))).Position.Length;
        Assert.True(atEntry < home.AtmosphereTopRadius);
        Assert.True(oneBefore >= home.AtmosphereTopRadius);
    }

    [Fact]
    public void SwitchToRails_IsRejectedInsideTheAtmosphere()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];
        double r = home.Radius + 1.2e5;   // inside the 140 km top
        var vessel = new Vessel("LowFlyer", home, new OrbitalElements(
            r, 1e-4, 0.0, 0.0, 0.0, 0.0, 0.0, home.GravitationalParameter));
        controller.Register(vessel);
        controller.Advance(1);   // immediate forced entry -> physics
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Throws<InvalidOperationException>(() => controller.SwitchToRails(vessel));
    }

    [Fact]
    public void Touchdown_Lands_Warps_AndTakesOff_WithSurfaceVelocity()
    {
        // Acceptance (d): a gentle drop from 500 m (falling with the local
        // wind) -> LANDED; the body-fixed position is bit-identical after
        // long warp; takeoff inherits omega x r exactly.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];

        Vec3d position = new(home.Radius + 500.0, 0.0, 0.0);
        Vec3d wind = home.Rotation!.Value.SurfaceVelocityAt(position);
        var vessel = new Vessel("Lander", home,
            ElementsAt(home, position, wind, 0.0), massKg: 500.0) { DragArea = 4.0 };
        controller.Register(vessel);

        bool touchdownRaised = false;
        controller.Touchdown += v => touchdownRaised = v == vessel;

        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        Assert.True(touchdownRaised);
        // ~500 m of drag-limited fall: impact well under 150 m/s, recorded
        // as the AIR-relative speed (near-vertical drop).
        Assert.InRange(vessel.TouchdownSpeed, 1.0, 150.0);

        Vec3d bodyFixed = vessel.LandedBodyFixedPosition;
        Assert.Equal(home.Radius, bodyFixed.Length, home.Radius * 1e-12);

        // Long warp: the body-fixed point must not move AT ALL.
        for (int i = 0; i < 100; i++)
            controller.Advance(1_000_000);
        Assert.Equal(bodyFixed, vessel.LandedBodyFixedPosition);

        // Takeoff: exactly the rotated surface point moving at omega x r.
        double t = clock.CurrentSeconds;
        Vec3d expectedPosition = home.Rotation!.Value.ToParentRelative(bodyFixed, t);
        Vec3d expectedVelocity = home.Rotation!.Value.SurfaceVelocityAt(expectedPosition);
        controller.SwitchToPhysics(vessel);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Equal(expectedPosition, vessel.PhysicsPosition);
        Assert.Equal(expectedVelocity, vessel.PhysicsVelocity);
    }

    [Fact]
    public void Save_RoundTrips_LandedAndReentryVessels_ByteIdentically()
    {
        // Acceptance (e).
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];

        Vec3d dropPoint = new(home.Radius + 300.0, 0.0, 0.0);
        Vec3d wind = home.Rotation!.Value.SurfaceVelocityAt(dropPoint);
        var lander = new Vessel("Lander", home,
            ElementsAt(home, dropPoint, wind, 0.0), massKg: 500.0) { DragArea = 4.0 };
        controller.Register(lander);
        long safety = 0;
        while (lander.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, lander.Mode);

        double t0 = clock.CurrentSeconds;
        var reentry = new Vessel("Reentry", home,
            ElementsAt(home,
                new Vec3d(home.Radius + 8.0e4, 0.0, 0.0),
                new Vec3d(0.0, 300.0, -7800.0), t0),
            massKg: 1000.0) { DragArea = 10.0 };
        controller.Register(reentry);
        controller.Advance(2);   // forced entry fires, then a couple of drag steps
        Assert.Equal(VesselMode.Physics, reentry.Mode);

        string save1 = SaveGame.Save(system, clock, controller);
        SaveGame.LoadResult loaded = SaveGame.Load(save1);
        string save2 = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller);
        Assert.Equal(save1, save2);

        // Landed state evaluates identically after the round trip, and the
        // loaded system kept its atmosphere/rotation config.
        Vessel loadedLander = loaded.Controller.Vessels[0];
        Assert.Equal(VesselMode.Landed, loadedLander.Mode);
        double t = clock.CurrentSeconds;
        Assert.Equal(lander.AbsolutePosition(t), loadedLander.AbsolutePosition(t));
        Assert.Equal(lander.TouchdownSpeed, loadedLander.TouchdownSpeed);
        Assert.NotNull(loaded.System["Homeworld"].Atmosphere);
        Assert.NotNull(loaded.System["Homeworld"].Rotation);
        Assert.Equal(10.0, loaded.Controller.Vessels[1].DragArea);
    }

    [Fact]
    public void LandedVessel_RidesTheRotation_InParentRelativeSpace()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];

        Vec3d dropPoint = new(home.Radius + 200.0, 0.0, 0.0);
        Vec3d wind = home.Rotation!.Value.SurfaceVelocityAt(dropPoint);
        var vessel = new Vessel("Lander", home,
            ElementsAt(home, dropPoint, wind, 0.0), massKg: 500.0) { DragArea = 4.0 };
        controller.Register(vessel);
        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, vessel.Mode);

        // A quarter sidereal day of warp turns the surface point ~90 deg
        // about the spin axis; the radius stays exact.
        Vec3d before = vessel.ParentRelativeState(clock.CurrentSeconds).Position;
        long remaining = (long)(86164.0 / 4.0 / clock.FixedDeltaTime);
        while (remaining > 0)
            remaining -= controller.Advance(Math.Min(remaining, 1_000_000));
        Vec3d after = vessel.ParentRelativeState(clock.CurrentSeconds).Position;

        Assert.True(Math.Abs(before.Length - after.Length) <= 1e-9 * before.Length);
        double angle = Math.Acos(Math.Clamp(
            Vec3d.Dot(before.Normalized(), after.Normalized()), -1.0, 1.0));
        Assert.True(Math.Abs(angle - Math.PI / 2.0) < 0.01,
            $"surface point turned {angle} rad, expected ~pi/2");
    }
}
