using Demo.Phase13d;
using Silk.NET.Input;
using Xunit;

namespace Engine.Platform.Tests;

public class ScenarioControlsTests
{
    private static ScenarioApp App() => new(new WindowLoop(new WindowLoopOptions()));

    [Fact]
    public void PersistencePreparationPreservesWorldAndSubsequentEncounter()
    {
        var app = App();
        var world = app.World;
        string initial = world.Save();
        var reference = ScenarioWorld.Load(initial);
        int pending = world.Vessels.Scheduler.PendingCount;
        var nextEvent = world.Vessels.Scheduler.NextEventTime;
        app.PreparePersistence();
        Assert.Same(world, app.World);
        Assert.Equal(initial, world.Save());
        Assert.Equal(pending, world.Vessels.Scheduler.PendingCount);
        Assert.Equal(nextEvent, world.Vessels.Scheduler.NextEventTime);
        Assert.False(app.IsPaused);
        Assert.Null(app.Error);
        double setup = app.PersistencePreparationMs;
        while (world.Clock.TickCount < 3500) { world.Advance(1); reference.Advance(1); }
        string running = world.Save();
        app.PreparePersistence(); // idempotent even after the world has advanced
        Assert.Equal(setup, app.PersistencePreparationMs);
        Assert.Equal(running, world.Save());
        Assert.Same(world, app.World);
        app.ReloadSavedWorld();
        while (app.World.Clock.TickCount < 19000) { app.World.Advance(1); reference.Advance(1); }
        Assert.Equal(reference.Save(), app.World.Save());
    }

    [Fact]
    public void BrokenAuthoringReloadReportsDiagnosticsAndPreservesLiveWorld()
    {
        var app = App();
        app.EnqueueCommand(Key.Space); app.FixedTick();
        var world = app.World;
        string saved = world.Save();
        app.EnqueueCommand(Key.B);
        Assert.Null(Record.Exception(app.FixedTick));
        Assert.Same(world, app.World);
        Assert.Equal(saved, app.World.Save());
        Assert.Contains("event-duplicate-id", app.Error);
        long before = world.Clock.TickCount;
        app.EnqueueCommand(Key.Space); app.FixedTick();
        Assert.False(app.IsPaused);
        Assert.True(app.World.Clock.TickCount > before);
    }

    [Fact]
    public void SlashResetsWarpBeforeNextAdvance()
    {
        var app = App();
        app.EnqueueCommand(Key.Period);
        app.FixedTick();
        Assert.Equal(10, app.RequestedWarp);
        long before = app.World.Clock.TickCount;
        app.EnqueueCommand(Key.Slash);
        app.FixedTick();
        Assert.Equal(1, app.RequestedWarp);
        Assert.Equal(before + 1, app.World.Clock.TickCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScenarioContinuesAfterEncounter(bool burn)
    {
        var app = App();
        for (int i = 0; i < 6; i++) app.EnqueueCommand(Key.Period);
        if (burn) app.EnqueueCommand(Key.W);
        for (int i = 0; i < 10000 && app.World.Clock.CurrentSeconds < 1800; i++)
        {
            app.FixedTick();
            Assert.False(app.IsPaused, $"t={app.World.Clock.CurrentSeconds}: {app.Error}");
        }
        Assert.True(app.World.Clock.CurrentSeconds >= 1800);
        Assert.True(app.World.Ranger.MassKg >= ScenarioWorld.DryMassKg);
        Assert.Equal(0, app.World.Ranger.ThrustNewtons);
        if (burn) Assert.False(app.World.CanBurn);
        Assert.Equal(1000000, app.World.Vessels.ClampWarp(1000000));
    }

    [Fact]
    public void InterceptionLandingDoesNotPauseCoastingClock()
    {
        var app = App();
        while (app.World.Clock.CurrentSeconds < 12) app.FixedTick();
        app.EnqueueCommand(Key.I);
        app.FixedTick();
        for (int i = 0; i < 6; i++) app.EnqueueCommand(Key.Period);
        for (int i = 0; i < 10000 && app.World.Clock.CurrentSeconds < 600; i++)
        {
            app.FixedTick();
            Assert.False(app.IsPaused, $"t={app.World.Clock.CurrentSeconds}: {app.Error}");
        }
        Assert.True(app.World.Clock.CurrentSeconds >= 600);
    }

    [Fact]
    public void FuelCutoffSurvivesMidBurnReload()
    {
        var world = App().World;
        world.Burn(true);
        for (int i = 0; i < 100; i++) world.Advance(100);
        var loaded = ScenarioWorld.Load(world.Save());
        for (int i = 0; i < 2000 && world.CanBurn; i++)
        {
            world.Burn(true); loaded.Burn(true);
            world.Advance(100); loaded.Advance(100);
        }
        Assert.False(world.CanBurn);
        Assert.Equal(world.Save(), loaded.Save());
        Assert.True(world.Ranger.MassKg >= ScenarioWorld.DryMassKg);
        long before = world.Clock.TickCount;
        world.Advance(100);
        Assert.True(world.Clock.TickCount > before);
        Assert.Equal(0, world.Ranger.ThrustNewtons);
    }
}
