using System;
using System.Collections.Generic;
using System.IO;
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
                  "name": "Aeris", "mu": 3.5e13, "radius": 3.0e6,
                  "physicsAltitude": 300000.0,
                  "atmosphere": { "seaLevelDensity": 0.5, "scaleHeight": 9000.0,
                                  "topAltitude": 1.0e5, "composition": "CO2" },
                  // "a" 1.2e8 (was 1.2e9, putting apoapsis past Terra's SOI —
                  // the Phase 11 validator now catches it). Only Aeris's own
                  // radius/mu/physicsAltitude/atmosphere matter to these
                  // tests; its distance from Terra just needs to be inside
                  // Terra's SOI and clear of Luna's and Ceres's.
                  "orbit": { "a": 1.2e8, "e": 0.01, "i": 0.0,
                             "raan": 0.0, "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 }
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

    /// <summary>Guards <see cref="SystemJson"/>, which backs every test in
    /// this class via <see cref="Setup"/>: a future edit that reintroduces
    /// an invalid orbit (or even a warning-level one, e.g. a sibling SOI
    /// overlap) fails loudly here instead of silently (Phase 11 review,
    /// finding 2).</summary>
    [Fact]
    public void SystemJson_FixtureIsValidatorClean() =>
        Assert.Empty(StarSystem.Validate(SystemJson).Issues);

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

    /// <summary>
    /// The crossing tick, pinned WITHOUT asking the predictor where it is —
    /// the first version compared the controller against the very function it
    /// calls, which agrees with itself by construction (review wf_a03022bb).
    /// Here the property is physical: on the entry tick the vessel is at or
    /// below the threshold, and one tick earlier it was not.
    /// </summary>
    [Fact]
    public void ForcedEntry_FiresOnTheFirstTickAtOrBelowTheThreshold()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        OrbitalElements orbit = GrazingOrbit(terra, terra.Radius + 1.0e5, 2.0 * Math.PI - 0.6);
        var vessel = new Vessel("Probe", terra, orbit, massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        long entryTick = -1;
        for (int i = 0; i < 80_000 && entryTick < 0; i++)
        {
            controller.Advance(1);
            if (vessel.Mode == VesselMode.Physics) entryTick = clock.TickCount;
        }
        Assert.True(entryTick > 0);

        // Evaluate the ORIGINAL conic either side of the tick the controller
        // chose. This never consults TrajectoryPredictor.
        double rAtEntry = OrbitalMechanics.ToStateVectors(
            orbit, clock.ToSeconds(new SimTime(entryTick))).Position.Length;
        double rBefore = OrbitalMechanics.ToStateVectors(
            orbit, clock.ToSeconds(new SimTime(entryTick - 1))).Position.Length;

        Assert.True(rAtEntry <= terra.PhysicsEntryRadius,
            $"fired at r = {rAtEntry:N0} m, above the threshold {terra.PhysicsEntryRadius:N0} m");
        Assert.True(rBefore > terra.PhysicsEntryRadius,
            $"one tick earlier r was already {rBefore:N0} m — the entry fired late");
    }

    /// <summary>
    /// The feature must work more than once. Deleting the re-arm after an exit
    /// was invisible to the first version of this suite, because every test
    /// watched a single pass (review wf_a03022bb).
    /// </summary>
    [Fact]
    public void AfterAnAutoExit_TheNextPassEntersAgain()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Cycler", terra,
            GrazingOrbit(terra, terra.PhysicsEntryRadius - 5000.0),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        VesselMode previous = vessel.Mode;
        int entries = 0;
        for (int i = 0; i < 800_000 && entries < 2; i++)
        {
            controller.Advance(vessel.Mode == VesselMode.Physics ? 100 : 10_000);
            if (vessel.Mode != previous)
            {
                if (vessel.Mode == VesselMode.Physics) entries++;
                previous = vessel.Mode;
            }
        }

        Assert.Equal(2, entries);   // two passes, two forced entries
    }

    /// <summary>
    /// Phase 7's atmosphere forcing is NOT part of round 7's policy and must
    /// survive the policy being switched off — rails cannot represent drag
    /// whatever the game prefers. With the policy off, deleting that rule
    /// left the suite green (review wf_a03022bb).
    /// </summary>
    [Fact]
    public void WithThePolicyOff_TheAtmosphereStillForcesPhysics()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        controller.AutoModeSwitching = false;
        CelestialBody terra = system["Terra"];
        // Periapsis 40 km INSIDE the air, so only Phase 7's rule can fire.
        var vessel = new Vessel("Reentry", terra,
            GrazingOrbit(terra, terra.Radius + 1.0e5, 2.0 * Math.PI - 0.6),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        for (int i = 0; i < 80_000 && vessel.Mode == VesselMode.Rails; i++)
            controller.Advance(100);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.PhysicsPosition.Length <= terra.AtmosphereTopRadius);
    }

    /// <summary>
    /// A body with air AND a higher explicit threshold: the outer of the two
    /// is what fires. Every body in the first test system had them equal, so
    /// the branch that picks between them was dead code (review wf_a03022bb).
    /// </summary>
    [Fact]
    public void WhenTheThresholdIsAboveTheAir_TheThresholdIsWhatFires()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody aeris = system["Aeris"];
        Assert.Equal(300_000.0, aeris.PhysicsAltitude);
        Assert.Equal(100_000.0, aeris.Atmosphere!.Value.TopAltitude);

        double apoapsis = aeris.Radius + 2.0e6;
        double periapsis = aeris.Radius + 5.0e4;      // in the air; an orbit that meets nothing is left alone (§80)
        var vessel = new Vessel("Probe", aeris, new OrbitalElements(
            (apoapsis + periapsis) / 2.0, (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, 0.0, aeris.GravitationalParameter),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        for (int i = 0; i < 200_000 && vessel.Mode == VesselMode.Rails; i++)
            controller.Advance(100);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        double entryRadius = vessel.PhysicsPosition.Length;
        Assert.True(entryRadius <= aeris.PhysicsEntryRadius);
        Assert.True(entryRadius > aeris.AtmosphereTopRadius,
            $"entered at {(entryRadius - aeris.Radius) / 1000.0:N0} km — that is the AIR " +
            "boundary, not the physics altitude");
    }

    /// <summary>An explicit threshold that could never fire, or never
    /// release, is refused at load rather than silently ignored.</summary>
    [Fact]
    public void MeaninglessThresholds_AreRefusedAtLoad()
    {
        // Phase 11, ratified decision 1: the validator's physics-altitude-invalid
        // rule catches this before the constructor ever runs, so LoadFromJson
        // throws InvalidDataException (was the constructor's
        // ArgumentOutOfRangeException) — same wording either way.
        string belowTheAir = SystemJson.Replace("\"physicsAltitude\": 300000.0", "\"physicsAltitude\": 50000.0");
        var tooLow = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(belowTheAir));
        Assert.Contains("could never take effect", tooLow.Message);

        string beyondTheSoi = SystemJson.Replace("\"physicsAltitude\": 250000.0", "\"physicsAltitude\": 5.0e8");
        var tooHigh = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(beyondTheSoi));
        // Rule id, not the "sphere of influence" substring: that phrase also
        // appears in child-outside-soi messages, so under the pre-fix Aeris
        // fixture this assertion would have passed for the wrong reason
        // (Phase 11 review, finding 3).
        Assert.Contains("physics-altitude-invalid", tooHigh.Message);
    }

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
        double entryRadius = 0.0, exitRadius = 0.0;
        for (int i = 0; i < 400_000; i++)
        {
            controller.Advance(vessel.Mode == VesselMode.Physics ? 100 : 10_000);
            if (vessel.Mode != previous)
            {
                transitions++;
                if (vessel.Mode == VesselMode.Physics) entryRadius = vessel.PhysicsPosition.Length;
                else exitRadius = OrbitalMechanics.ToStateVectors(
                    vessel.Orbit, vessel.Orbit.EpochSeconds).Position.Length;
                previous = vessel.Mode;
            }
            if (transitions >= 2 && vessel.Mode == VesselMode.Rails)
                break;
        }

        Assert.Equal(2, transitions);          // in, then out — no chatter
        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.True(vessel.Orbit.PeriapsisRadius < terra.PhysicsEntryRadius);

        // The count alone is satisfied by a hairline band (a 0.14 m margin
        // passed the first version of this test — review wf_a03022bb). The
        // band must be wide enough to matter: the vessel left physics at
        // least a documented 10% of the threshold above where it entered.
        double entryAltitude = entryRadius - terra.Radius;
        double exitAltitude = exitRadius - terra.Radius;
        Assert.True(exitAltitude >= entryAltitude * 1.05,
            $"entered at {entryAltitude / 1000.0:N1} km and left at " +
            $"{exitAltitude / 1000.0:N1} km — the hysteresis band is not doing anything");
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
        double massBefore = vessel.MassKg;
        controller.Advance(1);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.Equal(tickBefore + 1, clock.TickCount);

        // The mode alone proves nothing: a trigger that fires at the END of
        // the step also ends in PHYSICS, having silently dropped a tick of
        // the burn (review wf_a03022bb). Exactly one tick of propellant must
        // be gone: ṁ·dt = F/vₑ·dt.
        double expectedBurn = 5000.0 / 9000.0 * clock.FixedDeltaTime;
        Assert.Equal(massBefore - expectedBurn, vessel.MassKg, 1e-9);
        Assert.True(vessel.PhysicsVelocity.Length > 0.0);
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
        var vessel = new Vessel("Lander", luna, Between(luna, 20_000.0, -15_000.0),
            massKg: 1000.0, exhaustVelocity: 3000.0);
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
    /// threshold is 34.7 km, and an orbit that comes down to the ground from
    /// 20 km is inside it.</summary>
    [Fact]
    public void AirlessBody_ForcesPhysicsFromItsDefaultThreshold()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("Falling", luna, Between(luna, 20_000.0, -15_000.0),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        controller.Advance(1);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.ModeIsEngineManaged);
    }

    // ---- low orbits that meet nothing (§80) --------------------------------

    private static OrbitalElements Between(CelestialBody body, double apoapsis, double periapsis)
    {
        double high = body.Radius + apoapsis, low = body.Radius + periapsis;
        return new OrbitalElements((high + low) / 2.0, (high - low) / (high + low),
            0.0, 0.0, 0.0, Math.PI, 0.0, body.GravitationalParameter);
    }

    /// <summary>A craft left circling below the physics altitude of an
    /// airless body used to be integrated for ever, and everybody's time was
    /// held at 100x for as long. It meets nothing, so it stays on rails.</summary>
    [Theory]
    [InlineData(10_000.0, 10_000.0)]
    [InlineData(200_000.0, 500.0)]
    public void ALowOrbitThatMeetsNothing_StaysOnRailsAndHoldsNoTime(double apoapsis, double periapsis)
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        OrbitalElements orbit = Between(luna, apoapsis, periapsis);
        var vessel = new Vessel("Parked", luna, orbit, massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        for (int i = 0; i < 200; i++)
            Assert.Equal(1_000_000, controller.Advance(1_000_000));

        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.Equal(orbit, vessel.Orbit);
        Assert.Equal(200_000_000, clock.TickCount);
    }

    /// <summary>One that is integrated down there, because it burned or
    /// because an older save says so, comes home once it coasts.</summary>
    [Fact]
    public void ALowOrbitThatMeetsNothing_ComesHomeAfterABurn()
    {
        (StarSystem system, _, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("Parked", luna, Between(luna, 10_000.0, 10_000.0),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);
        vessel.ThrustDirection = Vec3d.UnitX;
        vessel.ThrustNewtons = 100.0;
        controller.Advance(50);
        Assert.Equal(VesselMode.Physics, vessel.Mode);

        vessel.ThrustNewtons = 0.0;
        controller.Advance(1);

        Assert.Equal(VesselMode.Rails, vessel.Mode);
        Assert.Equal(1_000_000, controller.Advance(1_000_000));
    }

    /// <summary>The ground that counts is the highest there could be, with
    /// the craft's own reach: an orbit that scrapes a mountain is integrated.</summary>
    [Theory]
    [InlineData(-100.0, VesselMode.Physics)]
    [InlineData(100.0, VesselMode.Rails)]
    public void TheHighestGroundDecides(double aboveTheHighestGround, VesselMode expected)
    {
        CelestialBody rock = StarSystem.LoadFromJson("""
            { "name": "Rock", "mu": 1e12, "radius": 400000, "physicsAltitude": 20000,
              "terrain": { "seed": 1, "amplitude": 9000, "featureScale": 0.4, "octaves": 6 } }
            """).Root;
        var controller = new SimulationModeController(new SimClock(0.02));
        double low = rock.Terrain!.Value.AmplitudeMeters + aboveTheHighestGround;
        var vessel = new Vessel("Scraping", rock, Between(rock, low + 1_000.0, low),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        controller.Advance(1);

        Assert.Equal(expected, vessel.Mode);
    }

    /// <summary>A crater's rim raises the highest ground there could be. The
    /// craft that skims just above it is armed at once, as a loaded save would.</summary>
    [Fact]
    public void ACraterRaisesTheGroundThatDecides()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        var bodies = new BodyStateController(system, clock, controller, masterSeed: 1);
        CelestialBody luna = system["Luna"];
        var skimming = new Vessel("Skimming", luna, Between(luna, 900.0, 200.0), massKg: 1000.0, exhaustVelocity: 3000.0);
        var higher = new Vessel("Higher", luna, Between(luna, 900.0, 800.0), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(skimming);
        controller.Register(higher);
        controller.Advance(1000);
        Assert.Equal(VesselMode.Rails, skimming.Mode);

        bodies.AddCrater(luna, new Crater(Vec3d.UnitX, 20_000.0, 2_000.0, 500.0));
        controller.Advance(1);

        Assert.Equal(VesselMode.Physics, skimming.Mode);
        Assert.Equal(VesselMode.Rails, higher.Mode);
        Assert.False(controller.CoastsClear(skimming));
        Assert.True(controller.CoastsClear(higher));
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

        var bodyController = new BodyStateController(system, clock, controller, 0UL);
        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller, bodyController));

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

        // Thrust while landed does NOT auto-take-off. Mode is NOT the
        // observable: with LANDED wrongly included in the trigger, the vessel
        // takes off and re-lands within every tick and still reads Landed at
        // every sample (review wf_a03022bb). Mass, the touchdown record and
        // the Touchdown event are what actually move.
        double massBefore = vessel.MassKg;
        double touchdownBefore = vessel.TouchdownSpeed;
        int touchdowns = 0;
        controller.Touchdown += _ => touchdowns++;

        vessel.ThrustDirection = Vec3d.UnitY;
        vessel.ThrustNewtons = 50_000.0;
        for (int i = 0; i < 100; i++) controller.Advance(1);

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        Assert.Equal(massBefore, vessel.MassKg);
        Assert.Equal(touchdownBefore, vessel.TouchdownSpeed);
        Assert.Equal(0, touchdowns);
    }

    // ---- review wf_a03022bb findings ---------------------------------------

    /// <summary>
    /// The thrust trigger must not smuggle a vessel past the physics warp cap.
    /// Advance clamps BEFORE stepping, so a trigger that fires inside StepBy
    /// left the clamp looking at a rails-only world: one Advance(1e6) call
    /// integrated a million RK4 substeps and burned the vessel from 2000 kg to
    /// 0.09 kg before throwing on depletion (review wf_a03022bb).
    /// </summary>
    [Fact]
    public void ThrustTriggeredEntry_StillObeysThePhysicsWarpCap()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Burner", terra, new OrbitalElements(
            terra.Radius + 4.0e5, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            terra.GravitationalParameter), massKg: 2000.0, exhaustVelocity: 9000.0);
        controller.Register(vessel);
        controller.Advance(1);

        vessel.ThrustDirection = Vec3d.UnitX;
        vessel.ThrustNewtons = 40_000.0;
        long advanced = controller.Advance(1_000_000);

        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(advanced <= SimulationModeController.MaxPhysicsWarpFactor,
            $"advanced {advanced} ticks in one call; the cap is " +
            $"{SimulationModeController.MaxPhysicsWarpFactor}");
        // 100 ticks at 40 kN and vₑ = 9 km/s is ~8.9 kg of propellant.
        Assert.True(vessel.MassKg > 1900.0, $"burned down to {vessel.MassKg:N1} kg in one call");
    }

    /// <summary>
    /// The exit must be taken only when the conic is already in hand. The
    /// first draft broke out of the substep loop first and recovered
    /// afterwards, swallowing any failure — which left the vessel holding a
    /// state from an earlier tick while the clock ran on (review
    /// wf_a03022bb). This pins the guarantee that replaces that: whenever a
    /// vessel exits, the rails conic evaluated AT THE EXIT TICK reproduces
    /// the physics state it held at that tick.
    /// </summary>
    /// <remarks>
    /// The failing branch itself (element recovery throwing) is now
    /// unreachable rather than swallowed: it needs |e − 1| &lt; 1e-9, which no
    /// public API can produce. Recorded as documented-defensive rather than
    /// pretending a test covers it.
    /// </remarks>
    [Fact]
    public void AutoExit_HandsBackAConicThatMatchesTheIntegratedStateAtThatTick()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody terra = system["Terra"];
        var vessel = new Vessel("Coaster", terra,
            GrazingOrbit(terra, terra.PhysicsEntryRadius - 5000.0),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        Vec3d lastPhysicsPosition = Vec3d.Zero;
        long lastPhysicsTick = 0;
        bool sawPhysics = false;
        for (int i = 0; i < 400_000; i++)
        {
            if (vessel.Mode == VesselMode.Physics)
            {
                sawPhysics = true;
                lastPhysicsPosition = vessel.PhysicsPosition;
                lastPhysicsTick = clock.TickCount;
            }
            // Four-tick chunks in physics: if the exit used the CHUNK END's
            // time instead of the exit tick's, the epoch below would land
            // exactly on the clock rather than before it.
            controller.Advance(vessel.Mode == VesselMode.Physics ? 4 : 10_000);
            if (sawPhysics && vessel.Mode == VesselMode.Rails) break;
        }

        Assert.True(sawPhysics);
        Assert.Equal(VesselMode.Rails, vessel.Mode);

        // The real observable is the TIME SHIFT. Evaluating the conic at its
        // own epoch always returns the state it was built from, whatever epoch
        // was stamped on it — so instead, evaluate it at a tick the vessel was
        // still integrating on. A conic epoch'd at the wrong tick lands a
        // whole tick of travel (~150 m) away; the right one matches the
        // integrator to metres.
        OrbitalState back = OrbitalMechanics.ToStateVectors(
            vessel.Orbit, clock.ToSeconds(new SimTime(lastPhysicsTick)));
        double gap = (back.Position - lastPhysicsPosition).Length;
        double travelPerTick = back.Velocity.Length * clock.FixedDeltaTime;

        Assert.True(gap < 0.1 * travelPerTick,
            $"the handed-back conic is {gap:N1} m from where the integrator actually was at " +
            $"tick {lastPhysicsTick} ({travelPerTick:N1} m of travel per tick) — wrong epoch");
        Assert.True(vessel.Orbit.EpochSeconds <= clock.CurrentSeconds);
        Assert.True(OrbitalMechanics.ToStateVectors(vessel.Orbit, vessel.Orbit.EpochSeconds)
            .Position.Length >= terra.PhysicsExitRadius,
            "the exit fired below the exit radius");
    }

    /// <summary>
    /// A save must be self-describing. The first draft wrote the body tree
    /// without the physics altitude, so an explicit threshold vanished on
    /// reload and every mode boundary in the saved world moved (review
    /// wf_a03022bb) — Phase 5's "trajectories identical after reload" broken
    /// by a missing field.
    /// </summary>
    [Fact]
    public void ExplicitPhysicsAltitude_SurvivesSaveAndLoad()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody ceres = system["Ceres"];
        var vessel = new Vessel("Probe", ceres, new OrbitalElements(
            ceres.Radius + 1.0e6, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            ceres.GravitationalParameter), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        var bodyController = new BodyStateController(system, clock, controller, 0UL);
        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller, bodyController));

        Assert.Equal(250_000.0, loaded.System["Ceres"].PhysicsAltitude);
        Assert.Equal(system["Terra"].PhysicsAltitude, loaded.System["Terra"].PhysicsAltitude);
        Assert.Equal(system["Luna"].PhysicsAltitude, loaded.System["Luna"].PhysicsAltitude);
    }

    /// <summary>The policy itself is world state: reloading with it off must
    /// not silently switch it back on (review wf_a03022bb).</summary>
    [Fact]
    public void ThePolicySetting_SurvivesSaveAndLoad()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        controller.AutoModeSwitching = false;
        CelestialBody luna = system["Luna"];
        var vessel = new Vessel("Skimmer", luna, new OrbitalElements(
            luna.Radius + 10_000.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,
            luna.GravitationalParameter), massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);

        var bodyController = new BodyStateController(system, clock, controller, 0UL);
        SaveGame.LoadResult loaded = SaveGame.Load(SaveGame.Save(system, clock, controller, bodyController));

        Assert.False(loaded.Controller.AutoModeSwitching);
        loaded.Controller.Advance(1);
        Assert.Equal(VesselMode.Rails, loaded.Controller.Vessels[0].Mode);   // still off
    }

    /// <summary>
    /// Turning the policy off must disarm the entries it armed. The first
    /// draft only consulted the flag when a transition was (re)scheduled, so
    /// a forced entry stayed armed and fired long after the policy was off
    /// (review wf_a03022bb).
    /// </summary>
    [Fact]
    public void TurningThePolicyOff_DisarmsAlreadyScheduledEntries()
    {
        (StarSystem system, SimClock clock, SimulationModeController controller) = Setup();
        CelestialBody luna = system["Luna"];
        // Airless, so the ONLY thing that could force this vessel into physics
        // is round 7's threshold — Phase 7's atmosphere rule cannot apply.
        double apoapsis = luna.Radius + 3.0e5;
        double periapsis = luna.Radius + 5_000.0;
        var vessel = new Vessel("Diver", luna, new OrbitalElements(
            (apoapsis + periapsis) / 2.0, (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, 0.0, luna.GravitationalParameter),
            massKg: 1000.0, exhaustVelocity: 3000.0);
        controller.Register(vessel);
        controller.Advance(1);       // arms the forced entry

        controller.AutoModeSwitching = false;

        for (int i = 0; i < 20_000; i++) controller.Advance(1_000);
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    /// <summary>
    /// A dip shallower than one tick has NO tick at which the vessel is
    /// inside. The seed-correction walk (`while (!inside) hi++`) is unbounded,
    /// so it spun forever looking for one — a hang that round 7 made reachable
    /// on every body, where before only atmospheres (hundreds of km thick, many
    /// seconds of transit) had a boundary at all (review wf_a03022bb).
    /// </summary>
    [Fact]
    public void ASubTickDipBelowTheThreshold_TerminatesInsteadOfSpinning()
    {
        (StarSystem system, SimClock clock, _) = Setup();
        CelestialBody luna = system["Luna"];

        // 100 nanometres below the threshold. A millimetre is NOT enough to
        // trigger this: r(t) is quadratic at periapsis, so a 1 mm dip still
        // lasts ~70 ms and a tick lands inside it. At 100 nm the dip is
        // ~0.7 ms and the unbounded walk scanned 3.36 million ticks.
        double periapsis = luna.PhysicsEntryRadius - 1e-7;
        double apoapsis = luna.Radius + 3.0e5;
        var orbit = new OrbitalElements(
            (apoapsis + periapsis) / 2.0, (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, 0.0, luna.GravitationalParameter);

        SimTime? crossing = null;
        var work = System.Threading.Tasks.Task.Run(() =>
            crossing = TrajectoryPredictor.NextRadiusCrossing(
                luna, orbit, clock, clock.Now, luna.PhysicsEntryRadius));

        Assert.True(work.Wait(TimeSpan.FromMilliseconds(250)),
            "NextRadiusCrossing took longer than a quarter second — the seed-correction " +
            "walk is scanning tick by tick");

        // Either answer is defensible; what is not defensible is not returning.
        if (crossing is { } tick)
        {
            double r = OrbitalMechanics.ToStateVectors(orbit, clock.ToSeconds(tick)).Position.Length;
            Assert.True(r <= luna.PhysicsEntryRadius,
                $"reported a crossing at r = {r:N3} m, outside the threshold");
        }
    }
}
