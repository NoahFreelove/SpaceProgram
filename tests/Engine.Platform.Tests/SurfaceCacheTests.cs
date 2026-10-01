using System;
using System.Reflection;
using Demo.Phase13b;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Xunit;

namespace Engine.Platform.Tests;

public class SurfaceCacheTests
{
    [Fact]
    public void HyperbolicOrbitCacheTracksParentSoiWithoutRebuildingUnchangedShape()
    {
        var system = StarSystem.LoadFromJson("""{"name":"Sun","mu":1e20,"radius":1e7,"children":[{"name":"Terra","mu":1e14,"radius":1e5,"orbit":{"a":1e9,"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0}}]}""");
        var body = system["Terra"];
        var orbit = new OrbitalElements(-1e6, 1.5, 0, 0, 0, 0, 0, 1e14);
        var type = typeof(Phase13bApp).GetNestedType("OrbitLineCache", BindingFlags.NonPublic)!;
        var cache = Activator.CreateInstance(type, true)!;
        var refresh = type.GetMethod("Refresh")!;
        var shape = type.GetField("Shape")!;
        refresh.Invoke(cache, [body, orbit]);
        var before = (Vec3d[])shape.GetValue(cache)!;
        refresh.Invoke(cache, [body, orbit]);
        Assert.Same(before, shape.GetValue(cache));
        double radius = body.SoiRadius * .5;
        typeof(CelestialBody).GetMethod("SetSoiRadiusInternal", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(body, [radius]);
        refresh.Invoke(cache, [body, orbit]);
        var after = (Vec3d[])shape.GetValue(cache)!;
        Assert.NotSame(before, after);
        Assert.All(after, point => Assert.True(point.Length <= radius * (1 + 1e-12)));
    }

    // Keep the demo cache private; reflection follows the existing demo tests.
    private static object Grid() => Activator.CreateInstance(typeof(Phase13bApp).GetNestedType("CraterAmplitudeGrid", BindingFlags.NonPublic)!, [4])!;
    private static void Refresh(object grid, CelestialBody body, long generation) => grid.GetType().GetMethod("RefreshIfStale")!.Invoke(grid, [body, generation]);
    private static int Rebuilds(object grid) => (int)grid.GetType().GetProperty("RebuildCount", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grid)!;
    private static double Amplitude(object grid, LodPatchId id) => (double)grid.GetType().GetMethod("Amplitude")!.Invoke(grid, [id])!;

    [Fact]
    public void UnrelatedGenerationChangesDoNotRebuildButCratersAndReloadDo()
    {
        const string source = """{"name":"Sun","mu":1e20,"radius":1e7,"children":[{"name":"Terra","mu":1e14,"radius":1e5,"orbit":{"a":1e9,"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0}}]}""";
        var system = StarSystem.LoadFromJson(source); var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock); var bodies = new BodyStateController(system, clock, vessels, 42);
        var grid = Grid(); var terra = system["Terra"];
        Refresh(grid, terra, bodies.Generation);
        bodies.SetAtmosphere(terra, new(1, 100, 1000, "test"));
        Refresh(grid, terra, bodies.Generation);
        Assert.Equal(1, Rebuilds(grid));
        bodies.AddCrater(terra, new(Vec3d.UnitX, 1000, 100, 20));
        Refresh(grid, terra, bodies.Generation);
        Assert.Equal(2, Rebuilds(grid));
        Assert.Equal(100, Amplitude(grid, new(0, 0, 0, 0)));
        var loaded = SaveGame.Load(SaveGame.Save(system, clock, vessels, bodies));
        Refresh(grid, loaded.System["Terra"], loaded.BodyController.Generation);
        Assert.Equal(3, Rebuilds(grid));
        Assert.Equal(100, Amplitude(grid, new(0, 0, 0, 0)));
        var restored = loaded.System["Terra"];
        for (int i = 1; i < CelestialBody.MaxCratersPerBody; i++)
            loaded.BodyController.AddCrater(restored, new(Vec3d.UnitX, 2000, 10, 1));
        Refresh(grid, restored, loaded.BodyController.Generation);
        Assert.Equal(4, Rebuilds(grid));
        // At the cap, a larger crater evicts the original small one. Count
        // alone is not a surface revision, even when the body is unchanged.
        loaded.BodyController.AddCrater(restored, new(Vec3d.UnitX, 2000, 200, 1));
        Refresh(grid, restored, loaded.BodyController.Generation);
        Assert.Equal(CelestialBody.MaxCratersPerBody, restored.Craters.Count);
        Assert.Equal(5, Rebuilds(grid));
        Assert.Equal(830, Amplitude(grid, new(0, 0, 0, 0)));
    }
}
