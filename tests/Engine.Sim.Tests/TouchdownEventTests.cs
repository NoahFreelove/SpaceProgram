using System;
using System.Collections.Generic;
using System.Reflection;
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
                          "topAltitude": 1.4e5, "composition": "N2/O2" },
          "children": [
            {
              "name": "Moon", "mu": 4.9048695e12, "radius": 1.7374e6,
              "orbit": { "a": 3.844e8, "e": 0.0, "i": 0.0, "raan": 0.0,
                         "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "rotation": { "period": 2360591.5, "epochAngle": 0.0, "epoch": 0.0 }
            }
          ]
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

    /// <summary>Same gentle-drop shape as <see cref="DropLander"/>, on a
    /// child body instead of the root: no atmosphere is needed for the
    /// forced-physics entry (Phase 7 round 7's <c>PhysicsEntryRadius</c>
    /// applies uniformly, atmosphere or not), only <see cref="moon"/>'s own
    /// rotation for the co-rotating "wind" velocity that keeps the seed
    /// state off the degenerate purely-radial orbit.</summary>
    private static Vessel DropLanderOnMoon(CelestialBody moon, SimulationModeController controller)
        => DropLanderOnMoon(moon, controller, "MoonLander", Vec3d.UnitX);

    /// <summary>The same drop, aimed along an arbitrary unit direction, so a
    /// test can put two landers on ONE body far enough apart that a crater
    /// centred on the first cannot reach the second.</summary>
    private static Vessel DropLanderOnMoon(
        CelestialBody moon, SimulationModeController controller, string name,
        in Vec3d direction)
    {
        Vec3d position = direction * (moon.Radius + 500.0);
        Vec3d wind = moon.Rotation!.Value.SurfaceVelocityAt(position);
        var vessel = new Vessel(name, moon,
            ElementsAt(moon, position, wind, 0.0), massKg: 500.0);
        controller.Register(vessel);
        return vessel;
    }

    private static void AssertBitEqual(double expected, double actual, string what) =>
        Assert.True(
            BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
            $"{what}: expected {expected:R} (bits {BitConverter.DoubleToInt64Bits(expected)}), " +
            $"got {actual:R} (bits {BitConverter.DoubleToInt64Bits(actual)})");

    private static void AssertBitEqual(in Vec3d expected, in Vec3d actual, string what)
    {
        AssertBitEqual(expected.X, actual.X, $"{what}.X");
        AssertBitEqual(expected.Y, actual.Y, $"{what}.Y");
        AssertBitEqual(expected.Z, actual.Z, $"{what}.Z");
    }

    private static void RunUntilLanded(
        SimulationModeController controller, params Vessel[] vessels)
    {
        long safety = 0;
        while (safety++ < 200_000 && Array.Exists(vessels, v => v.Mode != VesselMode.Landed))
            controller.Advance(1);
        foreach (Vessel vessel in vessels)
            Assert.Equal(VesselMode.Landed, vessel.Mode);
    }

    /// <summary>The mode controller's pending transition-event handle for one
    /// vessel — reflection over the private <c>_transitionEvents</c> map,
    /// house pattern (no <c>InternalsVisibleTo</c>), copied from
    /// <c>MuCascadeTests.TransitionHandle</c>: the only way to observe
    /// cancel-then-reschedule by HANDLE identity rather than by a pending
    /// count a coincidental re-schedule would keep equal.</summary>
    private static SimEventHandle? TransitionHandle(SimulationModeController controller, Vessel vessel)
    {
        var map = (Dictionary<Vessel, SimEventHandle>)typeof(SimulationModeController)
            .GetField("_transitionEvents", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(controller)!;
        return map.TryGetValue(vessel, out SimEventHandle? handle) ? handle : null;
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

        // The vessel that TRIGGERED the crater is re-seated by the same
        // AddCrater call, from inside the handler, while the mode controller
        // is still draining its touchdown queue (adversarial find
        // wf_0b509b36-4f3). Without it the lander would stand 500 m — the
        // crater's full depth — above the ground it just excavated.
        Vec3d direction = vessel.LandedBodyFixedPosition.Normalized();
        Assert.Equal(
            home.SurfaceRadiusAt(direction), vessel.LandedBodyFixedPosition.Length, 1e-6);
        Assert.True(home.Radius - vessel.LandedBodyFixedPosition.Length > 400.0,
            $"the lander should have dropped into its own 500 m crater, but sits at " +
            $"{vessel.LandedBodyFixedPosition.Length:R} m against a datum of {home.Radius:R} m");
    }

    [Fact]
    public void Touchdown_HandlerCallsSetMassOnLandedBodysParent_CompletesAndRepredictsOtherVessel()
    {
        // Whole-branch review item 3: the RISKIEST point on the
        // cross-chokepoint reentrancy path the design explicitly permits
        // (PRECISION §44 step 4/5 — BSC -> SMC is the one permitted call
        // direction, never the reverse) is a Touchdown handler calling
        // BodyStateController.SetMass WHILE SimulationModeController is
        // still mid-notification for the very StepBy call that just landed
        // this vessel. Landing happens on a MOON so the mutated body (its
        // parent, Homeworld) has a child (Moon) whose elements the cascade
        // must re-derive from a captured state vector, and a second,
        // unrelated rails vessel orbiting that SAME child — "Watcher",
        // around Moon, whose own elements are untouched by the cascade
        // (Moon's own mu didn't change) — whose scheduled transition can
        // ONLY be cancelled and rescheduled by the final
        // RepredictForBodyChange sweep, not by the direct per-vessel
        // rederivation loop. This is exactly the MoonProber role in
        // MuCascadeTests.SetMass_Bumps_And_Repredicts (same handle-identity
        // observation, copied here), chosen deliberately over a vessel
        // around Homeworld itself so the pin cannot pass "by accident"
        // through the OTHER (direct SetRailsOrbit) rescheduling path.
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody home = system["Homeworld"];
        CelestialBody moon = system["Moon"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);

        Vessel lander = DropLanderOnMoon(moon, controller);

        // A second, unrelated rails vessel around Moon: starts at apoapsis
        // on a ~25 h period so it never transitions during this test's
        // short drop, but its periapsis sits well under Moon's forced-entry
        // radius (and its apoapsis comfortably inside Moon's SOI, both
        // before and after the cascade shrinks it slightly), so Register
        // schedules a REAL transition handle to observe cancel-then
        // -reschedule on.
        var watcherElements = new OrbitalElements(
            1.0e7, 0.9, 0.2, 0.3, 0.4, Math.PI, clock.CurrentSeconds,
            moon.GravitationalParameter);
        var watcher = new Vessel("Watcher", moon, watcherElements, massKg: 1000.0);
        controller.Register(watcher);

        SimEventHandle? oldWatcherHandle = TransitionHandle(controller, watcher);
        Assert.NotNull(oldWatcherHandle);
        Assert.False(oldWatcherHandle!.Cancelled);

        // Small, legal mu delta on the MOON's PARENT — clears all eight
        // pre-mutation checks trivially: Homeworld's recomputed SOI only
        // grows, Moon's apoapsis and Watcher's apoapsis both stay
        // comfortably inside their (slightly shrunk, for Moon's) recomputed
        // spheres, and the just-landed vessel is already VesselMode.Landed
        // (mu-blind, excluded from every check) by the time this handler
        // runs.
        double newHomeMu = home.GravitationalParameter * 1.0001;
        controller.Touchdown += args => bodies.SetMass(args.Body.Parent!, newHomeMu);

        long safety = 0;
        while (lander.Mode != VesselMode.Landed && safety++ < 200_000)
            controller.Advance(1);

        Assert.Equal(VesselMode.Landed, lander.Mode);
        Assert.Equal(1, bodies.Generation);

        Assert.Equal(newHomeMu, home.GravitationalParameter);
        Assert.Equal(newHomeMu, moon.Orbit!.Value.GravitationalParameter);

        Assert.True(oldWatcherHandle.Cancelled,
            "the reentrant SetMass cascade did not cancel the other vessel's pending transition");
        SimEventHandle? freshWatcherHandle = TransitionHandle(controller, watcher);
        Assert.NotNull(freshWatcherHandle);
        Assert.NotSame(oldWatcherHandle, freshWatcherHandle);
        Assert.False(freshWatcherHandle!.Cancelled);

        // No corruption left behind: a subsequent Advance still propagates
        // normally (watcher stays on rails — its period is far longer than
        // anything advanced here).
        controller.Advance(1000);
        Assert.Equal(VesselMode.Rails, watcher.Mode);
    }

    // ---- AddCrater re-seats LANDED vessels (adversarial find wf_0b509b36-4f3)

    /// <summary>Addendum A11's reference-class bolide, at the finding's exact
    /// numbers: 2.5e15 kg at 7900 m/s against g = 9.81 m/s² gives a crater of
    /// radius ≈29.8 km and depth ≈6.0 km — so a vessel standing at the impact
    /// point ends up SIX KILOMETRES above its own crater floor unless the
    /// engine re-seats it.</summary>
    private static Crater Bolide(in Vec3d direction) =>
        CraterScaling.FromImpact(direction, 2.5e15, 7900.0, 9.81);

    [Fact]
    public void AddCrater_ReseatsTheLandedVesselOntoTheNewSurface()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody moon = system["Moon"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        Vessel lander = DropLanderOnMoon(moon, controller);
        RunUntilLanded(controller, lander);

        Vec3d direction = lander.LandedBodyFixedPosition.Normalized();
        double touchdownSpeed = lander.TouchdownSpeed;
        QuatD orientation = lander.LandedBodyFixedOrientation;
        double surfaceBefore = moon.SurfaceRadiusAt(direction);

        bodies.AddCrater(moon, Bolide(direction));

        double surfaceAfter = moon.SurfaceRadiusAt(direction);
        Assert.True(surfaceBefore - surfaceAfter > 5.0e3,
            $"the crater floor should be kilometres down: {surfaceBefore:R} -> {surfaceAfter:R} m");
        // The seat is EXACTLY the construction the engine performs — direction
        // preserved bit-for-bit, radius read from the surface of record. (The
        // Length of that product is the radius to within one ulp, not bit-for-
        // bit: ‖Normalized()‖ is 1 − 1ulp for almost every direction, so a
        // length-equality pin would be asserting a property FP64 cannot
        // deliver. The physical pin is below.)
        AssertBitEqual(direction * surfaceAfter, lander.LandedBodyFixedPosition, "reseated");
        Assert.Equal(surfaceAfter, lander.LandedBodyFixedPosition.Length, 1e-6);
        // Everything else about the landing is history and must survive.
        AssertBitEqual(touchdownSpeed, lander.TouchdownSpeed, "TouchdownSpeed");
        Assert.Equal(orientation, lander.LandedBodyFixedOrientation);
        Assert.Equal(VesselMode.Landed, lander.Mode);
        Assert.Same(moon, lander.Parent);
    }

    [Fact]
    public void AddCrater_DoesNotDisturbLandedVesselsOutsideTheCrater()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody moon = system["Moon"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        Vessel near = DropLanderOnMoon(moon, controller);
        // 90° away: the bolide's ≈29.8 km radius subtends ≈0.98° on a
        // 1737.4 km moon, so this one is far outside its extent.
        Vessel far = DropLanderOnMoon(moon, controller, "FarLander", Vec3d.UnitZ);
        RunUntilLanded(controller, near, far);
        Assert.Equal(2, controller.ReseatLandedVessels(moon));   // both are in scope

        Vec3d farDirectionBefore = far.LandedBodyFixedPosition.Normalized();
        Vec3d farBefore = far.LandedBodyFixedPosition;
        double farSpeedBefore = far.TouchdownSpeed;

        bodies.AddCrater(moon, Bolide(near.LandedBodyFixedPosition.Normalized()));

        // The re-seat is unconditional, so the far lander IS rewritten — but
        // onto the surface under IT, which the crater did not move. The
        // surface radius there is bit-identical (asserted below), so the whole
        // rewrite is the normalize-then-scale round trip: an angular change of
        // order 1e-16 and a positional one under a nanometre, against the
        // ≈6 km the near lander drops. A crater raises and lowers ground; it
        // never slides anything sideways.
        Vec3d farDirectionAfter = far.LandedBodyFixedPosition.Normalized();
        Assert.True((farDirectionAfter - farDirectionBefore).Length < 1.0e-15,
            $"the far lander's body-fixed direction rotated by " +
            $"{(farDirectionAfter - farDirectionBefore).Length:R} rad");
        Assert.True((far.LandedBodyFixedPosition - farBefore).Length < 1.0e-9,
            $"the far lander moved {(far.LandedBodyFixedPosition - farBefore).Length:R} m for a " +
            "crater 90° away");
        AssertBitEqual(moon.Radius, moon.SurfaceRadiusAt(farDirectionBefore),
            "surface under the far lander");
        AssertBitEqual(farSpeedBefore, far.TouchdownSpeed, "FarLander TouchdownSpeed");
        // ...and the near one did move, so the fixture is actually exercising
        // the crater rather than a body nothing happened to.
        Assert.True((near.LandedBodyFixedPosition.Length - moon.Radius) < -5.0e3,
            "the near lander should have dropped into the crater");
    }

    [Fact]
    public void ReseatLandedVessels_IgnoresOtherBodiesAndNonLandedVessels()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = World();
        CelestialBody moon = system["Moon"], home = system["Homeworld"];
        var bodies = new BodyStateController(system, clock, controller, 0UL);
        Vessel moonLander = DropLanderOnMoon(moon, controller);
        Vessel homeLander = DropLander(system, home, controller);
        RunUntilLanded(controller, moonLander, homeLander);
        Assert.Equal(2, controller.ReseatLandedVessels(moon) + controller.ReseatLandedVessels(home));

        Vec3d homeBefore = homeLander.LandedBodyFixedPosition;
        bodies.AddCrater(moon, Bolide(moonLander.LandedBodyFixedPosition.Normalized()));

        // A vessel landed on a DIFFERENT body is out of scope by parent —
        // bit-identical, not merely undisturbed.
        AssertBitEqual(homeBefore, homeLander.LandedBodyFixedPosition, "Homeworld lander");

        // A rails vessel around the cratered body has no landed seat to move,
        // so it is skipped rather than counted.
        var orbiter = new Vessel("Orbiter", moon, ElementsAt(
            moon, new Vec3d(moon.Radius + 1.0e6, 0.0, 0.0),
            new Vec3d(0.0, Math.Sqrt(moon.GravitationalParameter / (moon.Radius + 1.0e6)), 0.0),
            clock.CurrentSeconds), massKg: 1000.0);
        controller.Register(orbiter);
        OrbitalElements orbitBefore = orbiter.Orbit;
        Assert.Equal(1, controller.ReseatLandedVessels(moon));   // the lander, not the orbiter
        Assert.Equal(orbitBefore, orbiter.Orbit);
        Assert.Equal(VesselMode.Rails, orbiter.Mode);
        Assert.Throws<ArgumentNullException>(() => controller.ReseatLandedVessels(null!));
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
