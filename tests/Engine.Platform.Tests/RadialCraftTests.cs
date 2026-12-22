using System;
using System.IO;
using System.Linq;
using Demo.Sandbox;
using Engine.Core;
using Xunit;
namespace Engine.Platform.Tests;
public class RadialCraftTests
{
    private static CraftLoadout Craft(int count = 4)
    {
        var c = SandboxSession.LoadCatalog();
        return c.Assemble(PartSize.S, EngineRole.Vacuum, 1, true, PartSize.S, EngineRole.Starter, 2)
            .WithRadials(c, count, PartSize.XS, EngineRole.HeavyLift, 1);
    }
    [Theory] [InlineData(2)] [InlineData(4)]
    public void RadialLaunchAndBothCutsPreserveMassMomentumAndSaveContinuation(int count)
    {
        var s = new SandboxSession(FlightStart.Surface, blueprint: Craft(count)) { Throttle = 1, RequestedWarp = 10 };
        for (int i = 0; i < 100; i++) s.Tick();
        Assert.True(s.Altitude > 100); Assert.Single(s.Controller.Vessels);
        var loaded = SandboxSession.Load(s.Save()); Assert.Equal(s.Save(), loaded.Save());
        double mass = s.Ship.MassKg; Vec3d v = s.Ship.ParentRelativeState(s.Clock.CurrentSeconds).Velocity;
        Assert.True(s.Stage()); Assert.True(loaded.Stage());
        Assert.Equal(count, s.Detached.Count); Assert.Equal(s.Save(), loaded.Save());
        Assert.Equal(mass, s.Controller.Vessels.Sum(x => x.MassKg), 7);
        Vec3d momentum = Vec3d.Zero;
        foreach (var vessel in s.Controller.Vessels) momentum += vessel.ParentRelativeState(s.Clock.CurrentSeconds).Velocity * vessel.MassKg;
        Assert.InRange((momentum - v * mass).Length, 0, 1e-6);
        Assert.InRange((s.Ship.ParentRelativeState(s.Clock.CurrentSeconds).Velocity - v).Length, 0, 1e-8);
        s.Throttle = loaded.Throttle = .7;
        for (int i = 0; i < 30; i++) { s.Tick(); loaded.Tick(); }
        Assert.Equal(s.Save(), loaded.Save());
        Assert.True(s.Stage()); Assert.Equal(count + 1, s.Detached.Count);
        Assert.Equal(s.Save(), SandboxSession.Load(s.Save()).Save());
        s.Throttle = 1; s.Tick(); Assert.True(s.ActiveFuel < s.Craft.FuelKg);
    }
    [Fact]
    public void PureBurnUsesPerEngineExhaustAndReservesUpperFuel()
    {
        var c = Craft(); var state = c.State with { Engines = c.State.Engines.Select(e => e with { Throttle = 1 }).ToArray() };
        var plan = c.Assembly.PlanBurn(state, .02);
        foreach (var g in c.Assembly.Blueprint.EngineGroups)
        foreach (var f in g.Feeds)
        {
            var engine = c.Instances.Single(p => p.Id == f.EngineInstanceId).Definition;
            double before = state.Tanks.Where(t => f.TankInstanceIds.Contains(t.InstanceId)).Sum(t => t.MassKg);
            double after = plan.AfterTick.Tanks.Where(t => f.TankInstanceIds.Contains(t.InstanceId)).Sum(t => t.MassKg);
            bool armed = state.Engines.Single(e => e.Id == g.Id).Armed;
            Assert.Equal(armed ? engine.ThrustNewtons / engine.ExhaustVelocity * .02 : 0, before - after, 10);
        }
        Assert.Equal(c.SaveBlueprint(), CraftLoadout.LoadBlueprint(c.SaveBlueprint()).SaveBlueprint());
    }
    [Fact]
    public void EmptyBranchCutsOffWithoutBorrowingFromAnotherFeed()
    {
        var c = Craft(2); var state = c.State with {
            Tanks = c.State.Tanks.Select(t => t.InstanceId.StartsWith("side-0-") ? t with { MassKg = 0 } : t).ToArray(),
            Engines = c.State.Engines.Select(e => e with { Throttle = 1 }).ToArray() };
        var plan = c.Assembly.PlanBurn(state, .02);
        Assert.Equal(0, plan.Engines.Single(e => e.EngineInstanceId == "side-0-engine").Throttle);
        Assert.Equal(1, plan.Engines.Single(e => e.EngineInstanceId == "side-1-engine").Throttle);
        Assert.All(plan.AfterTick.Tanks, t => Assert.True(t.MassKg >= 0));
    }
    [Fact]
    public void CompileRejectsCyclesSocketsFuelSharingAndBrokenSymmetry()
    {
        var b = Craft().Assembly.Blueprint;
        var nodes = b.Parts.ToArray(); nodes[0] = nodes[0] with { Attachment = new(nodes[^1].Id, AttachmentSocket.Bottom, AttachmentSocket.Top) };
        Assert.Throws<InvalidDataException>(() => CraftAssembly.Compile(b with { Parts = nodes }));
        nodes = b.Parts.ToArray(); int side = Array.FindIndex(nodes, p => p.Id == "side-1-separator");
        nodes[side] = nodes[side] with { Attachment = nodes.Single(p => p.Id == "side-0-separator").Attachment };
        Assert.Throws<InvalidDataException>(() => CraftAssembly.Compile(b with { Parts = nodes }));
        var groups = b.EngineGroups.ToArray(); var feeds = groups[^1].Feeds.ToArray(); feeds[1] = feeds[1] with { TankInstanceIds = feeds[0].TankInstanceIds };
        groups[^1] = groups[^1] with { Feeds = feeds };
        Assert.Throws<InvalidDataException>(() => CraftAssembly.Compile(b with { EngineGroups = groups }));
        nodes = b.Parts.Where(p => !p.Id.StartsWith("side-3-")).ToArray();
        Assert.Throws<InvalidDataException>(() => CraftAssembly.Compile(b with { Parts = nodes }));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void AxialVersion2MigrationPreservesBurnAndSeparatedState(bool separated)
    {
        var s = new SandboxSession(blueprint: Craft(0)) { Throttle = .8 };
        for (int i = 0; i < 50; i++) s.Tick();
        if (separated) { s.Stage(); s.Throttle = .4; s.Tick(); }
        var root = System.Text.Json.Nodes.JsonNode.Parse(s.Save())!;
        root["Version"] = 2;
        root["Parts"] = System.Text.Json.JsonSerializer.SerializeToNode(s.Craft.Instances);
        root["Detached"] = System.Text.Json.JsonSerializer.SerializeToNode(s.Detached.Select(d => new { d.VesselName, Parts = d.Craft.Instances }).ToArray());
        var migrated = SandboxSession.Load(root.ToJsonString());
        Assert.Equal(s.Fuel, migrated.Fuel); Assert.Equal(s.Throttle, migrated.Throttle);
        Assert.Equal(s.Detached.Count, migrated.Detached.Count);
        var copy = SandboxSession.Load(migrated.Save());
        migrated.Tick(); copy.Tick(); Assert.Equal(migrated.Save(), copy.Save());
    }
    [Fact]
    public void BadLaterComponentFailsBeforeLiveMutation()
    {
        var c = Craft(2); var b = c.Assembly.Blueprint;
        // A future stage that cuts the parent of radial branches first would
        // make the remaining radial stage invalid in the retained component.
        var reversed = b with { Stages = b.Stages.Reverse().ToArray() };
        var s = new SandboxSession(blueprint: new CraftLoadout(reversed));
        string before = s.Save();
        Assert.Throws<InvalidDataException>(() => s.Stage());
        Assert.Equal(before, s.Save());
    }
    [Fact]
    public void CompiledBlueprintDefensivelyCopiesCallerLists()
    {
        var b = Craft(2).Assembly.Blueprint; var nodes = b.Parts.ToArray(); var a = CraftAssembly.Compile(b with { Parts = nodes });
        nodes[0] = nodes[0] with { Id = "bad" };
        Assert.NotEqual("bad", a.Blueprint.Parts[0].Id);
        Assert.True(a.ComputeMass(a.CreateInitialState()).InertiaAboutCom!.Value.IsInvertible);
    }
    [Fact]
    public void GuidanceAndFuelAreIndependentOfWarpBatchGrouping()
    {
        var a = new SandboxSession(blueprint: Craft(2)) { Throttle = .5, RequestedWarp = 1 };
        var b = SandboxSession.Load(a.Save()); b.RequestedWarp = 100;
        for (int i = 0; i < 200; i++) a.Tick();
        b.Tick(); b.Tick(); b.RequestedWarp = 1;
        Assert.Equal(a.Save(), b.Save());
    }
}
