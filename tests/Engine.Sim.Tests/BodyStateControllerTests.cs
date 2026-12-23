using System;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 13a Task 5 (design record §0.2/§5, addendum §3.3):
/// <see cref="BodyStateController"/>, Invariant 7's second chokepoint —
/// the Generation counter, AddCrater, and SetAtmosphere subset (SetMass
/// ships in Task 6). Bodies are built via <see cref="StarSystem.LoadFromJson"/>
/// with minimal inline JSON, same pattern as
/// <see cref="CelestialBodyMutabilityTests"/>; <see cref="BodyStateController"/>'s
/// public surface needs no reflection, only its Task-8-only
/// RestoreGenerationInternal does (no InternalsVisibleTo, house style).</summary>
public class BodyStateControllerTests
{
    // Minimal airless system: root star + one child body "P", radius 1.0e6 m,
    // no atmosphere/terrain/sea level/explicit physicsAltitude — so
    // PhysicsAltitude freezes at the 2% default (20 000 m), matching the
    // A8 controller-ruling scenario exactly (CelestialBodyMutabilityTests'
    // AirlessSystemJson pattern).
    private const string AirlessSystemJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "children": [
            { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } }
          ] }
        """;

    private static (StarSystem System, SimClock Clock, SimulationModeController Vessels) NewWorld(
        string json = AirlessSystemJson)
    {
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        return (system, clock, vessels);
    }

    // Physical-form atmosphere authoring (AtmosphereDerivationTests.PhysicalTerra /
    // CelestialBodyMutabilityTests.PhysicalAtmosphereJson pattern): the only way
    // to get a body whose AtmosphereSpecies starts genuinely non-null, so A8's
    // clearing rule through the chokepoint is actually exercised.
    private const string PhysicalAtmosphereJson = """
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "Terra2", "mu": 3.986004418e14, "radius": 6.371e6,
            "orbit": { "a": 1.5e11, "e": 0.01, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "atmosphere": { "surfacePressure": 101325.0, "temperature": 288.0,
              "topAltitude": 1.4e5,
              "species": [ { "name": "N2", "molarFraction": 0.78 },
                           { "name": "O2", "molarFraction": 0.22 } ] } } ] }
        """;

    // ---- ctor -------------------------------------------------------------

    [Fact]
    public void Ctor_ThrowsOnNullArguments()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();

        Assert.Throws<ArgumentNullException>(
            () => new BodyStateController(null!, clock, vessels, 0UL));
        Assert.Throws<ArgumentNullException>(
            () => new BodyStateController(system, null!, vessels, 0UL));
        Assert.Throws<ArgumentNullException>(
            () => new BodyStateController(system, clock, null!, 0UL));
    }

    [Fact]
    public void MasterSeed_IsStoredAndExposed_NotDrawnFrom()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        var controller = new BodyStateController(system, clock, vessels, 123456789UL);
        Assert.Equal(123456789UL, controller.MasterSeed);
    }

    // ---- Generation ---------------------------------------------------

    [Fact]
    public void Generation_StartsAtZero_BumpsPerMutation()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        Assert.Equal(0, controller.Generation);

        controller.AddCrater(body, new Crater(Vec3d.UnitX, 1000.0, 500.0, 100.0));
        Assert.Equal(1, controller.Generation);

        // TopAltitude 5000 m stays below the body's frozen 20 000 m physics
        // altitude, so this SetAtmosphere succeeds.
        controller.SetAtmosphere(body, new AtmosphereModel(1.2, 8000.0, 5000.0, "N2"));
        Assert.Equal(2, controller.Generation);
    }

    [Fact]
    public void RestoreGenerationInternal_SetsGeneration_ForSaveLoad()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        Assert.Equal(0, controller.Generation);

        MethodInfo method = typeof(BodyStateController)
            .GetMethod("RestoreGenerationInternal", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("RestoreGenerationInternal not found.");
        method.Invoke(controller, [42L]);

        Assert.Equal(42, controller.Generation);
    }

    // ---- AddCrater ------------------------------------------------------

    [Fact]
    public void AddCrater_Validates_Refuses_Atomically()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        void AssertRefused(Crater bad)
        {
            Assert.Throws<ArgumentException>(() => controller.AddCrater(body, bad));
            Assert.Empty(body.Craters);
            Assert.Equal(0, controller.Generation);
        }

        // Non-unit direction: |‖(2,0,0)‖² − 1| = 3, far outside the 1e-12 band.
        AssertRefused(new Crater(new Vec3d(2.0, 0.0, 0.0), 1000.0, 500.0, 100.0));
        // Non-finite direction components (task review finding 1, fix round 1):
        // a bare band check fails OPEN on NaN, since Math.Abs(NaN - 1.0) > 1e-12
        // is false (NaN comparisons are always false) — the guard must lead
        // with !IsFinite. Infinity does not need that lead (Math.Abs(Infinity
        // - 1.0) > 1e-12 is true) but is pinned here too so both non-finite
        // shapes are covered, not just the one that happened to already work.
        AssertRefused(new Crater(new Vec3d(double.NaN, 0.0, 0.0), 1000.0, 500.0, 100.0));
        AssertRefused(new Crater(
            new Vec3d(double.PositiveInfinity, 0.0, 0.0), 1000.0, 500.0, 100.0));
        // Non-finite radius.
        AssertRefused(new Crater(Vec3d.UnitX, double.NaN, 500.0, 100.0));
        // Non-positive radius.
        AssertRefused(new Crater(Vec3d.UnitX, 0.0, 500.0, 100.0));
        AssertRefused(new Crater(Vec3d.UnitX, -1.0, 500.0, 100.0));
        // Radius at/over the hemisphere arc (π·R, R = 1.0e6): the ">=" boundary
        // itself is refused, not just values beyond it.
        AssertRefused(new Crater(Vec3d.UnitX, Math.PI * body.Radius, 500.0, 100.0));
        // Non-finite / negative depth.
        AssertRefused(new Crater(Vec3d.UnitX, 1000.0, double.PositiveInfinity, 100.0));
        AssertRefused(new Crater(Vec3d.UnitX, 1000.0, -1.0, 100.0));
        // Non-finite / negative rim height.
        AssertRefused(new Crater(Vec3d.UnitX, 1000.0, 500.0, double.NaN));
        AssertRefused(new Crater(Vec3d.UnitX, 1000.0, 500.0, -1.0));

        Assert.Empty(body.Craters);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void AddCrater_UnitDirectionBand_AcceptsWithinBandRefusesOutside()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // Exactly unit length: accepted.
        controller.AddCrater(body, new Crater(Vec3d.UnitX, 1000.0, 500.0, 100.0));
        Assert.Single(body.Craters);
        Assert.Equal(1, controller.Generation);

        // |‖d‖² − 1| = 1e-6, outside the documented 1e-12 band: refused.
        var justOutside = new Vec3d(Math.Sqrt(1.0 + 1.0e-6), 0.0, 0.0);
        Assert.Throws<ArgumentException>(
            () => controller.AddCrater(body, new Crater(justOutside, 1000.0, 500.0, 100.0)));
        Assert.Single(body.Craters);   // unchanged
        Assert.Equal(1, controller.Generation);   // unchanged
    }

    [Fact]
    public void AddCrater_ForeignBody_Throws()
    {
        (StarSystem systemA, SimClock clock, SimulationModeController vessels) = NewWorld();
        (StarSystem systemB, _, _) = NewWorld();
        var controller = new BodyStateController(systemA, clock, vessels, 0UL);
        CelestialBody foreignBody = systemB["P"];

        Assert.Throws<ArgumentException>(() => controller.AddCrater(
            foreignBody, new Crater(Vec3d.UnitX, 1000.0, 500.0, 100.0)));
        Assert.Empty(foreignBody.Craters);
        Assert.Equal(0, controller.Generation);
    }

    // ---- AddCrater: B4's two new bounds (ratified 2026-08-03) ----------
    //
    // Shared with SaveGame.ValidateCrater via CraterValidation.FirstViolation
    // (13b hygiene) — the same fixture ("P", radius 1.0e6 m, no atmosphere/
    // terrain, so PhysicsAltitude freezes at the 2% default: 20 000 m) the
    // five original checks above already use.

    [Fact]
    public void AddCrater_RefusesDepthAtOrBeyondBodyRadius_Atomically()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // Depth exactly at the body's radius (1.0e6 m): the ">=" boundary
        // itself is refused, not just values beyond it (same inclusive
        // convention as the existing hemisphere-arc check).
        var overDeep = new Crater(Vec3d.UnitX, 1000.0, body.Radius, 100.0);
        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => controller.AddCrater(body, overDeep));
        Assert.Contains("depth", ex.Message);
        Assert.Contains($"{body.Radius:R}", ex.Message);   // the offending bound, named
        Assert.Empty(body.Craters);
        Assert.Equal(0, controller.Generation);

        // Comfortably over, too.
        Assert.Throws<ArgumentException>(() => controller.AddCrater(
            body, new Crater(Vec3d.UnitX, 1000.0, body.Radius * 2.0, 100.0)));
        Assert.Empty(body.Craters);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void AddCrater_RefusesRimPlusTerrainAtOrBeyondPhysicsAltitude_Atomically()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        Assert.Equal(20_000.0, body.PhysicsAltitude);
        Assert.Null(body.Terrain);   // terrainAmplitude contributes 0.0 here

        // Rim height exactly at PhysicsAltitude (terrain amplitude 0): the
        // ">=" boundary itself is refused.
        var overTall = new Crater(Vec3d.UnitX, 1000.0, 500.0, body.PhysicsAltitude);
        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => controller.AddCrater(body, overTall));
        Assert.Contains("rim height", ex.Message);
        Assert.Contains("physics altitude", ex.Message);
        Assert.Contains($"{body.PhysicsAltitude:R}", ex.Message);   // the offending bound, named
        Assert.Empty(body.Craters);
        Assert.Equal(0, controller.Generation);

        // Comfortably over, too.
        Assert.Throws<ArgumentException>(() => controller.AddCrater(
            body, new Crater(Vec3d.UnitX, 1000.0, 500.0, body.PhysicsAltitude * 2.0)));
        Assert.Empty(body.Craters);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void AddCrater_RimPlusTerrainAmplitude_BothContributeToTheBound()
    {
        // A body WITH terrain: the bound is rim + terrainAmplitude, not rim
        // alone — a rim that is individually legal can still be refused once
        // the body's own terrain relief is added in.
        const string json = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
              { "name": "T", "mu": 1.0e12, "radius": 1.0e6,
                "terrain": { "seed": 1, "amplitude": 15000.0, "featureScale": 0.1, "octaves": 4 },
                "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """;
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        CelestialBody body = system["T"];
        Assert.Equal(20_000.0, body.PhysicsAltitude);   // 2% default, no atmosphere
        Assert.Equal(15_000.0, body.Terrain!.Value.AmplitudeMeters);
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // Rim 6000 m alone is well under 20 000 m, but 6000 + 15000 = 21000 m
        // reaches beyond it.
        Assert.Throws<ArgumentException>(() => controller.AddCrater(
            body, new Crater(Vec3d.UnitX, 1000.0, 500.0, 6000.0)));
        Assert.Empty(body.Craters);
        Assert.Equal(0, controller.Generation);

        // Rim 4000 m: 4000 + 15000 = 19000 m clears the same bound.
        controller.AddCrater(body, new Crater(Vec3d.UnitX, 1000.0, 500.0, 4000.0));
        Assert.Single(body.Craters);
        Assert.Equal(1, controller.Generation);
    }

    [Fact]
    public void AddCrater_AcceptsDemoScaleCrater_TwoOrdersOfMargin()
    {
        // The addendum's own claim ("existing demo craters pass with two
        // orders of margin"), pinned directly against the demo's actual
        // scenario numbers: Terra-scale body (radius 6.371e6 m, atmosphere
        // top 140 000 m => PhysicsAltitude 140 000 m), crater in the
        // ~29 km / 5.8 km / 1.45 km (radius/depth/rim) class
        // (CraterScaling.FromImpact's shape: depth = 0.2*radius,
        // rim = 0.05*radius).
        const string json = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
              { "name": "Terra", "mu": 3.986004418e14, "radius": 6.371e6,
                "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                  "topAltitude": 1.4e5, "composition": "N2/O2" },
                "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """;
        StarSystem system = StarSystem.LoadFromJson(json);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        CelestialBody terra = system["Terra"];
        Assert.Equal(1.4e5, terra.PhysicsAltitude);
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        controller.AddCrater(terra, new Crater(Vec3d.UnitX, 29_000.0, 5_800.0, 1_450.0));

        Assert.Single(terra.Craters);
        Assert.Equal(1, controller.Generation);
    }

    // ---- Owns (13b hygiene, addendum B6) --------------------------------

    [Fact]
    public void Owns_TrueForOwnSystem_FalseForForeign()
    {
        (StarSystem systemA, SimClock clock, SimulationModeController vessels) = NewWorld();
        (StarSystem systemB, _, _) = NewWorld();
        var controller = new BodyStateController(systemA, clock, vessels, 0UL);

        MethodInfo owns = typeof(BodyStateController)
            .GetMethod("Owns", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("Owns not found.");

        Assert.True((bool)owns.Invoke(controller, [systemA])!);
        Assert.False((bool)owns.Invoke(controller, [systemB])!);
    }

    // ---- SetAtmosphere: A8 (species nulling) ---------------------------

    [Fact]
    public void SetAtmosphere_NullsSpecies_AndBumps()
    {
        StarSystem system = StarSystem.LoadFromJson(PhysicalAtmosphereJson);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        CelestialBody body = system["Terra2"];
        Assert.NotNull(body.AtmosphereSpecies);   // starts populated (A8 precondition)

        var replacement = new AtmosphereModel(1.2, 8000.0, 1.0e5, "N2/O2");
        controller.SetAtmosphere(body, replacement);

        Assert.Equal(replacement, body.Atmosphere);
        Assert.Null(body.AtmosphereSpecies);   // A8: replacing the atmosphere clears it
        Assert.Equal(1, controller.Generation);

        controller.SetAtmosphere(body, null);
        Assert.Null(body.Atmosphere);
        Assert.Null(body.AtmosphereSpecies);
        Assert.Equal(2, controller.Generation);
    }

    // ---- SetAtmosphere: re-prediction (adversarial find wf_0b509b36-4f3) ---
    //
    // Air is exactly as much a re-prediction trigger as mass is: an armed
    // forced-entry event is a pure function of the parent's AtmosphereTopRadius,
    // so adding or removing air invalidates every rails vessel's prediction. The
    // three tests below pin the three halves the missing
    // RepredictForBodyChange call broke — arming, cancelling, and live/reload
    // agreement (Invariant 6).

    // The airless system above, plus the vessel geometry these tests share:
    // periapsis 1.005e6 m and apoapsis 1.2e6 m around P (radius 1.0e6 m), so
    // the orbit dips 5 km above the surface — under a 15 km atmosphere top,
    // over the bare sphere. With AutoModeSwitching OFF the ONLY thing that can
    // arm a forced entry is the atmosphere itself (ForcedEntryRadius returns
    // the atmosphere or null), which is what makes the assertion unambiguous.
    private static readonly AtmosphereModel ThinAir = new(1.2, 8000.0, 1.5e4, "test");

    private static Vessel Grazer(SimulationModeController vessels, CelestialBody parent, double t)
    {
        const double periapsis = 1.005e6, apoapsis = 1.2e6;
        var elements = new OrbitalElements(
            (periapsis + apoapsis) / 2.0, (apoapsis - periapsis) / (apoapsis + periapsis),
            0.0, 0.0, 0.0, Math.PI, t, parent.GravitationalParameter);
        var vessel = new Vessel("Grazer", parent, elements);
        vessels.Register(vessel);
        return vessel;
    }

    [Fact]
    public void SetAtmosphere_AddingAir_ArmsForcedEntry_AndTheVesselEnters()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        vessels.AutoModeSwitching = false;
        CelestialBody p = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        Vessel vessel = Grazer(vessels, p, clock.CurrentSeconds);
        // Airless + AutoModeSwitching off: nothing to force an entry, so the
        // vessel is registered with no pending transition at all.
        Assert.Equal(0, vessels.Scheduler.PendingCount);

        controller.SetAtmosphere(p, ThinAir);

        Assert.Equal(1, vessels.Scheduler.PendingCount);
        // One orbital period is ~2.3e3 s at a = 1.1025e6 m and mu = 1.0e12;
        // 5000 s is comfortably more than the half-orbit down to the air.
        vessels.Advance(250_000);   // 5000 s at dt = 0.02
        Assert.Equal(VesselMode.Physics, vessel.Mode);
        Assert.True(vessel.PhysicsPosition.Length <= p.AtmosphereTopRadius,
            $"entered at {vessel.PhysicsPosition.Length:R} m, above the atmosphere top " +
            $"{p.AtmosphereTopRadius:R} m");
    }

    [Fact]
    public void SetAtmosphere_RemovingAir_CancelsTheStaleForcedEntry()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        vessels.AutoModeSwitching = false;
        CelestialBody p = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        controller.SetAtmosphere(p, ThinAir);
        Vessel vessel = Grazer(vessels, p, clock.CurrentSeconds);
        Assert.Equal(1, vessels.Scheduler.PendingCount);   // armed on registration

        controller.SetAtmosphere(p, null);

        // The armed event was computed from an atmosphere top that no longer
        // exists; left behind, it would force a vessel into PHYSICS at a radius
        // with nothing at it.
        Assert.Equal(0, vessels.Scheduler.PendingCount);
        vessels.Advance(250_000);   // 5000 s at dt = 0.02
        Assert.Equal(VesselMode.Rails, vessel.Mode);
    }

    [Fact]
    public void SetAtmosphere_LiveAndReloaded_AgreeOnPendingEventsAndMode()
    {
        // Invariant 6, the sharp end: SaveGame.Load re-predicts every vessel on
        // registration, so a load REPAIRS whatever SetAtmosphere failed to arm.
        // A live session and a reloaded one therefore diverge — same save file,
        // different flight — unless the mutation re-predicts too.
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        vessels.AutoModeSwitching = false;
        CelestialBody p = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);
        Vessel live = Grazer(vessels, p, clock.CurrentSeconds);
        controller.SetAtmosphere(p, ThinAir);

        SaveGame.LoadResult reloaded = SaveGame.Load(
            SaveGame.Save(system, clock, vessels, controller));
        Assert.Equal(vessels.Scheduler.PendingCount, reloaded.Controller.Scheduler.PendingCount);

        vessels.Advance(250_000);   // 5000 s at dt = 0.02
        reloaded.Controller.Advance(250_000);

        Vessel loaded = reloaded.Controller.Vessels[0];
        Assert.Equal(live.Mode, loaded.Mode);
        Assert.Equal(VesselMode.Physics, live.Mode);
    }

    [Fact]
    public void SetAtmosphere_ForeignBody_Throws()
    {
        (StarSystem systemA, SimClock clock, SimulationModeController vessels) = NewWorld();
        (StarSystem systemB, _, _) = NewWorld();
        var controller = new BodyStateController(systemA, clock, vessels, 0UL);
        CelestialBody foreignBody = systemB["P"];

        Assert.Throws<ArgumentException>(() => controller.SetAtmosphere(
            foreignBody, new AtmosphereModel(1.2, 8000.0, 5000.0, "N2")));
        Assert.Null(foreignBody.Atmosphere);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void SetAtmosphere_RejectsOwnInvalidShape_LikeAtmosphereModelValidate()
    {
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // SeaLevelDensity <= 0: AtmosphereModel.Validate()'s own check, re-run
        // before the body-shape checks — the chokepoint validates the
        // candidate on its own terms too, not just against the body.
        Assert.Throws<ArgumentException>(() => controller.SetAtmosphere(
            body, new AtmosphereModel(0.0, 8000.0, 5000.0, "N2")));
        Assert.Null(body.Atmosphere);
        Assert.Equal(0, controller.Generation);
    }

    // ---- SetAtmosphere: A8 controller ruling — ctor re-validation ------

    [Fact]
    public void SetAtmosphere_RerunsCtorValidation_RefusesAtomically()
    {
        // Airless body, PhysicsAltitude frozen at the 2% default:
        // 0.02 * 1.0e6 = 20 000 m (no explicit physicsAltitude, no atmosphere
        // at construction).
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld();
        CelestialBody body = system["P"];
        Assert.Equal(20_000.0, body.PhysicsAltitude);
        Assert.Null(body.Atmosphere);
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // TopAltitude 30 000 m > the frozen 20 000 m physics altitude: the
        // ctor's own verdict would have been "has air to 30000 m, which
        // already forces physics" had the body been built this way from the
        // start (CelestialBody.cs' extracted ValidateAtmosphereAgainst).
        var badAtmosphere = new AtmosphereModel(1.2, 8000.0, 30_000.0, "N2");

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => controller.SetAtmosphere(body, badAtmosphere));
        Assert.Contains("already forces physics", ex.Message);

        // Body-unchanged, no bump (atomic refusal).
        Assert.Null(body.Atmosphere);
        Assert.Null(body.AtmosphereSpecies);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void SetAtmosphere_RerunsCtorValidation_TerrainAmplitudeViolation_Throws()
    {
        // Terrain-only body (no atmosphere at construction — the ctor's own
        // terrain-vs-atmosphere check never fires there, since it is gated on
        // atmosphere being non-null at build time). Adding an atmosphere here
        // is the FIRST time this combination is ever checked.
        const string json = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
              { "name": "T", "mu": 1.0e12, "radius": 1.0e6,
                "terrain": { "seed": 1, "amplitude": 5000.0, "featureScale": 0.1, "octaves": 4 },
                "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """;
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld(json);
        CelestialBody body = system["T"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // TopAltitude 3000 m <= terrain amplitude 5000 m.
        var badAtmosphere = new AtmosphereModel(1.2, 8000.0, 3000.0, "N2");

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => controller.SetAtmosphere(body, badAtmosphere));
        Assert.Contains("Terrain amplitude 5000", ex.Message);
        Assert.Null(body.Atmosphere);
        Assert.Equal(0, controller.Generation);
    }

    [Fact]
    public void SetAtmosphere_RerunsCtorValidation_SeaLevelViolation_Throws()
    {
        // Sea-level-only body (no atmosphere at construction — same
        // never-checked-before-now reasoning as the terrain case above).
        const string json = """
            { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
              { "name": "S", "mu": 1.0e12, "radius": 1.0e6, "seaLevel": 2000.0,
                "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """;
        (StarSystem system, SimClock clock, SimulationModeController vessels) = NewWorld(json);
        CelestialBody body = system["S"];
        var controller = new BodyStateController(system, clock, vessels, 0UL);

        // TopAltitude 1000 m <= sea level 2000 m.
        var badAtmosphere = new AtmosphereModel(1.2, 8000.0, 1000.0, "N2");

        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => controller.SetAtmosphere(body, badAtmosphere));
        Assert.Contains("Sea level 2000", ex.Message);
        Assert.Null(body.Atmosphere);
        Assert.Equal(0, controller.Generation);
    }

    // ---- multi-fault constructor ordering (task review finding 2, fix round 1) --

    [Fact]
    public void Ctor_TerrainAmplitudeCheckRunsBeforeNameCheck_OriginalOrderPreserved()
    {
        // Regression for the Phase 13a validation-extraction bug: the
        // terrain-amplitude/sea-level checks used to run at the very TOP of
        // the constructor — before the name/mu/radius/etc. checks below them.
        // A naive extraction moved the call to AFTER those checks, so a
        // multi-fault input (blank name AND bad terrain) would throw "Body
        // needs a name." instead of the terrain violation, silently changing
        // which exception (and exception TYPE) surfaces first. This pins the
        // ORIGINAL order exactly.
        //
        // Constructed via reflection on CelestialBody's internal ctor
        // directly (house pattern, no InternalsVisibleTo): LoadFromJson would
        // otherwise never reach the ctor with these inputs at all —
        // StarSystemValidator intercepts both a blank name and a bad
        // terrain/atmosphere combination first and reports them as
        // ValidationIssues, never letting the raw ctor exception surface.
        var atmosphere = new AtmosphereModel(1.2, 8000.0, 1000.0, "N2");           // top 1000
        var terrain = new TerrainModel(1, 5000.0, 0.1, 4);                        // amplitude 5000 >= 1000

        ConstructorInfo ctor = typeof(CelestialBody)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(c => c.GetParameters()[0].ParameterType == typeof(string)); // not the copying one

        object?[] args =
        [
            "",           // name: BLANK — would fail the name check if that ran first
            1.0e12,       // gravitationalParameter
            1.0e6,        // radius
            null,         // parent
            null,         // orbit
            null,         // rotation
            atmosphere,   // atmosphere
            terrain,      // terrain
            null,         // seaLevelAltitude
            null,         // physicsAltitude
            null,         // atmosphereSpecies
            0.0,          // luminosity
            null,         // pair
            null,         // pairSoiRadius
        ];

        TargetInvocationException wrapped = Assert.Throws<TargetInvocationException>(
            () => ctor.Invoke(args));

        Assert.IsType<ArgumentException>(wrapped.InnerException);
        Assert.Contains("Terrain amplitude 5000", wrapped.InnerException!.Message);
        Assert.DoesNotContain("needs a name", wrapped.InnerException.Message);
    }
}
