using System;
using System.Collections.Generic;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13a Task 7 (design record §3.4, addendum decision A9):
/// <see cref="SimulationModeController.Touchdown"/>'s upgrade from
/// <c>Action&lt;Vessel&gt;</c> to <c>Action&lt;TouchdownEventArgs&gt;</c> —
/// the engine reports the physics numbers of a touchdown and decides
/// nothing about consequences. Queued while vessels are stepped, raised
/// only after every vessel's state (and the SOI safety net) is settled at
/// the end of <c>StepBy</c>, which is what makes it safe for a handler to
/// call <see cref="BodyStateController"/> mutators without re-entering a
/// mid-step controller. World setup mirrors
/// <see cref="LandingAndEntryTests"/>'s gentle-drop-with-the-wind scenario.
/// </summary>
public class TouchdownEventTests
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

    /// <summary>Same construction LandingAndEntryTests uses: elements whose
    /// state at t is exactly (position, velocity).</summary>
    private static OrbitalElements ElementsAt(
        CelestialBody parent, in Vec3d position, in Vec3d velocity, double t) =>
        OrbitalMechanics.FromStateVectors(position, velocity, parent.GravitationalParameter, t);

    private static Vessel DropLander(
        StarSystem system, CelestialBody home, SimulationModeController controller)
    {
        Vec3d position = new(home.Radius + 500.0, 0.0, 0.0);
        Vec3d wind = home.Rotation!.Value.SurfaceVelocityAt(position);
        var vessel = new Vessel("Lander", home,
            ElementsAt(home, position, wind, 0.0), massKg: 500.0) { DragArea = 4.0 };
        controller.Register(vessel);
        return vessel;
    }

    [Fact]
    public void Touchdown_FiresExactlyOnce_WithExactPhysicsNumbers()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];
        Vessel vessel = DropLander(system, home, controller);

        var raised = new List<TouchdownEventArgs>();
        controller.Touchdown += args => raised.Add(args);

        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        Assert.Single(raised);
        TouchdownEventArgs args1 = raised[0];

        // Correct vessel and body.
        Assert.Same(vessel, args1.Vessel);
        Assert.Same(home, args1.Body);

        // Direction is the SAME Normalized() call the engine performs on
        // the landed body-fixed position — exact, not approximate.
        Assert.Equal(vessel.LandedBodyFixedPosition.Normalized(), args1.BodyFixedDirection);
        Assert.Equal(1.0, args1.BodyFixedDirection.Length, 1e-12);

        // Exact-double asserts: same values the vessel itself recorded.
        Assert.Equal(vessel.TouchdownSpeed, args1.TouchdownSpeed);
        Assert.Equal(vessel.MassKg, args1.VesselMassKg);

        // Warp-1 stepping (Advance(1) per iteration) never splits a chunk,
        // so the tick the touchdown was detected at is exactly the clock's
        // tick count the instant the loop observed VesselMode.Landed.
        Assert.Equal(new SimTime(clock.TickCount), args1.Tick);
    }

    [Fact]
    public void Touchdown_HandlerMayAddCraterInline_WithoutThrowing_GenerationBumps()
    {
        // Proves the post-settlement placement is safe: a Touchdown handler
        // calling a BodyStateController mutator mid-notification must not
        // re-enter SimulationModeController while it is still stepping.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];
        Vessel vessel = DropLander(system, home, controller);
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        Assert.Equal(0, bodies.Generation);
        controller.Touchdown += args =>
            bodies.AddCrater(args.Body, new Crater(args.BodyFixedDirection, 1000.0, 500.0, 100.0));

        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        Assert.Equal(1, bodies.Generation);
        Assert.Single(home.Craters);
    }

    [Fact]
    public void Touchdown_NeverFires_WhenNothingLands()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];

        // Circular orbit well above the atmosphere top: stays on rails for
        // every one of the many steps below, so nothing ever lands.
        double r = home.AtmosphereTopRadius + 5.0e5;
        double v = Math.Sqrt(home.GravitationalParameter / r);
        var vessel = new Vessel("Orbiter", home,
            ElementsAt(home, new Vec3d(r, 0.0, 0.0), new Vec3d(0.0, v, 0.0), 0.0),
            massKg: 1000.0);
        controller.Register(vessel);

        int touchdowns = 0;
        controller.Touchdown += _ => touchdowns++;

        for (int i = 0; i < 2000; i++)
            controller.Advance(1000);

        Assert.Equal(0, touchdowns);
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    [Fact]
    public void Touchdown_HandlerException_PropagatesAndDoesNotLeaveStaleQueueEntries()
    {
        // Self-review adversarial pin (Task 7): a throwing handler must not
        // be caught (deterministic propagation), and the internal queue must
        // not survive the throw to double-fire on a LATER, unrelated
        // touchdown. Two vessels: "First" sits 2 m above the surface (lands
        // almost immediately) and throws from its handler; "Second" is the
        // standard 500 m drop (lands much later, in a different StepBy
        // call). If the queue weren't cleared defensively, First's entry
        // could resurface when Second's touchdown drains.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];

        Vec3d firstPoint = new(home.Radius + 2.0, 0.0, 0.0);
        Vec3d firstWind = home.Rotation!.Value.SurfaceVelocityAt(firstPoint);
        var first = new Vessel("First", home,
            ElementsAt(home, firstPoint, firstWind, 0.0), massKg: 1000.0);
        controller.Register(first);
        Vessel second = DropLander(system, home, controller);

        var firedFor = new List<string>();
        controller.Touchdown += args =>
        {
            firedFor.Add(args.Vessel.Name);
            if (args.Vessel.Name == "First")
                throw new InvalidOperationException("adversarial: throws on First's touchdown");
        };

        bool threw = false;
        long safety = 0;
        while (first.Mode != VesselMode.Landed && safety++ < 1000)
        {
            try { controller.Advance(1); }
            catch (InvalidOperationException) { threw = true; break; }
        }
        Assert.True(threw, "handler exception did not propagate out of Advance");
        Assert.Equal(VesselMode.Landed, first.Mode);   // state settled BEFORE the throw
        Assert.Equal(["First"], firedFor);

        safety = 0;
        while (second.Mode != VesselMode.Landed && safety++ < 100_000)
            controller.Advance(1);

        Assert.Equal(VesselMode.Landed, second.Mode);
        // First must not reappear: exactly one notification each, in order.
        // ("Lander" is DropLander's vessel name, i.e. "Second" in this test's
        // own vocabulary.)
        Assert.Equal(["First", "Lander"], firedFor);
    }
}
