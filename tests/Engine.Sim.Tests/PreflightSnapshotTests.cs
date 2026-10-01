using System;
using System.Reflection;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

public class PreflightSnapshotTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(20)]
    public void TypedCloneMatchesJsonRestoreAndDoesNotShareMutableWorldState(int ticks)
    {
        var system = StarSystem.LoadFromJson(ScenarioEventTests.WorldJson);
        var clock = new SimClock(.02);
        var vessels = new SimulationModeController(clock);
        var bodies = new BodyStateController(system, clock, vessels, 123);
        vessels.Register(new Vessel("Ranger", system["Terra"], new(2e7, .1, .2, 0, 0, 1, 0, 3.986e14), 1000, 3000));
        var spawn = bodies.BeginTransaction();
        spawn.SpawnDebris(new(system["Terra"], 42, 32, 1000, 1e8, 1.2e8, .01, 1, 0));
        bodies.Commit(spawn);
        bodies.InstallEvents(EventScenario.LoadFromJson("""
            {"events":[{"id":"window","trigger":{"type":"atTime","seconds":0},"effects":[
            {"type":"promoteNBody","bodies":["Luna"],"options":{"maxWindowSimSeconds":0.2},"resolution":{"effects":[
            {"type":"addCrater","target":"Luna","direction":[1,0,0],"radiusMeters":100,"depthMeters":10,"rimHeightMeters":1}]}}]}]}
            """, system));
        for (int i = 0; i < ticks; i++) vessels.Advance(1);
        string before = SaveGame.Save(system, clock, vessels, bodies);
        var method = typeof(SaveGame).GetMethod("CloneForPreflight", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var clone = (SaveGame.LoadResult)method!.Invoke(null, [system, clock, vessels, bodies])!;
        var json = SaveGame.Load(before);
        Assert.Equal(before, SaveGame.Save(clone.System, clone.Clock, clone.Controller, clone.BodyController));
        Assert.NotSame(system["Luna"], clone.System["Luna"]);
        Assert.NotSame(bodies.DebrisFields[0].Particles[0], clone.BodyController.DebrisFields[0].Particles[0]);
        for (int i = 0; i < 30; i++) { clone.Controller.Advance(1); json.Controller.Advance(1); }
        Assert.Equal(SaveGame.Save(json.System, json.Clock, json.Controller, json.BodyController),
            SaveGame.Save(clone.System, clone.Clock, clone.Controller, clone.BodyController));
        clone.BodyController.AddCrater(clone.System["Terra"], new(Vec3d.UnitX, 100, 10, 1));
        Assert.Equal(before, SaveGame.Save(system, clock, vessels, bodies));
    }
}
