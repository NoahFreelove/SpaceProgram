using System;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Phase 9b acceptance (PRECISION.md §33): analytic terrain and
/// sea level. (f) HeightAt bit-deterministic, hard amplitude bound, h ≡ 0
/// bodies bit-identical to Phase 7; (g) touchdown lands at
/// |r| = SurfaceRadiusAt to 1e-9, LANDED bit-exact through 1e6× warp,
/// takeoff inherits ω×r on terrain; splashdown = touchdown at the water
/// radius; save schema v4 byte-identity with terrain bodies.</summary>
public class TerrainTests
{
    private const string SystemJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Highlands", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                          "topAltitude": 1.4e5, "composition": "N2/O2" },
          "terrain": { "seed": 20260716, "amplitude": 6000.0,
                       "featureScale": 0.4, "octaves": 8 },
          "seaLevel": 0.0
        }
      ]
    }
    """;

    private static (StarSystem System, SimClock Clock,
        SimulationModeController Controller, CelestialBody Body) NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(fixedDeltaTime: 0.02);
        return (system, clock, new SimulationModeController(clock), system["Highlands"]);
    }

    // ---- acceptance (f): determinism, bounds, validation ----------------

    [Fact]
    public void HeightAt_IsBitDeterministic_AcrossInstances()
    {
        var a = new TerrainModel(42, 6000.0, 0.4, 8);
        var b = new TerrainModel(42, 6000.0, 0.4, 8);
        var rngFree = new Vec3d[64];
        for (int i = 0; i < rngFree.Length; i++)
        {
            double u = -1.0 + 2.0 * i / 63.0, v = Math.IEEERemainder(i * 0.7, 1.0);
            rngFree[i] = new Vec3d(u, v, 1.0 - Math.Abs(u * v)).Normalized();
        }
        foreach (Vec3d dir in rngFree)
            Assert.Equal(a.HeightAt(dir), b.HeightAt(dir));   // bit-equal
    }

    [Fact]
    public void HeightAt_RespectsTheAmplitudeBound_AndVaries()
    {
        var terrain = new TerrainModel(7, 6000.0, 0.4, 8);
        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < 4096; i++)
        {
            double golden = i * 2.399963229728653;   // golden-angle sphere sweep
            double z = 1.0 - 2.0 * (i + 0.5) / 4096.0;
            double r = Math.Sqrt(1.0 - z * z);
            Vec3d dir = new(r * Math.Cos(golden), r * Math.Sin(golden), z);
            double h = terrain.HeightAt(dir);
            Assert.InRange(h, -6000.0, 6000.0);      // hard bound (convex blends)
            min = Math.Min(min, h); max = Math.Max(max, h);
        }
        Assert.True(max - min > 1000.0, $"terrain suspiciously flat: [{min}, {max}]");
    }

    [Fact]
    public void HeightAt_IsContinuous_AcrossLatticeCells()
    {
        var terrain = new TerrainModel(3, 6000.0, 0.4, 8);
        Vec3d dir = new Vec3d(0.3, -0.5, 0.81).Normalized();
        Vec3d step = new Vec3d(-0.5, 0.2, 0.84).Normalized() * 1e-9;
        double here = terrain.HeightAt(dir);
        double there = terrain.HeightAt((dir + step).Normalized());
        Assert.True(Math.Abs(here - there) < 1.0e-2,
            $"1e-9 rad step moved height by {Math.Abs(here - there)} m");
    }

    [Fact]
    public void Validation_RejectsBadTerrainAndTallTerrainUnderAtmospheres()
    {
        Assert.Throws<InvalidOperationException>(
            () => new TerrainModel(1, -5.0, 0.4, 8).Validate());
        Assert.Throws<InvalidOperationException>(
            () => new TerrainModel(1, 5.0, 0.0, 8).Validate());
        Assert.Throws<InvalidOperationException>(
            () => new TerrainModel(1, 5.0, 0.4, 13).Validate());

        // Amplitude and sea level must stay below the atmosphere top —
        // rails must always meet the forced-entry event first.
        string tooTall = SystemJson.Replace("\"amplitude\": 6000.0", "\"amplitude\": 2.0e5");
        Assert.ThrowsAny<Exception>(() => StarSystem.LoadFromJson(tooTall));
        string deepSea = SystemJson.Replace("\"seaLevel\": 0.0", "\"seaLevel\": 2.0e5");
        Assert.ThrowsAny<Exception>(() => StarSystem.LoadFromJson(deepSea));
    }

    [Fact]
    public void SurfaceRadiusAt_TakesTheHigherOfTerrainAndOcean()
    {
        (StarSystem _, _, _, CelestialBody body) = NewWorld();
        var terrain = body.Terrain!.Value;

        // Sample until both regimes are seen: land above sea, sea above land.
        bool sawLand = false, sawSea = false;
        for (int i = 0; i < 512 && !(sawLand && sawSea); i++)
        {
            double golden = i * 2.399963229728653;
            double z = 1.0 - 2.0 * (i + 0.5) / 512.0;
            double r = Math.Sqrt(1.0 - z * z);
            Vec3d dir = new(r * Math.Cos(golden), r * Math.Sin(golden), z);
            double h = terrain.HeightAt(dir);
            double surface = body.SurfaceRadiusAt(dir);
            if (h > 0.0) { Assert.Equal(body.Radius + h, surface); sawLand = true; }
            else { Assert.Equal(body.Radius, surface); sawSea = true; }   // sea = 0
        }
        Assert.True(sawLand && sawSea, "sample never saw both land and ocean");
    }

    // ---- acceptance (g): touchdown on terrain, LANDED, takeoff ----------

    [Fact]
    public void Touchdown_LandsAtSurfaceRadius_OnTerrain()
    {
        (Vessel vessel, SimulationModeController controller, SimClock clock,
            CelestialBody body) = DropOntoTerrain();

        Assert.Equal(VesselMode.Landed, vessel.Mode);
        double landedRadius = vessel.LandedBodyFixedPosition.Length;
        double expected = body.SurfaceRadiusAt(vessel.LandedBodyFixedPosition);
        Assert.True(Math.Abs(landedRadius - expected) <= 1e-9 * expected,
            $"landed at {landedRadius}, surface {expected}");
        // Actually ON TERRAIN (above the datum sphere), not the sphere.
        Assert.True(landedRadius > body.Radius + 1.0,
            $"landed at {landedRadius - body.Radius} m — site was supposed to be a highland");

        // LANDED analytic through heavy warp: bit-exact body-fixed point.
        Vec3d frozen = vessel.LandedBodyFixedPosition;
        for (int i = 0; i < 20; i++)
            controller.Advance(1_000_000);
        Assert.Equal(frozen, vessel.LandedBodyFixedPosition);
        Assert.Equal(VesselMode.Landed, vessel.Mode);

        // Takeoff inherits ω × r on the terrain site.
        controller.SwitchToPhysics(vessel);
        Vec3d expectedVelocity = body.Rotation!.Value.SurfaceVelocityAt(vessel.PhysicsPosition);
        Assert.True((vessel.PhysicsVelocity - expectedVelocity).Length
                        <= 1e-9 * Math.Max(1.0, expectedVelocity.Length),
            $"takeoff velocity {vessel.PhysicsVelocity} vs ω×r {expectedVelocity}");
    }

    [Fact]
    public void Splashdown_LandsAtTheWaterRadius_WhereTerrainIsBelowSea()
    {
        // Ocean world: sea level raised far above the terrain everywhere.
        string ocean = SystemJson
            .Replace("\"amplitude\": 6000.0", "\"amplitude\": 100.0")
            .Replace("\"seaLevel\": 0.0", "\"seaLevel\": 500.0");
        StarSystem system = StarSystem.LoadFromJson(ocean);
        CelestialBody body = system["Highlands"];
        var clock = new SimClock(fixedDeltaTime: 0.02);
        var controller = new SimulationModeController(clock);
        Vessel vessel = DropVessel(body, controller);

        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 200_000)
            controller.Advance(1);
        Assert.Equal(VesselMode.Landed, vessel.Mode);
        double expected = body.Radius + 500.0;   // the water radius everywhere
        Assert.True(Math.Abs(vessel.LandedBodyFixedPosition.Length - expected)
                        <= 1e-9 * expected,
            $"splashed at {vessel.LandedBodyFixedPosition.Length}, water {expected}");
    }

    // ---- save schema v4 --------------------------------------------------

    [Fact]
    public void SaveLoadSave_ByteIdentical_WithTerrainAndOcean()
    {
        (Vessel vessel, SimulationModeController controller, SimClock clock,
            CelestialBody body) = DropOntoTerrain();
        StarSystem system = StarSystem.LoadFromJson(SystemJson);  // unused; see below

        var bodyController = new BodyStateController(_lastSystem!, clock, controller, 0UL);
        string first = SaveGame.Save(_lastSystem!, clock, controller, bodyController);
        SaveGame.LoadResult loaded = SaveGame.Load(first);
        string second = SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController);
        Assert.Equal(first, second);

        // The reloaded body carries the same terrain: surface of record
        // agrees bit-exactly at the landed site.
        CelestialBody reloadedBody = loaded.System["Highlands"];
        Vessel reloadedVessel = loaded.Controller.Vessels[0];
        Assert.Equal(VesselMode.Landed, reloadedVessel.Mode);
        Assert.Equal(vessel.LandedBodyFixedPosition, reloadedVessel.LandedBodyFixedPosition);
        Assert.Equal(
            body.SurfaceRadiusAt(vessel.LandedBodyFixedPosition),
            reloadedBody.SurfaceRadiusAt(reloadedVessel.LandedBodyFixedPosition));
    }

    private const string SphereOnlyJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Highlands", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0905, "epochAngle": 0.0, "epoch": 0.0 },
          "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                          "topAltitude": 1.4e5, "composition": "N2/O2" }
        }
      ]
    }
    """;

    // ---- acceptance (h): terrain must not perturb ANY atmospheric number

    [Fact]
    public void Acceptance_H_AtmosphericNumbers_BitIdentical_WithAndWithoutTerrain()
    {
        // Two worlds differing ONLY in the terrain/sea keys; identical
        // reentry segments high above the peaks must be BIT-identical —
        // density, drag, q/heat, and integration never see the terrain.
        (Vessel Vessel, SimulationModeController Controller) Start(string json)
        {
            StarSystem system = StarSystem.LoadFromJson(json);
            CelestialBody body = system["Highlands"];
            var controller = new SimulationModeController(new SimClock(0.02));
            Vec3d start = new Vec3d(0.3, -0.2, 0.93).Normalized() * (body.Radius + 8.0e4);
            var vessel = new Vessel("Probe", body,
                OrbitalMechanics.FromStateVectors(
                    start, new Vec3d(-1200.0, 400.0, -900.0),
                    body.GravitationalParameter, 0.0),
                massKg: 1200.0) { DragArea = 6.0 };
            controller.Register(vessel);
            controller.SwitchToPhysics(vessel);
            return (vessel, controller);
        }

        (Vessel terrainVessel, SimulationModeController terrainCtl) = Start(SystemJson);
        (Vessel sphereVessel, SimulationModeController sphereCtl) = Start(SphereOnlyJson);
        for (int i = 0; i < 2_000; i++)   // 40 s, altitude stays >> amplitude
        {
            terrainCtl.Advance(1);
            sphereCtl.Advance(1);
            Assert.Equal(sphereVessel.PhysicsPosition, terrainVessel.PhysicsPosition);
            Assert.Equal(sphereVessel.PhysicsVelocity, terrainVessel.PhysicsVelocity);
        }
        Assert.Equal(sphereVessel.PeakDynamicPressure, terrainVessel.PeakDynamicPressure);
        Assert.Equal(sphereVessel.PeakHeatFluxProxy, terrainVessel.PeakHeatFluxProxy);

        // Forced-entry prediction identical too (rails deorbit ellipse).
        CelestialBody terrainBody = StarSystem.LoadFromJson(SystemJson)["Highlands"];
        CelestialBody sphereBody = StarSystem.LoadFromJson(SphereOnlyJson)["Highlands"];
        double rAp = terrainBody.Radius + 2.5e5, rPe = terrainBody.Radius + 5.0e4;
        var ellipse = new OrbitalElements(
            (rAp + rPe) / 2.0, (rAp - rPe) / (rAp + rPe), 0.3, 0.1, 0.2, Math.PI, 0.0,
            terrainBody.GravitationalParameter);
        var clockA = new SimClock(0.02);
        var clockB = new SimClock(0.02);
        Assert.Equal(
            TrajectoryPredictor.NextAtmosphereEntry(sphereBody, ellipse, clockB, clockB.Now),
            TrajectoryPredictor.NextAtmosphereEntry(terrainBody, ellipse, clockA, clockA.Now));
    }

    // ---- noise field integrity (review wf_5fa90467) ----------------------

    [Fact]
    public void HeightAt_DependsOnAllThreeCoordinates()
    {
        // A hash that drops a coordinate (z-independent banding) must fail.
        var terrain = new TerrainModel(11, 5000.0, 0.4, 6);
        int equalZ = 0, equalX = 0;
        for (int i = 0; i < 64; i++)
        {
            double u = -0.9 + 1.8 * i / 63.0;
            Vec3d dir = new Vec3d(u, 0.4, Math.Sqrt(Math.Max(0.01, 1.0 - u * u - 0.16)))
                .Normalized();
            if (terrain.HeightAt(dir) ==
                terrain.HeightAt(new Vec3d(dir.X, dir.Y, -dir.Z).Normalized()))
                equalZ++;
            if (terrain.HeightAt(dir) ==
                terrain.HeightAt(new Vec3d(-dir.X, dir.Y, dir.Z).Normalized()))
                equalX++;
        }
        Assert.True(equalZ < 3, $"field looks z-independent ({equalZ}/64 mirrored matches)");
        Assert.True(equalX < 3, $"field looks x-independent ({equalX}/64 mirrored matches)");
    }

    [Fact]
    public void Validation_RejectsFeatureScaleTooSmallForOctaves()
    {
        // Lattice coordinates would saturate int32 (quality cliff, §33).
        Assert.Throws<InvalidOperationException>(
            () => new TerrainModel(1, 100.0, 1e-7, 12).Validate());
        new TerrainModel(1, 100.0, 1e-3, 8).Validate();   // comfortably legal
    }

    // ---- helpers ---------------------------------------------------------

    private StarSystem? _lastSystem;

    private (Vessel, SimulationModeController, SimClock, CelestialBody) DropOntoTerrain()
    {
        // Find a HIGHLAND direction (h > +1000 m) so the landing provably
        // happens above the datum sphere, then drop wind-matched onto it.
        (StarSystem system, SimClock clock,
            SimulationModeController controller, CelestialBody body) = NewWorld();
        _lastSystem = system;
        var terrain = body.Terrain!.Value;
        Vec3d site = default;
        for (int i = 0; i < 4096; i++)
        {
            double golden = i * 2.399963229728653;
            double z = 1.0 - 2.0 * (i + 0.5) / 4096.0;
            double r = Math.Sqrt(1.0 - z * z);
            Vec3d dir = new(r * Math.Cos(golden), r * Math.Sin(golden), z);
            if (terrain.HeightAt(dir) > 1000.0) { site = dir; break; }
        }
        Assert.NotEqual(default, site);

        Vessel vessel = DropVessel(body, controller, site);
        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 200_000)
        {
            controller.Advance(1);
            // Anti-tunneling pin (review wf_5fa90467: a mutant that kept
            // the datum-sphere CROSSING check but the elevated SNAP passed
            // every test — the vessel fell through the mountain and the
            // snap re-elevated it). Integration must never carry the
            // vessel meaningfully below the surface of record.
            if (vessel.Mode == VesselMode.Physics)
            {
                Vec3d bodyFixed = body.Rotation!.Value.ToBodyFixed(
                    vessel.PhysicsPosition, clock.CurrentSeconds);
                double surface = body.SurfaceRadiusAt(bodyFixed);
                Assert.True(vessel.PhysicsPosition.Length >= surface - 5.0,
                    $"tunneled {surface - vessel.PhysicsPosition.Length:F1} m below the surface");
            }
        }
        Assert.Equal(VesselMode.Landed, vessel.Mode);
        return (vessel, controller, clock, body);
    }

    private static Vessel DropVessel(
        CelestialBody body, SimulationModeController controller, Vec3d site = default)
    {
        if (site == default)
            site = new Vec3d(1.0, 0.0, 0.0);
        Vec3d dropPoint = site.Normalized() * (body.Radius + body.Atmosphere!.Value.TopAltitude
            - 1.0e4);   // inside the atmosphere: no forced-entry event races
        Vec3d wind = body.Rotation!.Value.SurfaceVelocityAt(dropPoint);
        var vessel = new Vessel("Lander", body,
            OrbitalMechanics.FromStateVectors(
                dropPoint, wind, body.GravitationalParameter, 0.0),
            massKg: 1500.0) { DragArea = 8.0 };
        controller.Register(vessel);
        controller.SwitchToPhysics(vessel);
        return vessel;
    }
}
