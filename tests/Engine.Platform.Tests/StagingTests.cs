using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Demo.Sandbox;
using Engine.Core;
using Engine.Sim;
using Silk.NET.Input;
using Xunit;

namespace Engine.Platform.Tests;

public class StagingTests
{
    private static CraftLoadout Blueprint(PartSize size = PartSize.S) => SandboxSession.LoadCatalog()
        .Assemble(PartSize.S, EngineRole.Vacuum, 1, true, size, EngineRole.HeavyLift, 2);

    [Fact]
    public void BlueprintRoundTripsInstancesAndConnectsAdaptersAtLargerSizes()
    {
        var craft = Blueprint(PartSize.L);
        var copy = CraftLoadout.LoadBlueprint(craft.SaveBlueprint());
        Assert.Equal(craft.SaveBlueprint(), copy.SaveBlueprint());
        Assert.Equal(craft.Instances.Count, craft.Instances.Select(p => p.Id).Distinct().Count());
        Assert.Equal(2, craft.Parts.Count(p => p.Kind == PartKind.Adapter));
        Assert.True(craft.MassAt(craft.DryMassKg + craft.FuelKg).InertiaAboutCom!.Value.IsInvertible);
        var (upper, booster) = craft.Split();
        Assert.Equal(craft.Instances.Select(p => p.Id), upper.Instances.Concat(booster.Instances).Select(p => p.Id));
        Assert.Equal(craft.DryMassKg, upper.DryMassKg + booster.DryMassKg);
        Assert.Equal(craft.FuelKg, upper.FuelKg + booster.FuelKg);
    }

    [Fact]
    public void BoosterBurnCannotConsumeUpperStageFuelAndChangesMassBalance()
    {
        var s = new SandboxSession(blueprint: Blueprint()) { Throttle = 1, RequestedWarp = 100 };
        Vec3d originalCom = s.Ship.CenterOfMass;
        for (int i = 0; i < 10000 && s.Throttle > 0; i++) s.Tick();
        Assert.Equal(0, s.Throttle);
        Assert.InRange(s.ActiveFuel, 0, s.MaximumThrust / s.Ship.ExhaustVelocity * s.Clock.FixedDeltaTime);
        Assert.True(s.Fuel >= s.Craft.ReservedFuelKg);
        double[] fuel = s.Craft.TankFuel(s.Ship.MassKg);
        for (int i = 0; i < s.Craft.SplitIndex; i++) Assert.Equal(s.Craft.Parts[i].FuelKg, fuel[i]);
        Assert.NotEqual(originalCom, s.Ship.CenterOfMass);
        Assert.Single(s.Controller.Vessels, v => v.Name == "Ranger");
        Assert.Equal(s.Save(), SandboxSession.Load(s.Save()).Save());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SeparationPreservesMassMomentumAndUnburnedBoosterFuel(bool burn)
    {
        var s = new SandboxSession(blueprint: Blueprint());
        if (burn) { s.Throttle = 1; for (int i = 0; i < 100; i++) s.Tick(); }
        double mass = s.Ship.MassKg, time = s.Clock.CurrentSeconds;
        var before = s.Ship.ParentRelativeState(time);
        double fuel = s.ActiveFuel;
        Assert.True(s.Stage());
        var debris = s.Controller.Vessels.Single(v => v.Name == "Ranger-Booster-1");
        Assert.Equal(mass, s.Ship.MassKg + debris.MassKg, 8);
        Vec3d momentum = s.Ship.ParentRelativeState(time).Velocity * s.Ship.MassKg + debris.ParentRelativeState(time).Velocity * debris.MassKg;
        Assert.InRange((momentum - before.Velocity * mass).Length, 0, mass * before.Velocity.Length * 1e-12);
        Assert.Equal(before.Position, s.Ship.ParentRelativeState(time).Position);
        Assert.Equal(before.Position, debris.ParentRelativeState(time).Position);
        Assert.Equal(fuel, debris.MassKg - s.Detached[0].Craft.DryMassKg, 8);
        Assert.Equal(s.Craft.FuelKg, s.ActiveFuel, 8);
        Assert.Equal(0, s.Throttle); Assert.Equal(0, debris.ThrustNewtons);
        string saved = s.Save(); Assert.False(s.Stage()); Assert.Equal(saved, s.Save());
    }

    [Fact]
    public void PoweredSaveBeforeAndAfterSeparationContinuesExactly()
    {
        var s = new SandboxSession(FlightStart.Surface, blueprint: Blueprint()) { Throttle = 1, RequestedWarp = 10 };
        for (int i = 0; i < 100; i++) s.Tick();
        Assert.True(s.Altitude > 100);
        var loaded = SandboxSession.Load(s.Save());
        Assert.Equal(s.Save(), loaded.Save());
        s.Stage(); loaded.Stage();
        Assert.Equal(s.Save(), loaded.Save());
        s.Throttle = loaded.Throttle = .8;
        for (int i = 0; i < 100; i++) { s.Tick(); loaded.Tick(); }
        Assert.Equal(s.Save(), loaded.Save());
        var after = SandboxSession.Load(s.Save());
        Assert.Equal(s.Save(), after.Save());
        for (int i = 0; i < 100; i++) { s.Tick(); after.Tick(); }
        Assert.Equal(s.Save(), after.Save());
    }

    [Fact]
    public void LandedRefusalAndStageKeyKeepCommandsAtTickBoundaries()
    {
        var app = new SandboxApp(new WindowLoop(new WindowLoopOptions()));
        using var loop = new HeadlessLoop(app);
        app.Replace(new SandboxSession(FlightStart.Surface, blueprint: Blueprint()));
        string saved = app.Session.Save(); Assert.False(app.Session.Stage()); Assert.Equal(saved, app.Session.Save());
        app.Session.Throttle = 1; loop.RunTicks(100);
        app.Session.Paused = true;
        app.EnqueueKey(Key.G);
        Assert.Empty(app.Session.Detached);
        loop.RunTicks(1);
        Assert.Single(app.Session.Detached); Assert.Null(app.Error);
    }

    [Fact]
    public void LegacySaveMigratesAndCorruptStageOwnershipIsRefused()
    {
        var s = new SandboxSession();
        var root = JsonNode.Parse(s.Save())!;
        root["Version"] = 1;
        root["Parts"] = new JsonArray(s.Craft.Parts.Select(p => System.Text.Json.JsonSerializer.SerializeToNode(p)).ToArray());
        var migrated = SandboxSession.Load(root.ToJsonString());
        Assert.Equal(s.Ship.MassKg, migrated.Ship.MassKg);
        Assert.Equal(migrated.Save(), SandboxSession.Load(migrated.Save()).Save());
        s = new SandboxSession(blueprint: Blueprint()); s.Stage();
        root = JsonNode.Parse(s.Save())!;
        root["Detached"]![0]!["Blueprint"]!["Parts"]![0]!["Id"] = s.Craft.Instances[0].Id;
        Assert.Throws<InvalidDataException>(() => SandboxSession.Load(root.ToJsonString()));
    }
}
