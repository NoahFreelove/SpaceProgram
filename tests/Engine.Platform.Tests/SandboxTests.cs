using System;
using System.IO;
using Demo.Sandbox;
using Engine.Sim;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.Input;
using Xunit;

namespace Engine.Platform.Tests;

public class SandboxTests
{
    [Fact]
    public void InitialSandboxSurfaceGeometryDoesNotRequireCraters()
    {
        var session = new SandboxSession();
        foreach (var body in session.System.Bodies)
        {
            var geometry = SandboxApp.CreateSurfaceGeometry(body);
            for (int face = 0; face < 6; face++)
                Assert.Equal(body.Radius, geometry.BuildPatch(new LodPatchId(face, 0, 0, 0)).OriginBodyFixed.Length);
        }
    }

    [Fact]
    public void SurfaceGeometryAfterImpactStillIncludesCraterDepth()
    {
        var session = new SandboxSession();
        var body = session.System["Terra"];
        var before = SandboxApp.CreateSurfaceGeometry(body).BuildPatch(new LodPatchId(1, 0, 0, 0));
        session.Bodies.AddCrater(body, new Crater(-Vec3d.UnitX, 6000, 800, 200));
        var after = SandboxApp.CreateSurfaceGeometry(body).BuildPatch(new LodPatchId(1, 0, 0, 0));
        Assert.Equal(body.Radius, before.OriginBodyFixed.Length);
        Assert.Equal(body.SurfaceRadiusAt(-Vec3d.UnitX), after.OriginBodyFixed.Length);
        Assert.Equal(body.Radius - 800, after.OriginBodyFixed.Length);
    }

    [Fact]
    public void SurfaceStartLaunchesAndPoweredSaveContinuesExactly()
    {
        var flight = new SandboxSession(FlightStart.Surface) { Throttle = 1, RequestedWarp = 10 };
        Assert.Equal(VesselMode.Landed, flight.Ship.Mode);
        for (int i = 0; i < 50; i++) flight.Tick();
        Assert.True(flight.Altitude > 100);
        Assert.True(flight.Fuel < 2000);
        var resumed = SandboxSession.Load(flight.Save());
        Assert.Equal(flight.Save(), resumed.Save());
        for (int i = 0; i < 100; i++) { flight.Tick(); resumed.Tick(); }
        Assert.Equal(flight.Save(), resumed.Save());
    }

    [Fact]
    public void LandingAndLandedWarpSurviveDiskSave()
    {
        var flight = new SandboxSession(FlightStart.Landing) { RequestedWarp = 100 };
        for (int i = 0; i < 5000 && flight.Ship.Mode != VesselMode.Landed; i++) flight.Tick();
        Assert.Equal(VesselMode.Landed, flight.Ship.Mode);
        Assert.Equal(1, flight.RequestedWarp);
        Assert.Equal(0, flight.Throttle);
        Assert.True(flight.Ship.TouchdownSpeed > 0);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            flight.SaveToDisk(path);
            var resumed = SandboxSession.Load(File.ReadAllText(path));
            Assert.Equal(flight.Save(), resumed.Save());
            flight.RequestedWarp = resumed.RequestedWarp = 100;
            for (int i = 0; i < 10; i++) { flight.Tick(); resumed.Tick(); }
            Assert.Equal(flight.Save(), resumed.Save());
            Assert.InRange(resumed.Altitude, 0, resumed.Craft.Height);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { File.Delete(path); File.Delete(path + ".tmp"); }
    }

    [Fact]
    public void FuelCutoffDoesNotPauseOrConsumeDryMassAtHighRequestedWarp()
    {
        var flight = new SandboxSession { Throttle = 1, Direction = BurnDirection.RadialOut, RequestedWarp = 1000000 };
        for (int i = 0; i < 10000 && flight.Throttle > 0; i++) flight.Tick();
        Assert.Equal(0, flight.Throttle);
        Assert.InRange(flight.Ship.MassKg, flight.DryMass, flight.DryMass + 1);
        long tick = flight.Clock.TickCount;
        flight.Tick();
        Assert.True(flight.Clock.TickCount > tick);
        Assert.False(flight.Paused);
        Assert.Equal(flight.Save(), SandboxSession.Load(flight.Save()).Save());
    }

    [Fact]
    public void AuthoredImpactAndAftermathPersistAndTimeKeepsRunning()
    {
        var flight = new SandboxSession { RequestedWarp = 100 };
        for (int i = 0; i < 10000 && flight.Clock.CurrentSeconds < 180; i++) flight.Tick();
        var resumed = SandboxSession.Load(flight.Save());
        for (int i = 0; i < 10000 && flight.Clock.CurrentSeconds < 600; i++) { flight.Tick(); resumed.Tick(); }
        Assert.True(flight.Clock.CurrentSeconds >= 600);
        Assert.NotEmpty(flight.System["Terra"].Craters);
        Assert.Equal(flight.Save(), resumed.Save());
        Assert.Equal(flight.Save(), SandboxSession.Load(flight.Save()).Save());
    }

    [Fact]
    public void MapToggleDoesNotChangeSimulationAndSlashResetsBeforeAdvancing()
    {
        var app = new SandboxApp(new WindowLoop(new WindowLoopOptions()));
        using var loop = new HeadlessLoop(app);
        string before = app.Session.Save();
        app.ToggleMap(); app.ToggleMap();
        Assert.Equal(before, app.Session.Save());
        app.EnqueueKey(Key.Period); loop.RunTicks(1);
        Assert.Equal(10, app.Session.Clock.TickCount);
        app.EnqueueKey(Key.Slash); loop.RunTicks(1);
        Assert.Equal(1, app.Session.RequestedWarp);
        Assert.Equal(11, app.Session.Clock.TickCount);
        app.EnqueueKey(Key.Space); loop.RunTicks(10);
        Assert.Equal(11, app.Session.Clock.TickCount);
        app.EnqueueKey(Key.M); loop.RunTicks(1);
        Assert.True(app.Session.MapView);
        Assert.Equal(app.Session.Save(), SandboxSession.Load(app.Session.Save()).Save());
    }

    [Fact]
    public void BadLoadPreservesCurrentWorldAndReportsError()
    {
        var app = new SandboxApp(new WindowLoop(new WindowLoopOptions()));
        using var loop = new HeadlessLoop(app);
        app.Session.Paused = true;
        var world = app.Session; string saved = world.Save();
        app.Enqueue(() => app.LoadSave("{}")); loop.RunTicks(1);
        Assert.Same(world, app.Session);
        Assert.Equal(saved, app.Session.Save());
        Assert.NotNull(app.Error);
        app.EnqueueKey(Key.Space); loop.RunTicks(1);
        Assert.Equal(1, app.Session.Clock.TickCount);
    }
}
