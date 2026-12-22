using System;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

public class CraftDesignTests
{
    internal static readonly PartCatalog Catalog = new(TestWorld.Content);

    private static CraftEditor Rocket()
    {
        var e = new CraftEditor(Catalog); Ok(e.Add("command-S")); Ok(e.Add("tank-S", new("command-S"))); Ok(e.Add("starter-S", new("tank-S"))); return e;
    }
    private static EditResult Ok(EditResult r) { Assert.True(r.Ok, r.Message); return r; }
    private static CraftLoadout Loadout(CraftEditor e) { Assert.True(e.Compiled.CanFly, string.Join(" ", e.Issues.Select(i => i.Message))); return new(e.Compiled.Blueprint!); }

    [Fact]
    public void AnEmptyHangarExplainsItselfInsteadOfThrowing()
    {
        var e = new CraftEditor(Catalog);
        Assert.False(e.Compiled.CanFly); Assert.Equal("empty", Assert.Single(e.Issues).Code); Assert.Null(e.Stats); Assert.Empty(e.OpenPorts());
        Assert.False(e.Add("no-such-part").Ok); Assert.False(e.Remove("ghost").Ok); Assert.False(e.Move("ghost", new(null)).Ok); Assert.False(e.Reroot("ghost").Ok);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(6)] [InlineData(8)]
    public void SideMountsRepeatEvenlyAroundTheTank(int copies)
    {
        var e = Rocket(); Ok(e.Add("fin-S", new("tank-S", DesignSocket.Side, 30, .6, copies)));
        var fins = Loadout(e).Parts.Where(p => p.Definition.Kind == PartKind.Fins).ToArray(); Assert.Equal(copies, fins.Length);
        foreach (var fin in fins)
        {
            // Root on the skin, pointing straight out, middle at the asked height above the tank's bottom.
            Assert.Equal(.625, Math.Sqrt(fin.Pose.Position.X * fin.Pose.Position.X + fin.Pose.Position.Z * fin.Pose.Position.Z), 9);
            Assert.Equal(1, Vec3d.Dot(fin.Pose.Orientation.Rotate(Vec3d.UnitX), (fin.Pose.Position with { Y = 0 }).Normalized()), 9);
        }
        Assert.Equal(copies, fins.Select(f => Math.Round(Math.Atan2(f.Pose.Position.Z, f.Pose.Position.X), 6)).Distinct().Count());
        if (copies > 1) { var com = Loadout(e).Mass().CenterOfMass; Assert.Equal(0, com.X, 9); Assert.Equal(0, com.Z, 9); }
    }

    [Fact]
    public void SymmetryCopiesWholeBranchesAndStagesThemTogether()
    {
        var e = Rocket(); string hold = Ok(e.Add("radial-S", new("tank-S", DesignSocket.Side, 0, 1, 3))).Id!;
        string booster = Ok(e.Add("solid-S", new(hold, DesignSocket.Side))).Id!; Ok(e.Add("nose-S", new(booster, DesignSocket.Top)));
        var craft = Loadout(e); Assert.Equal(3, craft.Parts.Count(p => p.Definition.Kind == PartKind.SolidBooster)); Assert.Equal(3, craft.Parts.Count(p => p.Definition.Kind == PartKind.NoseCone));
        Assert.Equal([["starter-S", "solid-S"], ["radial-S"]], e.Stages.Select(s => s.ToArray()));
        // Solids feed only themselves; the core engine drinks from its own tank.
        Assert.All(craft.Assembly.Blueprint.EngineGroups.SelectMany(g => g.Feeds), f => Assert.Equal(f.EngineInstanceId.StartsWith("solid") ? f.EngineInstanceId : "tank-S", Assert.Single(f.TankInstanceIds)));
        var after = craft.Assembly.PlanSeparation(craft.State with { NextStage = 1 });
        Assert.Equal(4, after.Components.Count);
    }

    [Fact]
    public void EveryRefusalSaysWhyInWords()
    {
        var e = Rocket();
        (Placement Where, string Part, string Expected)[] mistakes =
        [
            (new("tank-S"), "tank-S", "already attached"),
            (new("starter-S"), "tank-S", "exhaust"),
            (new("command-S", DesignSocket.Top), "tank-M", "adapter"),
            (new("command-S", DesignSocket.Top), "fin-S", "side of something"),
            (new("tank-S", DesignSocket.Side), "decoupler-S", "end of a stack"),
            (new("tank-S", DesignSocket.Side, 0, 9), "fin-S", "beyond the end"),
            (new("tank-S", DesignSocket.Side, 0, 1, 5), "fin-S", "1, 2, 3, 4, 6 or 8"),
            (new("starter-S", DesignSocket.Side), "fin-S", "Nothing can be fixed"),
            (new("nowhere"), "tank-S", "not on this craft"),
            (new(null), "tank-S", "Attach it to something"),
        ];
        var before = e.Design;
        foreach (var (where, part, expected) in mistakes)
        { var r = e.Add(part, where); Assert.False(r.Ok); Assert.Contains(expected, r.Message); }
        Assert.Same(before, e.Design);
    }

    [Fact]
    public void AnUnbuildableFileStillLoadsAndListsItsProblems()
    {
        var design = new CraftDesign("bad", "Bad", [new("a", "tank-S"), new("b", "warp-drive", "a"), new("c", "tank-M", "a"), new("d", "tank-S", "gone"), new("e", "fin-S", "a", DesignSocket.Side, 0, 1, 7), new("a", "tank-S", "a")]);
        var compiled = DesignCompiler.Compile(design, Catalog); var codes = compiled.Issues.Select(i => i.Code).ToArray();
        Assert.False(compiled.CanFly);
        foreach (string code in new[] { "missing-part", "attachment", "loose", "symmetry", "duplicate-id", "no-command" }) Assert.Contains(code, codes);
        Assert.All(compiled.Issues, i => Assert.EndsWith(".", i.Message));
        var loop = DesignCompiler.Compile(new("loop", "Loop", [new("a", "command-S"), new("b", "tank-S", "c"), new("c", "tank-S", "b")]), Catalog);
        Assert.Contains(loop.Issues, i => i.Code == "loose");
    }

    [Fact]
    public void RemoveMoveAndUndoKeepTheStagingListHonest()
    {
        var e = Rocket(); Ok(e.Add("chute-S", new("command-S", DesignSocket.Top))); Ok(e.SetStages([["starter-S"], ["chute-S"]]));
        var saved = e.Design; Ok(e.Remove("tank-S")); Assert.Equal(["command-S", "chute-S"], e.Design.Parts.Select(p => p.Id)); Assert.Equal([["chute-S"]], e.Design.Stages!);
        Assert.True(e.Undo()); Assert.Same(saved, e.Design); Assert.True(e.Redo()); Assert.Equal(2, e.Design.Parts.Count); e.Undo();
        Assert.False(e.Move("tank-S", new("starter-S")).Ok); // onto its own child
        Ok(e.Add("fin-S", new("tank-S", DesignSocket.Side, 0, .6, 4))); Ok(e.Move("fin-S", new("tank-S", DesignSocket.Side, 45, 1.2, 3)));
        Assert.Equal((45, 1.2, 3), (e.Design.Find("fin-S")!.Angle, e.Design.Find("fin-S")!.Height, e.Design.Find("fin-S")!.Symmetry));
    }

    [Fact]
    public void RerootingDoesNotChangeTheCraft()
    {
        var e = Rocket(); Ok(e.Add("fin-S", new("tank-S", DesignSocket.Side, 10, .6, 3))); var before = e.Stats!;
        Ok(e.Reroot("starter-S")); Assert.Equal("starter-S", e.Design.Root!.Id); var after = e.Stats!;
        Assert.Equal(before.MassKg, after.MassKg, 9); Assert.Equal(before.CenterOfMass.Y, after.CenterOfMass.Y, 9); Assert.Equal(before.DeltaVVacuum, after.DeltaVVacuum, 9);
        Assert.False(e.Reroot("fin-S").Ok);
    }

    [Fact]
    public void ABranchCanBeCopiedElsewhereWithFreshNames()
    {
        var e = Rocket(); Ok(e.Add("decoupler-S", new("starter-S"))); var copy = e.Design.Branch("tank-S").Take(2).ToArray();
        string id = Ok(e.Attach(copy, new("decoupler-S"))).Id!; Assert.Equal("tank-S~2", id); Assert.NotNull(e.Design.Find("starter-S~2"));
        Assert.Equal([["starter-S~2"], ["decoupler-S", "starter-S"]], e.Stages.Select(s => s.ToArray()));
    }

    [Fact]
    public void StagesMixSeparatorsEnginesAndParachutesInAnyOrder()
    {
        var e = Rocket(); Ok(e.Add("chute-S", new("command-S", DesignSocket.Top))); Ok(e.Add("decoupler-S", new("starter-S"))); Ok(e.Add("solid-S", new("decoupler-S")));
        Assert.Equal([["solid-S"], ["decoupler-S", "starter-S"], ["chute-S"]], e.Stages.Select(s => s.ToArray()));
        Ok(e.MoveToStage("chute-S", 1)); Assert.Equal(["decoupler-S", "starter-S", "chute-S"], e.Design.Stages![1]);
        Ok(e.InsertStage("starter-S", 0)); Ok(e.MoveStage(0, 2)); Assert.Equal([["solid-S"], ["decoupler-S", "chute-S"], ["starter-S"]], e.Design.Stages!.Select(s => s.ToArray()));
        var stages = Loadout(e).RemainingStages; Assert.Equal(["chute-S"], stages[1].DeployInstanceIds!);
        Assert.False(e.MoveToStage("tank-S", 0).Ok);
        Ok(e.MoveToStage("starter-S", 0)); Ok(e.MoveStage(1, 0)); Assert.Contains(e.Issues, i => i.Code == "stage-order");
        Ok(e.AutoStage()); Assert.Null(e.Design.Stages);
    }

    [Fact]
    public void DesignsRoundTripThroughJson()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            string json = JsonSerializer.Serialize(design, GameJson.Indented); var again = JsonSerializer.Deserialize<CraftDesign>(json, GameJson.Options)!;
            Assert.Equal(json, JsonSerializer.Serialize(again, GameJson.Indented)); Assert.DoesNotContain("dryMassKg", json);
            Assert.Equal(Catalog.Build(design).MassKg, Catalog.Build(again).MassKg);
        }
    }

    [Fact]
    public void StageNumbersMatchTheRocketEquation()
    {
        var e = Rocket(); Ok(e.Add("decoupler-S", new("starter-S"))); Ok(e.Add("tank-S-long", new("decoupler-S"))); Ok(e.Add("heavy-S", new("tank-S-long")));
        var s = e.Stats!; var heavy = Catalog.Find("heavy-S")!; var starter = Catalog.Find("starter-S")!;
        Assert.Equal(2, s.Stages.Count); double wet = s.MassKg, upper = wet - Catalog.Find("tank-S-long")!.DryMassKg - 4000 - heavy.DryMassKg - Catalog.Find("decoupler-S")!.DryMassKg;
        Assert.Equal(heavy.ExhaustVelocity * Math.Log(wet / (wet - 4000)), s.Stages[0].DeltaVVacuum, 6);
        Assert.Equal(starter.ExhaustVelocity * Math.Log(upper / (upper - 2000)), s.Stages[1].DeltaVVacuum, 6);
        Assert.Equal(4000 * heavy.ExhaustVelocity / heavy.ThrustNewtons, s.Stages[0].BurnSeconds, 6);
        Assert.Equal(heavy.ThrustNewtons * heavy.SeaLevelThrustFactor / (wet * 9.80665), s.LaunchTwr, 9);
        Assert.Equal(s.Cost, s.Stages.Sum(x => x.Cost), 6);
    }

    [Fact]
    public void FinsMoveTheCentreOfPressureBehindTheMass()
    {
        var e = Rocket(); double bare = e.Stats!.StabilityMarginMeters; Assert.True(bare < 0); Assert.Contains(e.Issues, i => i.Code == "unstable");
        Ok(e.Add("fin-M", new("tank-S", DesignSocket.Side, 0, 1, 4))); Ok(e.Move("fin-M", new("tank-S", DesignSocket.Side, 0, .2, 4)));
        Assert.True(e.Stats!.StabilityMarginMeters > bare + .3);
    }

    [Fact]
    public void AFairingHidesItsPayloadUntilItOpens()
    {
        var craft = Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", "switchboard")); int wing = craft.Parts.First(p => p.Definition.Solar is not null).Index;
        Assert.True(craft.Aero.IsEnclosed(wing)); Assert.Equal(0, craft.Aero.Exposure(wing, Vec3d.UnitY)); double closed = craft.Aero.ForwardArea;
        int fairing = craft.Parts.Single(p => p.Definition.Kind == PartKind.Fairing).Index;
        var open = new AeroGeometry(craft.Assembly, i => i == fairing); Assert.False(open.IsEnclosed(wing)); Assert.True(open.ForwardArea > closed);
    }

    [Fact]
    public void AssemblyLoadoutAndHangarAgreeOnTheMassOfAFullCraft()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var craft = Catalog.Build(design); double mass = craft.MassKg;
            Assert.Equal(mass, craft.Assembly.ComputeMass(craft.State).MassKg, 6); Assert.Equal(mass, new CraftEditor(Catalog, design).Stats!.MassKg, 6); Assert.Equal(mass, craft.PlanStages()[0].StartMassKg, 6);
        }
    }

    [Fact]
    public void BreakingACraftKeepsEveryPieceWhereItWas()
    {
        var craft = Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", "lunar-ferry")); var a = craft.Assembly;
        var plan = a.PlanBreak(craft.State, ["transfer-tank", "strap-tank#1"]); Assert.Equal(3, plan.Components.Count);
        foreach (var piece in plan.Components)
        {
            var part = CraftAssembly.Compile(piece.Blueprint);
            foreach (var pose in part.Poses)
            {
                var old = craft[pose.InstanceId].Pose; Assert.Equal(0, (piece.ToSource(pose.Position) - old.Position).Length, 9);
                Assert.Equal(1, Math.Abs(Dot(piece.FrameOrientation * pose.Orientation, old.Orientation)), 9);
            }
        }
        Assert.Equal(craft.Assembly.ComputeMass(craft.State).MassKg, plan.Components.Sum(c => c.Properties.MassKg), 6);
        Assert.True(plan.Components[0].HasCommand); Assert.All(plan.Components.Skip(1), c => Assert.Empty(c.Blueprint.Stages));
    }
    private static double Dot(in QuatD a, in QuatD b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

    [Fact]
    public void CatalogPartsAllHaveTheirPaperwork()
    {
        Assert.Empty(TestWorld.Content.Issues); Assert.True(Catalog.Parts.Count > 100);
        foreach (var p in Catalog.Parts)
        {
            Assert.True(p.Description?.Length > 10, p.Id); Assert.False(string.IsNullOrWhiteSpace(p.Manufacturer), p.Id); Assert.True(p.Cost > 0, p.Id);
        }
        Assert.Equal(Catalog.Parts.Count, Catalog.Parts.Select(p => p.Name).Distinct().Count());
        foreach (PartKind kind in Enum.GetValues<PartKind>()) Assert.Contains(Catalog.Parts, p => p.Kind == kind);
    }
}
