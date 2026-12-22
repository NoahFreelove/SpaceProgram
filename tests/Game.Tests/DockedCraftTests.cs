using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Craft joined at their ports: one craft while it lasts, the same two as before when it is over.</summary>
public class DockedCraftTests
{
    /// <summary>A small capsule with a port on its nose, lopsided enough for every axis to matter.</summary>
    internal static CraftLoadout Ship() => Lit(Compile(new("ship", "Ship", [
        new("pod", "command-S"), new("door", "dock-S", "pod", DesignSocket.Top), new("tank", "tank-S", "pod"), new("engine", "vacuum-S", "tank"),
        new("split", "decoupler-S", "engine"), new("lower", "tank-S-short", "split"), new("motor", "starter-S", "lower"),
        new("jets", "rcs-block", "tank", DesignSocket.Side, 45, 1, 4), new("flask", "mono-side", "tank", DesignSocket.Side, 90, .6),
            new("box", "battery-side", "tank", DesignSocket.Side, 10, 1.4)])));

    /// <summary>A tank with a door at the top, one at the side and one below.</summary>
    internal static CraftLoadout Store() => Lit(Compile(new("store", "Store", [
        new("core", "probe-S"), new("top", "dock-S", "core", DesignSocket.Top), new("tank", "tank-S-long", "core"), new("motor", "vacuum-S", "tank"),
        new("side", "dock-side", "tank", DesignSocket.Side, 30, 2.5), new("wing", "solar-wing", "tank", DesignSocket.Side, 200, 1),
            new("ring", "decoupler-S", "motor"), new("bottom", "dock-S", "ring")])));

    /// <summary>With the first stage fired, as anything that has reached orbit would be.</summary>
    private static CraftLoadout Lit(CraftBlueprint blueprint)
    {
        var made = new CraftLoadout(blueprint); var stage = made.RemainingStages[0]; Assert.Empty(stage.SeparatorInstanceIds);
        Assert.NotEmpty(stage.ArmEngineGroupIds);
        made.State = made.State with { Engines = made.State.Engines.Select(e => e with { Armed = e.Armed || stage.ArmEngineGroupIds.Contains(e.Id) }).ToArray(),
            NextStage = 1 };
        return made;
    }
    private static CraftBlueprint Compile(CraftDesign design)
    {
        var made = DesignCompiler.Compile(design, CraftDesignTests.Catalog); Assert.True(made.CanFly, string.Join(" ", made.Issues.Select(i => i.Message)));
        return made.Blueprint!;
    }
    private static (CraftLoadout Pair, DockedCraft Result) Dock(CraftLoadout host, string port, CraftLoadout guest, string other, double roll = .4,
        string hostName = "Ship", string guestName = "Store")
    {
        var made = CraftAssembly.Dock(host.Assembly, host.State, port, hostName, guest.Assembly, guest.State, other, guestName, roll);
        return (new(made.Assembly.Blueprint, made.State), made);
    }
    private static void Close(Vec3d expected, Vec3d actual, double tolerance = 1e-9) =>
        Assert.True((expected - actual).Length < tolerance, $"{expected} and {actual} differ by {(expected - actual).Length:E2}");

    [Theory]
    [InlineData("top")] [InlineData("side")] [InlineData("bottom")]
    public void ThePortsMeetFaceToFaceAtTheAskedRoll(string port)
    {
        var (pair, made) = Dock(Ship(), "door", Store(), port, .7); var a = pair.Assembly;
        DockFace mine = Ship().Assembly.FaceOf(Ship()["door"].Index)!.Value; int theirs = a.IndexOf(made.Renamed[port]);
        // The docked port has no free end in the tree's sense only if something is stacked on it, so its face can still be asked for.
        DockFace other = a.FaceOf(theirs)!.Value;
        Close(mine.Position, other.Position); Close(-mine.Axis, other.Axis); Assert.Equal(.7, CraftAssembly.RollBetween(mine, other, QuatD.Identity), 9);
        Assert.Equal(2, a.Sections.Count); Assert.Equal(["Ship", "Store"], a.Sections.Select(s => s.Name));
        Assert.Equal(Ship().Parts.Count + Store().Parts.Count, pair.Parts.Count);
    }

    [Theory]
    [InlineData("top")] [InlineData("side")] [InlineData("bottom")]
    public void ThePairWeighsAndTurnsLikeItsHalves(string port)
    {
        CraftLoadout ship = Ship(), store = Store(); var (pair, made) = Dock(ship, "door", store, port); var a = ship.Mass(); var b = store.Mass();
        var all = pair.Mass();
        var root = pair[made.Renamed["core"]].Pose; var own = store["core"].Pose; QuatD turn = (root.Orientation * own.Orientation.Conjugate()).Normalized();
        Vec3d origin = root.Position - turn.Rotate(own.Position);
        Vec3d theirs = origin + turn.Rotate(b.CenterOfMass), center = (a.CenterOfMass * a.MassKg + theirs * b.MassKg) / (a.MassKg + b.MassKg);
        Assert.Equal(a.MassKg + b.MassKg, all.MassKg, 6); Close(center, all.CenterOfMass);
        var sum = a.InertiaAboutCom!.Value.Shifted(a.MassKg, a.CenterOfMass - center) + b.InertiaAboutCom!.Value.Rotated(turn).Shifted(b.MassKg,
            theirs - center);
        foreach (var axis in new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ, new Vec3d(1, 2, -3) }) Close(sum.Multiply(axis),
            all.InertiaAboutCom!.Value.Multiply(axis), 1e-9 * sum.Izz);
    }

    [Fact]
    public void StoresAddUpAndOnlyTheHostsEnginesStayArmed()
    {
        CraftLoadout ship = Ship(), store = Store(); var (pair, _) = Dock(ship, "door", store, "top");
        Assert.Equal(ship.FuelKg + store.FuelKg, pair.FuelKg, 9);
        Assert.Equal(ship.ChargeCapacityJoules + store.ChargeCapacityJoules, pair.ChargeCapacityJoules);
        Assert.Equal(ship.CrewCapacity + store.CrewCapacity, pair.CrewCapacity);
        Assert.Equal(ship.ActiveEngines.Select(e => e.Id), pair.ActiveEngines.Select(e => e.Id));
        Assert.Contains(pair.State.Engines, e => e is { Armed: false, Resting: true });
        Assert.True(pair.RemainingStages.Count == ship.RemainingStages.Count + store.RemainingStages.Count);
        var saved = JsonSerializer.Serialize((pair.Assembly.Blueprint, pair.State).State, GameJson.Options);
        Assert.Equal(saved, JsonSerializer.Serialize(JsonSerializer.Deserialize<CraftState>(saved, GameJson.Options), GameJson.Options));
        string print = pair.SaveBlueprint(); Assert.Equal(print, CraftLoadout.LoadBlueprint(print).SaveBlueprint());
    }

    [Theory]
    [InlineData("top")] [InlineData("side")] [InlineData("bottom")]
    public void UndockingGivesBothCraftBackAsTheyWere(string port)
    {
        CraftLoadout ship = Ship(), store = Store(); var (pair, made) = Dock(ship, "door", store, port);
        var plan = pair.Assembly.PlanUndock(pair.State, "door");
        Assert.Equal(2, plan.Components.Count); Assert.True(plan.Components[0].IsPlayerComponent);
        Assert.Equal(["Ship", "Store"], plan.Components.Select(c => c.Name));
        CraftLoadout first = new(plan.Components[0].Blueprint, plan.Components[0].State), second = new(plan.Components[1].Blueprint, plan.Components[1].State);
        Assert.Equal(ship.Parts.Select(p => (p.Id, p.Pose)), first.Parts.Select(p => (p.Id, p.Pose)));
        Assert.Equal(ship.RemainingStages.Select(s => s.Id), first.RemainingStages.Select(s => s.Id));
        Assert.Equal(ship.ActiveEngines.Select(e => e.Id), first.ActiveEngines.Select(e => e.Id));
        Assert.Equal(store.ActiveEngines.Count(), second.ActiveEngines.Count());
        foreach (var p in store.Parts) { var now = second[made.Renamed[p.Id]]; Close(p.Pose.Position,
            now.Pose.Position); Assert.True(Math.Abs(QuatD.Dot(p.Pose.Orientation, now.Pose.Orientation)) > 1 - 1e-12); }
        foreach (var p in second.Parts) Close(pair[p.Id].Pose.Position, plan.Components[1].ToSource(p.Pose.Position));
        Close(pair.Assembly.FaceOf(pair["door"].Index)!.Value.Axis, plan.Components[1].OutwardDirection);
    }

    [Fact]
    public void ALongChainComesApartInTheMiddleAndRemembersEveryName()
    {
        var (two, _) = Dock(Store(), "top", Ship(), "door", 0, "Store", "Ship"); var (three, made) = Dock(two, "side", Store(), "side", 1, "Store", "Annexe");
        var (four, _) = Dock(three, made.Renamed["top"], Ship(), "door", 0, "Store", "Late");
        Assert.Equal(["Annexe", "Late", "Ship", "Store"], four.Assembly.Sections.Select(s => s.Name).Order());
        var plan = four.Assembly.PlanUndock(four.State, "side"); Assert.Equal(2, plan.Components.Count);
        CraftAssembly near = CraftAssembly.Compile(plan.Components[0].Blueprint), far = CraftAssembly.Compile(plan.Components[1].Blueprint);
        Assert.Equal(["Store", "Ship"], near.Sections.Select(s => s.Name)); Assert.Equal(["Annexe", "Late"], far.Sections.Select(s => s.Name));
        Assert.Equal("Annexe", plan.Components[1].Name);
        Assert.Equal(four.Parts.Count, near.Poses.Count + far.Poses.Count);
    }

    [Fact]
    public void WhatHoldsThePairTogetherIsThePortAndNotTheTree()
    {
        // The store's own root hangs from the ship's port in the tree, but its bottom port made the connection: firing the ring
        // above that port sets the store free and leaves the port behind.
        CraftLoadout store = Store(); var (pair, made) = Dock(Ship(), "door", store, "bottom");
        int stage = pair.RemainingStages.ToList().FindIndex(s => s.SeparatorInstanceIds.Contains(made.Renamed["ring"]));
        Assert.True(stage > 0); var plan = pair.Assembly.PlanSeparation(pair.State with { NextStage = stage });
        // The port has nothing on its upper side in this design, so the separator and all above it go together.
        Assert.Equal(2, plan.Components.Count); var freed = plan.Components[1]; Assert.Equal("Store", freed.Name); Assert.True(freed.HasCommand);
        Assert.Contains(freed.Blueprint.Parts, p => p.Id == made.Renamed["core"]);
        Assert.Contains(plan.Components[0].Blueprint.Parts, p => p.Id == made.Renamed["bottom"]); Assert.Single(plan.Components[0].Blueprint.Docks!);
        Assert.Equal(pair.Parts.Count, plan.Components.Sum(c => c.Blueprint.Parts.Count));
        foreach (var c in plan.Components) foreach (var pose in CraftAssembly.Compile(c.Blueprint).Poses) Close(pair[pose.InstanceId].Pose.Position,
            c.ToSource(pose.Position));
    }

    [Fact]
    public void TheControlsCanBeTakenFromTheOtherSide()
    {
        var (pair, made) = Dock(Ship(), "door", Store(), "side"); var turned = pair.Assembly.PlanFlyFrom(pair.State, 1);
        var flown = new CraftLoadout(turned.Blueprint, turned.State);
        Assert.Equal("Store", turned.Name); Assert.Equal(made.Renamed["core"], flown.Parts[0].Id);
        Assert.Equal([made.Renamed["motor"]], flown.ActiveEngines.Select(e => e.Id));
        Assert.All(flown.RemainingStages.Take(1), s => Assert.Contains(made.Renamed["ring"], s.SeparatorInstanceIds));
        foreach (var p in flown.Parts) Close(pair[p.Id].Pose.Position, turned.ToSource(p.Pose.Position));
        Assert.Equal(pair.MassKg, flown.MassKg, 9); Close(pair.Mass().CenterOfMass, turned.ToSource(flown.Mass().CenterOfMass));
        var back = flown.Assembly.PlanFlyFrom(flown.State, flown.Assembly.Sections.Single(s => s.Name == "Ship").Index);
        var again = new CraftLoadout(back.Blueprint, back.State);
        Assert.Equal(pair.ActiveEngines.Select(e => e.Id), again.ActiveEngines.Select(e => e.Id));
        foreach (var p in again.Parts) Close(pair[p.Id].Pose.Position, p.Pose.Position);
        // Undocking after that still gives each craft its own engines and name.
        var apart = flown.Assembly.PlanUndock(flown.State, "door"); Assert.Equal(["Store", "Ship"], apart.Components.Select(c => c.Name));
        Assert.Equal(["Store", "Ship"], flown.Assembly.Sections.Select(s => s.Name));
        Assert.Contains(apart.Components[1].State.Engines, e => e.Armed);
        Assert.DoesNotContain(apart.Components.SelectMany(c => c.State.Engines), e => e.Resting);
    }

    [Fact]
    public void OnlyFreePortsOfOneSizeJoin()
    {
        var (pair, _) = Dock(Ship(), "door", Store(), "top");
        Assert.Throws<InvalidDataException>(() => Dock(pair, "door", Store(), "side"));
        Assert.Throws<InvalidDataException>(() => Dock(Ship(), "pod", Store(), "side"));
        var large = new CraftLoadout(Compile(new("big", "Big", [new("core", "probe-M"), new("door", "dock-M", "core", DesignSocket.Top)])));
        Assert.Throws<InvalidDataException>(() => Dock(Ship(), "door", large, "door"));
        // A blueprint that claims a joint it does not have is refused rather than flown.
        Assert.Throws<InvalidDataException>(() => CraftAssembly.Compile(pair.Assembly.Blueprint with { Docks = null }));
        Assert.Throws<InvalidDataException>(() => CraftAssembly.Compile(Ship().Assembly.Blueprint with { Docks = [new("door", "tank", "tank", "A", "B")] }));
    }

    [Fact]
    public void EveryPortOnTheShelfMatesWithItself()
    {
        var ports = TestWorld.Content.All<PartDefinition>("parts").Where(p => p.Docking is not null).ToArray(); Assert.Equal(4, ports.Length);
        Assert.Equal([PartSize.XS, PartSize.S, PartSize.S, PartSize.M], ports.OrderBy(p => p.Top).Select(p => p.Top));
        foreach (var p in ports) { Assert.True(p.Docking!.CaptureSpeed is > .2 and < 1); Assert.InRange(p.Docking.ReachMeters, .1,
            .5); Assert.False(string.IsNullOrWhiteSpace(p.Description)); }
    }
}
