using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 6 round 7 acceptance: the engine moves vessels between RAILS and
/// PHYSICS on its own (PRECISION.md §38). Terra has air and an explicit
/// physics altitude; Luna is airless and takes the default rule; Ceres
/// overrides it to something deliberately unlike either.
/// </summary>
public class AutoModeSwitchingTests
{
    private const string SystemJson = """
        {
          "name": "Helios", "mu": 1.32712440018e20, "radius": 6.96e8,
          "children": [
            {
              "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
              "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                              "topAltitude": 1.4e5, "composition": "N2/O2" },
              "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0,
                         "raan": 0.0, "argPe": 1.79, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "children": [
                {
                  "name": "Luna", "mu": 4.9048695e12, "radius": 1.7374e6,
                  "orbit": { "a": 3.844e8, "e": 0.0549, "i": 0.0898,
                             "raan": 2.18, "argPe": 5.55, "meanAnomalyAtEpoch": 2.36, "epoch": 0.0 }
                },
                {
                  "name": "Ceres", "mu": 6.26325e10, "radius": 4.73e5,
                  "physicsAltitude": 250000.0,
                  "orbit": { "a": 2.0e8, "e": 0.01, "i": 0.0,
                             "raan": 0.0, "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 }
                }
              ]
            }
          ]
        }
        """;

    private static (StarSystem System, SimClock Clock, SimulationModeController Controller)
        Setup(double fixedDt = 0.02)
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDt);
        return (system, clock, new SimulationModeController(clock));
    }

    /// <summary>An orbit whose periapsis sits below Terra's physics altitude
    /// and whose apoapsis is far above it — one crossing per pass.</summary>
    private static OrbitalElements GrazingOrbit(
        CelestialBody terra, double periapsisRadius, double meanAnomalyAtEpoch = Math.PI)
    {
        double apoapsis = 1.2e7;
        double a = (periapsisRadius + apoapsis) / 2.0;
        double e = (apoapsis - periapsisRadius) / (apoapsis + periapsisRadius);
        // Default M = π is apoapsis, so the vessel descends toward the
        // crossing; the warp-equality tests start 0.6 rad short of periapsis
        // instead, purely so the 1× run does not take a million ticks.
        return new OrbitalElements(a, e, 0.0, 0.0, 0.0, meanAnomalyAtEpoch, 0.0,
            terra.GravitationalParameter);
    }

    // ---- (e) where the threshold comes from ---------------------------------

    [Fact]
    public void PhysicsAltitude_ComesFromJson_ThenAir_ThenTheDefaultFraction()
    {
        (StarSystem system, _, _) = Setup();

        // Explicit JSON wins.
        Assert.Equal(250_000.0, system["Ceres"].PhysicsAltitude);
        // A body with air uses its atmosphere top — the boundary rails
        // already could not cross (Phase 7).
        Assert.Equal(1.4e5, system["Terra"].PhysicsAltitude);
        // Airless: 2% of the radius, scale-free.
        Assert.Equal(0.02 * 1.7374e6, system["Luna"].PhysicsAltitude, 9);
        Assert.Equal(CelestialBody.DefaultPhysicsAltitudeFraction * 1.7374e6,
            system["Luna"].PhysicsAltitude, 9);
    }

    [Fact]
    public void EntryAndExitRadii_StraddleTheThresholdWithHysteresis()
    {
        (StarSystem system, _, _) = Setup();
        CelestialBody terra = system["Terra"];

        Assert.Equal(terra.Radius + 1.4e5, terra.PhysicsEntryRadius, 6);
        Assert.Equal(terra.Radius + 1.4e5 * CelestialBody.PhysicsExitMargin,
            terra.PhysicsExitRadius, 6);
        Assert.True(terra.PhysicsExitRadius > terra.PhysicsEntryRadius);
    }

    // ---- (a) exact-tick entry, warp-independent -----------------------------

    /// <summary>Advances to EXACTLY <paramref name="targetTick"/> using at
    /// most <paramref name="warp"/> per call. Advance never overshoots what
    /// it is asked for, so capping each request at the remaining distance
    /// lands on the tick regardless of warp.</summary>
    private static void AdvanceTo(
        SimulationModeController controller, SimClock clock, long targetTick, long warp)
    {
        while (clock.TickCount < targetTick)
            controller.Advance(Math.Min(warp, targetTick - clock.TickCount));
    }

    private static (VesselMode Mode, Vec3d Position, Vec3d Velocity) RunToTick(
        long targetTick, long warp)
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Probe", terra,
            GrazingOrbit(terra, terra.Radius + 1.0e5, 2.0 * Math.PI - 0.6),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        AdvanceTo(controller, clock, targetTick, warp);
        return (vessel.Mode, vessel.PhysicsPosition, vessel.PhysicsVelocity);
    }

    /// <summary>
    /// Acceptance (a): warp cannot step over the crossing. The strong form —
    /// not "the entry tick matches" but "the whole trajectory afterwards is
    /// bit-identical", which is what an exact-tick event actually buys.
    /// A single 1e6× jump spans the crossing that 1× walks up to tick by tick.
    /// </summary>
    [Fact]
    public void ForcedEntry_ProducesABitIdenticalTrajectory_AtAnyWarp()
    {
        // The analytic crossing, from the same predictor the controller uses.
        (StarSystem system, SimClock clock, _) = Setup();
        CelestialBody terra = system["Terra"];
        OrbitalElements orbit = GrazingOrbit(terra, terra.Radius + 1.0e5, 2.0 * Math.PI - 0.6);
        SimTime entry = TrajectoryPredictor.NextRadiusCrossing(
            terra, orbit, clock, clock.Now, terra.PhysicsEntryRadius)
            ?? throw new InvalidOperationException("the test orbit must cross the threshold");
        Assert.True(entry.Ticks > 0);

        long target = entry.Ticks + 500;
        (VesselMode modeOne, Vec3d posOne, Vec3d velOne) = RunToTick(target, 1);
        (VesselMode modeMillion, Vec3d posMillion, Vec3d velMillion) = RunToTick(target, 1_000_000);

        Assert.Equal(VesselMode.Physics, modeOne);
        Assert.Equal(modeOne, modeMillion);
        Assert.Equal(posOne, posMillion);        // bitwise: Vec3d is a record struct
        Assert.Equal(velOne, velMillion);
    }

    /// <summary>The crossing tick itself: at 1× the vessel is still on rails
    /// the tick before, and in physics on it.</summary>
    [Fact]
    public void ForcedEntry_FiresOnThePredictedTick()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        OrbitalElements orbit = GrazingOrbit(terra, terra.Radius + 1.0e5, 2.0 * Math.PI - 0.6);
        SimTime entry = TrajectoryPredictor.NextRadiusCrossing(
            terra, orbit, clock, clock.Now, terra.PhysicsEntryRadius)!.Value;
        var vessel = new Vessel("Probe", terra, orbit, massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        AdvanceTo(controller, clock, entry.Ticks - 1, 1000);
        Assert.Equal(VesselMode.Rails, vessel.Mode);

        AdvanceTo(controller, clock, entry.Ticks, 1);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
    }

    [Fact]
    public void ForcedEntry_LeavesTheVesselAtOrInsideTheThreshold()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        OrbitalElements orbit = GrazingOrbit(terra, terra.Radius + 1.0e5, 2.0 * Math.PI - 0.6);
        SimTime entry = TrajectoryPredictor.NextRadiusCrossing(
            terra, orbit, clock, clock.Now, terra.PhysicsEntryRadius)!.Value;
        var vessel = new Vessel("Probe", terra, orbit, massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        AdvanceTo(controller, clock, entry.Ticks, 1_000_000);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.PhysicsPosition.Length <= terra.PhysicsEntryRadius,
            $"entered at r={vessel.PhysicsPosition.Length:N0}, threshold {terra.PhysicsEntryRadius:N0}");
    }

    // ---- (b) hysteresis: one entry per pass ---------------------------------

    /// <summary>
    /// Acceptance (b): a grazing orbit must not flip modes repeatedly at the
    /// boundary. Without the exit margin, entry and exit alternate every few
    /// ticks while the vessel skims the threshold.
    /// </summary>
    [Fact]
    public void GrazingPass_SwitchesOnceInAndOnceOut()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        // Periapsis just 2 km below the threshold: the shallowest possible dip.
        var vessel = new Vessel("Grazer", terra,
            GrazingOrbit(terra, terra.PhysicsEntryRadius - 2000.0),
            massKg: 1000.0, exhaustVelocity: 3000.0)
        {
            DragArea = 0.0,   // no drag: the pass must be survivable
        };
        controller.Register(vessel);

        VesselMode previous = vessel.Mode;
        int transitions = 0;
        for (int i = 0; i < 400_000; i++)
        {
            controller.Advance(vessel.Mode == VesselMode.Physics ? 100 : 10_000);
            if (vessel.Mode != previous)
            {
                transitions++;
                previous = vessel.Mode;
            }
            if (transitions >= 2 && vessel.Mode == VesselMode.Rails)
                break;
        }

        Assert.Equal(2, transitions);          // in, then out — no chatter
        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.True(vessel.Orbit.PeriapsisRadius < terra.PhysicsEntryRadius);
    }

    // ---- (c) the round trip is lossless ------------------------------------

    /// <summary>
    /// Acceptance (c): Phase 4's rails→physics→rails fidelity, but driven by
    /// the engine instead of by a keypress. A coasting vessel that dips
    /// through the band comes back out on the same conic it went in on.
    /// </summary>
    [Fact]
    public void AutoRoundTrip_WithZeroThrust_PreservesTheOrbit()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        OrbitalElements original = GrazingOrbit(terra, terra.PhysicsEntryRadius - 5000.0);
        var vessel = new Vessel("Coaster", terra, original,
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        bool sawPhysics = false;
        for (int i = 0; i < 400_000; i++)
        {
            controller.Advance(vessel.Mode == VesselMode.Physics ? 100 : 10_000);
            if (vessel.Mode == VesselMode.Physics) sawPhysics = true;
            else if (sawPhysics) break;
        }

        Assert.True(sawPhysics);
        Assert.Equal(VesselMode.Rails, vessel.Mode);

        OrbitalElements after = vessel.Orbit;
        Assert.Equal(original.SemiMajorAxis, after.SemiMajorAxis, 1e-9 * original.SemiMajorAxis);
        Assert.Equal(original.Eccentricity, after.Eccentricity, 1e-9);
        Assert.Equal(original.Inclination, after.Inclination, 1e-9);
    }

    // ---- (d) thrust implies physics ----------------------------------------

    /// <summary>
    /// Acceptance (d): rails is an analytic conic and cannot represent a
    /// burn, so commanding thrust switches at that very tick — this is the
    /// trigger that removes the P press.
    /// </summary>
    [Fact]
    public void ThrustOnRails_SwitchesToPhysicsOnTheTickItIsCommanded()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Burner", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);
        controller.Register(vessel);

        controller.Advance(1);
        Assert.Equal(VesselMode.Rails, vessel.Mode);

        vessel.ThrustDirection = Vec3d.UnitX;
        vessel.ThrustNewtons = 5000.0;
        long tickBefore = clock.TickCount;
        controller.Advance(1);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Equal(tickBefore + 1, clock.TickCount);
    }

    /// <summary>...and when the burn ends the engine takes it back, which is
    /// the other half of not pressing P.</summary>
    [Fact]
    public void WhenTheBurnEnds_TheEngineReturnsTheVesselToRails()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Burner", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);
        controller.Register(vessel);

        vessel.ThrustDirection = Vec3d.UnitX;
        vessel.ThrustNewtons = 5000.0;
        for (int i = 0; i < 50; i++) controller.Advance(1);
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.ModeIsEngineManaged);

        vessel.ThrustNewtons = 0.0;
        controller.Advance(1);

        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    // ---- (g) authority: the engine never overrules a caller ----------------

    /// <summary>
    /// A manual <see cref="SimulationModeController.SwitchToPhysics"/> means
    /// the caller wants physics. The engine must not take it back at the next
    /// tick — that would make the call useless and break every demo that
    /// flies manually.
    /// </summary>
    [Fact]
    public void ManualPhysics_IsNotTakenBackByTheEngine()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Flown", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);
        controller.Register(vessel);

        controller.SwitchToPhysics(vessel);
        Assert.False(vessel.ModeIsEngineManaged);

        for (int i = 0; i < 500; i++) controller.Advance(1);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
    }

    [Fact]
    public void SwitchingBackToRailsManually_HandsOwnershipToTheEngineAgain()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Flown", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);
        controller.Register(vessel);

        controller.SwitchToPhysics(vessel);
        Assert.False(vessel.ModeIsEngineManaged);
        controller.SwitchToRails(vessel);

        Assert.True(vessel.ModeIsEngineManaged);
    }

    /// <summary>
    /// Below the threshold a manual return to rails is refused by name rather
    /// than silently undone next tick — the stateless alternative to
    /// remembering that the caller asked (§38).
    /// </summary>
    [Fact]
    public void ManualRailsBelowTheThreshold_IsRefusedByName()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("Lander", luna, new OrbitalElements(
            luna.Radius + 20_000.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            luna.GravitationalParameter), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);

        var error = Assert.Throws<InvalidOperationException>(() => controller.SwitchToRails(vessel));
        Assert.Contains("physics altitude", error.Message);
        Assert.Equal(VesselMode.Physics, vessel.Mode);

        // ...and turning the policy off is exactly the documented override.
        controller.AutoModeSwitching = false;
        controller.SwitchToRails(vessel);
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    /// <summary>With the policy off, nothing switches by itself — the
    /// pre-round-7 behaviour, except for Phase 7's atmosphere forcing, which
    /// was never optional.</summary>
    [Fact]
    public void WithThePolicyOff_NothingSwitchesOnItsOwn()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        controller.AutoModeSwitching = false;
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("Skimmer", luna, new OrbitalElements(
            luna.Radius + 10_000.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            luna.GravitationalParameter), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        vessel.ThrustDirection = Vec3d.UnitX;
        vessel.ThrustNewtons = 100.0;
        for (int i = 0; i < 100; i++) controller.Advance(1);

        Assert.Equal(VesselMode.Rails, vessel.Mode);   // deep inside the band, thrusting
    }

    /// <summary>Airless bodies get the same treatment: Luna's default
    /// threshold is 34.7 km, and a 10 km orbit is inside it.</summary>
    [Fact]
    public void AirlessBody_ForcesPhysicsFromItsDefaultThreshold()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("LowOrbit", luna, new OrbitalElements(
            luna.Radius + 10_000.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            luna.GravitationalParameter), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        controller.Advance(1);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.ModeIsEngineManaged);
    }

    // ---- (f) determinism and persistence -----------------------------------

    /// <summary>Invariant 6 still holds with the policy on: the same scripted
    /// run twice is bit-identical, transitions and all.</summary>
    [Fact]
    public void AutoSwitchedRun_IsBitIdenticalWhenRepeated()
    {
        static List<(long Tick, VesselMode Mode, Vec3d Position)> Run()
        {
            (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
            CelestialBody terra = system["Terra"];
            var vessel = new Vessel("Probe", terra,
                GrazingOrbit(terra, terra.PhysicsEntryRadius - 5000.0),
                massKg: 1000.0, exhaustVelocity: 3000.0);
            controller.Register(vessel);

            var log = new List<(long, VesselMode, Vec3d)>();
            VesselMode previous = vessel.Mode;
            for (int i = 0; i < 4000; i++)
            {
                controller.Advance(vessel.Mode == VesselMode.Physics ? 100 : 10_000);
                if (vessel.Mode != previous)
                {
                    log.Add((clock.TickCount, vessel.Mode,
                        vessel.Mode == VesselMode.Physics
                            ? vessel.PhysicsPosition : Vec3d.Zero));
                    previous = vessel.Mode;
                }
            }
            return log;
        }

        List<(long, VesselMode, Vec3d)> first = Run();
        List<(long, VesselMode, Vec3d)> second = Run();

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    /// <summary>
    /// Mode ownership survives a reload. Without it, a deliberately-flown
    /// vessel would come back engine-managed and be pulled onto rails —
    /// the same divergence Phase 5 exists to prevent.
    /// </summary>
    [Fact]
    public void ModeAuthority_SurvivesSaveAndLoad()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var flown = new Vessel("Flown", terra, new OrbitalElements(
            6.771e6, 0.01, 0.2, 0.3, 0.7, 0.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);
        var managed = new Vessel("Managed", terra, new OrbitalElements(
            7.0e6, 0.01, 0.2, 0.3, 0.7, 1.0, 0.0, terra.GravitationalParameter),
            massKg: 2000.0, exhaustVelocity: 9000.0);
        controller.Register(flown);
        controller.Register(managed);
        controller.SwitchToPhysics(flown);

        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller));

        Vessel loadedFlown = loaded.Controller.Vessels[0];
        Vessel loadedManaged = loaded.Controller.Vessels[1];
        Assert.False(loadedFlown.ModeIsEngineManaged);
        Assert.True(loadedManaged.ModeIsEngineManaged);

        // And the reloaded manual vessel is still not taken back.
        for (int i = 0; i < 200; i++) loaded.Controller.Advance(1);
        Assert.Equal(VesselMode.Physics, loadedFlown.Mode);
    }

    // ---- (g) LANDED is untouched -------------------------------------------

    /// <summary>A landed vessel is below every threshold by definition;
    /// automatic switching must leave it alone — takeoff stays deliberate.</summary>
    [Fact]
    public void LandedVessels_AreLeftAlone()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        // An impact ellipse: apoapsis 20 km up, periapsis 100 km below the
        // surface, started at apoapsis so it descends and touches down.
        double apoapsis = luna.Radius + 2.0e4;
        double periapsis = luna.Radius - 1.0e5;
        var vessel = new Vessel("Lander", luna, new OrbitalElements(
            (apoapsis + periapsis) / 2.0,
            (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, 0.0,
            luna.GravitationalParameter), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        for (int i = 0; i < 200_000 && vessel.Mode != VesselMode.Landed; i++)
            controller.Advance(4);
        Assert.Equal(VesselMode.Landed, vessel.Mode);

        // Thrust while landed does NOT auto-take-off.
        vessel.ThrustDirection = Vec3d.UnitY;
        vessel.ThrustNewtons = 50_000.0;
        for (int i = 0; i < 100; i++) controller.Advance(1);

        Assert.Equal(VesselMode.Landed, vessel.Mode);
    }
}
