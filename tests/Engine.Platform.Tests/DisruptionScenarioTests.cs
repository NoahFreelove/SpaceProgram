using System;
using System.Reflection;
using Demo.Phase13b;
using Engine.Sim;
using Xunit;

namespace Engine.Platform.Tests;

public class DisruptionScenarioTests
{
    private static object? Invoke(object instance, string name, params object?[] args) =>
        instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, args);

    private static Phase13bApp NewApp() => new(new WindowLoop(new WindowLoopOptions()));

    [Fact]
    public void CountdownSurvivesReloadAndFiresAtExactTick()
    {
        var live = NewApp();
        var restored = NewApp();
        using var a = new HeadlessLoop(live);
        using var b = new HeadlessLoop(restored);
        Invoke(live, "ArmDisruption", new object?[] { null });
        Invoke(restored, "ArmDisruption", new object?[] { null });
        for (int i = 0; i < 20; i++)
        {
            Invoke(live, "CaptureAdvance", 1L);
            Invoke(restored, "CaptureAdvance", 1L);
        }
        Invoke(restored, "CaptureReload");
        // Avoid assuming a particular clamp after the event. Both callers
        // request the same ticks and the scheduler owns the boundary.
        for (int i = 0; i < 1479; i++)
        {
            Invoke(live, "CaptureAdvance", 1L);
            Invoke(restored, "CaptureAdvance", 1L);
        }
        Assert.True((bool)Invoke(live, "LunaExists")!);
        Invoke(live, "CaptureAdvance", 1L);
        Invoke(restored, "CaptureAdvance", 1L);
        Assert.Equal(Invoke(live, "CaptureSave"), Invoke(restored, "CaptureSave"));
        Assert.False((bool)Invoke(live, "LunaExists")!);
        Assert.Equal(1200, ((Engine.Sim.BodyStateController)typeof(Phase13bApp)
            .GetField("_bodies", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(live)!).DebrisFields[0].Particles.Count);
    }

    [Fact]
    public void VisualQualityDoesNotChangeDisruptionOutcome()
    {
        var low = NewApp();
        var high = NewApp();
        using var a = new HeadlessLoop(low);
        using var b = new HeadlessLoop(high);
        typeof(Phase13bApp).GetField("_visualQuality", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(low, 0);
        typeof(Phase13bApp).GetField("_visualQuality", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(high, 2);
        Invoke(low, "CaptureBurst"); Invoke(high, "CaptureBurst");
        for (int i = 0; i < 100; i++)
        {
            Invoke(low, "CaptureAdvance", 100L);
            Invoke(high, "CaptureAdvance", 100L);
        }
        Assert.Equal(Invoke(low, "CaptureSave"), Invoke(high, "CaptureSave"));
    }

    [Fact]
    public void ReleasingBurnReturnsToManagedCoastWithoutFurtherMassLoss()
    {
        var app = NewApp();
        using var loop = new HeadlessLoop(app);
        var player = (Vessel)typeof(Phase13bApp).GetField("_player",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app)!;
        var command = typeof(Phase13bApp).GetField("_burnCommand", BindingFlags.Instance | BindingFlags.NonPublic)!;
        double initialMass = player.MassKg;
        command.SetValue(app, true);
        loop.RunTicks(1);
        Assert.True(player.MassKg < initialMass);
        Assert.Equal(VesselMode.Physics, player.Mode);
        double afterBurn = player.MassKg;
        command.SetValue(app, false);
        loop.RunTicks(2);
        Assert.Equal(afterBurn, player.MassKg);
        Assert.Equal(VesselMode.Rails, player.Mode);
    }
}
