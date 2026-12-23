using System;
using System.Collections.Generic;
using System.Linq;
using Game.Client.Screens.Hangar;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>What the editor does with craft nobody would build on purpose, and with long runs of edits in no sensible order.</summary>
public sealed class CraftEditingTests(ITestOutputHelper output)
{
    private static readonly PartCatalog Catalog = CraftDesignTests.Catalog;

    /// <summary>A craft staged by hand, whose tank hangs from a part of a mod that has since been switched off.</summary>
    [Theory, InlineData("chute-S"), InlineData("starter-S"), InlineData("decoupler-S")]
    public void ACraftWithAPartOfAModThatIsGoneCanStillBeWorkedOn(string added)
    {
        var editor = new CraftEditor(Catalog, new("old", "Old", [new("pod", "command-S"), new("ring", "warp-ring", "pod"), new("drum", "tank-S", "ring"), new("cut", "decoupler-S", "drum")], Stages: [["cut"]]));
        var where = added == "chute-S" ? new Placement("pod", DesignSocket.Top) : new Placement("cut");
        var result = editor.Add(added, where); Assert.True(result.Ok, result.Message);
        Assert.Contains(editor.Stages, s => s.Contains(result.Id!)); Assert.Contains(editor.Issues, i => i.Code == "missing-part");
        Assert.True(editor.Undo()); Assert.Null(editor.Design.Find(result.Id!));
    }

    /// <summary>What is not installed is not in the hall either, so nobody could take it off, and a craft that began with it did not show at all.</summary>
    [Theory]
    [InlineData("the pod of a rocket", "ring:-,drum:ring,engine:drum,nose:ring^", "drum,engine,nose", "drum")]
    [InlineData("a pod with a load above it", "ring:-,core:ring^,drum:ring,engine:drum", "core,drum,engine", "core")]
    [InlineData("in the middle of a stack", "pod:-,ring:pod,ring2:ring,drum:ring2,engine:drum,fin:drum>", "pod,drum,engine,fin", "pod")]
    [InlineData("where the ends do not fit", "pod:-,ring:pod,wide:ring,fin:wide>", "pod", "pod")]
    [InlineData("on a wall, with a load", "pod:-,drum:pod,ring:drum>,wide:ring", "pod,drum", "pod")]
    [InlineData("everything", "ring:-,ring2:ring,ring3:ring>", "", "")]
    public void WhatIsNotInstalledCanBeTakenOut(string where, string parts, string left, string root)
    {
        string Kind(string id) => id switch { "pod" => "command-S", "core" => "probe-S", "drum" => "tank-S", "engine" => "starter-S", "nose" => "chute-S", "fin" => "fin-S", "wide" => "tank-M", _ => "warp-" + id };
        var design = new CraftDesign("old", "Old", parts.Split(',').Select(p => p.Split(':')).Select(p => new DesignPart(p[0], Kind(p[0]), p[1] == "-" ? null : p[1].TrimEnd('^', '>'), p[1][^1] switch { '^' => DesignSocket.Top, '>' => DesignSocket.Side, _ => DesignSocket.Bottom }, 0, p[1][^1] == '>' ? .5 : 0)).ToArray());
        design = design with { Stages = [[.. design.Parts.Where(p => p.Id is "engine" or "ring").Select(p => p.Id)], [.. design.Parts.Where(p => p.Id == "nose").Select(p => p.Id)]] }; var editor = new CraftEditor(Catalog, design);
        Assert.Equal(design.Parts.Where(p => p.Id.StartsWith("ring")), editor.Missing); var result = editor.TakeOutMissing(); Assert.True(result.Ok, $"{where}: {result.Message}"); Assert.Empty(editor.Missing);
        Assert.Equal(left.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), editor.Design.Parts.Select(p => p.Id).Order()); Assert.Equal(root, editor.Design.Root?.Id ?? "");
        Assert.DoesNotContain(editor.Issues, i => i.Code is "missing-part" or "loose" or "no-root" or "attachment" or "occupied" or "symmetry" or "stage-unknown"); Assert.Equal(editor.Design.Parts.Count, editor.Compiled.NodeOf.Values.Distinct().Count());
        Assert.False(editor.TakeOutMissing().Ok); Assert.True(editor.Undo()); Assert.Same(design, editor.Design);
    }

    /// <summary>Which stage a new engine joins must not depend on which end of the craft was built first.</summary>
    [Theory, InlineData("starter-S"), InlineData("starter-S~2")]
    public void HandMadeStagingTakesANewEngineWhereAutomaticStagingWould(string engine)
    {
        var editor = new CraftEditor(Catalog); void Ok(EditResult r) => Assert.True(r.Ok, r.Message);
        Ok(editor.Add("tank-S")); Ok(editor.Add("starter-S", new("tank-S"))); Ok(editor.Add("decoupler-S", new("tank-S", DesignSocket.Top)));
        Ok(editor.Add("starter-S", new("decoupler-S", DesignSocket.Top))); Ok(editor.Add("tank-S", new("starter-S~2", DesignSocket.Top))); Ok(editor.Add("command-S", new("tank-S~2", DesignSocket.Top)));
        string[][] automatic = [["starter-S"], ["decoupler-S", "starter-S~2"]]; Assert.Equal(automatic, editor.Stages.Select(s => s.ToArray()));
        // The upper one carries the pod, so it can only be exchanged by taking its name off the list and putting it back.
        var bare = automatic.Select(s => (IReadOnlyList<string>)s.Where(id => id != engine).ToArray()).Where(s => s.Count > 0).ToArray(); Ok(editor.SetStages(bare));
        Ok(editor.Replace(engine, "vacuum-S")); Assert.Equal(automatic, editor.Stages.Select(s => s.ToArray()));
    }

    /// <summary>Picking a part up in the stage list and putting it down where it was used to end automatic staging, throw away
    /// everything that could be redone and leave a step in the history that undid nothing.</summary>
    [Fact]
    public void AnEditThatChangesNothingIsNoStepInTheHistory()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var editor = new CraftEditor(Catalog, design with { Stages = null }); editor.Rename("Another name"); editor.Undo(); var before = editor.Design;
            void Same(string what, EditResult result) => Assert.True(result.Ok && ReferenceEquals(before, editor.Design) && !editor.CanUndo && editor.CanRedo, $"{design.Name}: {what}");
            for (int i = 0; i < editor.Stages.Count; i++)
            {
                Same("a stage to its own place", editor.MoveStage(i, i)); foreach (string id in editor.Stages[i]) Same($"{id} to its own stage", editor.MoveToStage(id, i));
                if (editor.Stages[i].Count == 1) { Same("a stage of its own again", editor.InsertStage(editor.Stages[i][0], i)); Same("the same from below", editor.InsertStage(editor.Stages[i][0], i + 1)); }
            }
            foreach (var p in design.Parts.Where(p => p.Parent is not null)) { Same($"{p.Id} stays", editor.Move(p.Id, new(p.Parent, p.At, p.Angle, p.Height, p.Symmetry))); Same($"{p.Id} for the same", editor.Replace(p.Id, p.Part)); }
            Same("automatic already", editor.AutoStage()); editor.Rename(design.Name, design.Description); Same("the same name", new(true));
        }
    }

    /// <summary>What hung below a side booster was forgotten: its separators never fired, and the engine above one was lit on the pad, through the stage below it.</summary>
    [Theory]
    // A booster of two stages: the lower one goes first, and only then does the upper engine light.
    [InlineData("hold:core>,upper:hold>,motor:upper,ring:motor,first:ring", "engine first|ring motor|hold")]
    // A booster that carries a booster, whichever of them burns longer.
    [InlineData("hold:core>,upper:hold>,motor:upper,hold2:upper>,first:hold2>", "engine motor first|hold2|hold")]
    [InlineData("hold:core>,first:hold>,hold2:first>,upper:hold2>,motor:upper", "engine first motor|hold2|hold")]
    // Two stages, with a booster on the upper one that lights and leaves with it.
    [InlineData("hold:core>,upper:hold>,motor:upper,hold2:upper>,solid:hold2>,ring:motor,first:ring", "engine first|ring motor solid|hold2|hold")]
    // A ring without an engine of its own carries the engines of others.
    [InlineData("hold:core>,drum:hold>,hold2:drum>,first:hold2>", "engine first|hold2|hold")]
    // The fairing around the rings opens before they part, and once.
    [InlineData("hold:core>,upper:hold>,motor:upper,ring:motor,shroud:ring,drum:shroud,motor2:drum,ring2:motor2,first:ring2", "engine first|shroud|ring2 motor2|ring motor|hold")]
    // Nothing burns out there, so it leaves with the booster that carries it.
    [InlineData("hold:core>,first:hold>,hold2:first>,drum:hold2>", "engine first|hold hold2")]
    // What is let go without an engine is let go from the outside in.
    [InlineData("ring:engine,drum:ring,ring2:drum,drum2:ring2", "engine|ring2|ring")]
    public void AutomaticStagingReachesWhatHangsBelowABoosterToo(string parts, string stages)
    {
        var made = "pod:-,core:pod,engine:core,".Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(parts.Split(',')).Select(text =>
        {
            string[] both = text.Split(':'); string id = both[0], parent = both[1].TrimEnd('>'); bool side = both[1].EndsWith('>');
            string part = id.TrimEnd('2') switch { "pod" => "command-S", "core" => "tank-S-long", "upper" => "tank-S", "drum" => "tank-S", "engine" or "motor" => "starter-S", "ring" => "decoupler-S", "shroud" => "fairing-S", "hold" => "radial-S", _ => "solid-S" };
            return new DesignPart(id, part, parent == "-" ? null : parent, side ? DesignSocket.Side : DesignSocket.Bottom, 0, side && parent != "hold" && parent != "hold2" ? .5 : 0, side && parent == "core" ? 2 : 1);
        }).ToArray();
        var editor = new CraftEditor(Catalog, new("nested", "Nested", made)); output.WriteLine(string.Join("; ", editor.Issues.Select(i => i.Message)));
        Assert.Equal(stages, string.Join("|", editor.Stages.Select(s => string.Join(' ', s)))); Assert.DoesNotContain(editor.Issues, i => i.Code is "not-staged" or "stage-order" or "stage-duplicate");
    }

    /// <summary>A satellite under a fairing on two stages: the plainest launcher there is.</summary>
    [Fact]
    public void AutomaticStagingShedsAFairingOnce()
    {
        var editor = new CraftEditor(Catalog, new("launcher", "Launcher", [new("probe", "probe-S"), new("release", "decoupler-S", "probe"), new("shroud", "fairing-S", "release"), new("upper", "tank-S", "shroud"), new("small", "vacuum-S", "upper"),
            new("split", "decoupler-S", "small"), new("lower", "tank-S-long", "split"), new("big", "starter-S", "lower")]));
        Assert.Equal([["big"], ["shroud"], ["split", "small"], ["release"]], editor.Stages.Select(s => s.ToArray())); Assert.DoesNotContain(editor.Issues, i => i.Code == "stage-duplicate");
        Assert.Equal(editor.Compiled.Blueprint!.Stages.Count - 1, editor.StageNumber(0));
    }

    // ---- anything at all ---------------------------------------------------------------

    private static readonly string[] Shelf = Catalog.Parts.Select(p => p.Id).Append("warp-ring").ToArray();

    /// <summary>Files made by hand, by other programs and by mods hold every kind of nonsense. It has to be explained, not thrown.</summary>
    [Fact]
    public void NonsenseIsExplainedAndNeverThrown()
    {
        var random = new Random(20261222); double[] odd = [0, 1, -1, .5, 1e9, -1e300, 1e300, double.MaxValue]; int built = 0, mended = 0;
        for (int n = 0; n < 4000; n++)
        {
            int count = random.Next(1, 14); string Name() => $"p{random.Next(count + (n % 5 == 0 ? 1 : 0))}"; string few = Shelf[random.Next(Shelf.Length)][^1..];
            var shelf = n % 2 == 0 ? Shelf : Shelf.Where(p => p.EndsWith(few)).ToArray();
            var parts = Enumerable.Range(0, count).Select(i => new DesignPart(random.Next(20) == 0 ? Name() : $"p{i}", shelf[random.Next(shelf.Length)], i == 0 || random.Next(30) == 0 ? null : random.Next(20) == 0 ? Name() : $"p{random.Next(i)}",
                (DesignSocket)random.Next(3), random.NextDouble() * 720 - 360, random.Next(6) == 0 ? odd[random.Next(odd.Length)] : random.NextDouble() * 2, random.Next(8) == 0 ? random.Next(-2, 12) : random.Next(1, 5))).ToArray();
            var stages = random.Next(2) == 0 ? null : Enumerable.Range(0, random.Next(5)).Select(_ => (IReadOnlyList<string>)Enumerable.Range(0, random.Next(4)).Select(_ => Name()).ToArray()).ToArray();
            var editor = new CraftEditor(Catalog, new("x", "X", parts, stages));
            try
            {
                var compiled = editor.Compiled; _ = editor.Stats; _ = editor.Ascent; _ = editor.OpenPorts(); if (compiled.Assembly is not null) built++;
                _ = Preflight.Check(editor.Design, compiled, editor.Stats, Catalog, new()); if (compiled.CanFly) Catalog.Build(editor.Design);
                Assert.True(compiled.CanFly || compiled.Issues.Any(i => i.Severity == IssueSeverity.Error));
                if (editor.Stats is { } s) Assert.True(double.IsFinite(s.MassKg + s.DeltaVVacuum + s.DeltaVSeaLevel + s.LaunchTwr + s.StabilityMarginMeters + s.HeightMeters), s.ToString());
                if (editor.Missing.Count > 0) { Assert.True(editor.TakeOutMissing().Ok); Assert.Empty(editor.Missing); if (editor.Design.Parts.Count > 0) { Assert.NotNull(editor.Design.Root); Assert.DoesNotContain(editor.Issues, i => i.Code is "missing-part" or "no-root"); } Assert.True(editor.Undo()); mended++; }
                foreach (var p in parts) { editor.Lift(p.Id); editor.Undo(); editor.Reroot(p.Id); editor.Add("starter-S", new(p.Id)); editor.Add("fin-S", new(p.Id, DesignSocket.Side, 0, .2, 3)); editor.SetSymmetry(p.Id, 2); editor.Replace(p.Id, "tank-S"); }
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { output.WriteLine(System.Text.Json.JsonSerializer.Serialize(editor.Design)); throw; }
        }
        output.WriteLine($"{built} could be built, {mended} had parts that are not installed"); Assert.True(built > 1000 && mended > 100);
    }

    // ---- long runs of edits ----------------------------------------------------------------

    /// <summary>A few hundred clicks without a plan. Whatever the editor allows, the compiler must accept, and every step must come undone.</summary>
    [Fact]
    public void AnyRunOfEditsLeavesACraftThatHangsTogetherAndComesUndone()
    {
        var stock = PartCatalog.StockCrafts(TestWorld.Content); string[] shelf = Catalog.Parts.Select(p => p.Id).ToArray(); var tried = new SortedDictionary<string, int>();
        for (int run = 0; run < 40; run++)
        {
            var random = new Random(run); var first = run % 3 == 0 ? CraftDesign.Empty() : stock[random.Next(stock.Count)]; var editor = new CraftEditor(Catalog, first); string last = "";
            T Any<T>(IReadOnlyList<T> of) => of[random.Next(of.Count)];
            void Sane(string what)
            {
                last = $"run {run}, {what}"; var d = editor.Design; var ids = d.Parts.Select(p => p.Id).ToHashSet(); Assert.True(ids.Count == d.Parts.Count, last);
                Assert.True(d.Parts.Count == 0 || d.Parts.Count(p => p.Parent is null) == 1, last); Assert.True(d.Parts.All(p => p.Parent is null || ids.Contains(p.Parent)), last);
                foreach (var issue in editor.Issues) Assert.False(issue.Code is "missing-part" or "duplicate-id" or "loose" or "attachment" or "occupied" or "symmetry" or "no-root" or "invalid" or "stage-unknown" or "stage-duplicate" or "stage-useless", $"{last}: {issue.Message}");
                if (editor.Compiled.Blueprint is { Parts: var parts }) Assert.True(editor.Compiled.NodeOf.Values.ToHashSet().SetEquals(ids) && parts.Count >= ids.Count, last);
                var staged = editor.Stages.SelectMany(s => s).ToArray(); Assert.True(staged.Length == staged.Distinct().Count() && staged.All(ids.Contains), last);
            }
            Placement Somewhere(HeldBranch? held)
            {
                if (editor.Design.Parts.Count == 0) return new(null); var ports = editor.OpenPorts();
                if (ports.Count > 0 && random.Next(3) > 0) { var port = Any(ports); return new(port.PartId, port.Socket); }
                var onto = Any(editor.Design.Parts); var size = Catalog[onto.Part]; int[] folds = [1, 2, 3, 4, 6, 8]; return new(onto.Id, DesignSocket.Side, random.Next(-360, 720), random.NextDouble() * PartDimensions.Height(size), Any(folds));
            }
            for (int step = 0; step < 60; step++)
            {
                var before = editor.Design; int action = random.Next(12); string node = before.Parts.Count > 0 ? Any(before.Parts).Id : "nothing"; EditResult? result = null; string what = "";
                switch (action)
                {
                    case 0 or 1 or 2:
                        var part = editor.Take(Any(shelf))!; var at = Somewhere(part); var shown = editor.Preview(part, at); result = editor.SetDown(part, at); what = $"put {part.First.Part} on {at}";
                        if (result.Ok) { Assert.Equal(shown!.Parts, editor.Design.Parts); Assert.Equal(shown.Stages?.Select(s => s.ToArray()), editor.Design.Stages?.Select(s => s.ToArray())); } else Assert.Null(shown);
                        break;
                    case 3 or 4:
                        if (editor.Lift(node) is not { } held) break; Sane($"lifted {node}"); Assert.True(editor.Preview(held, new("nowhere")) is null);
                        if (random.Next(5) == 0) { Assert.True(editor.PutBack(held)); Assert.Same(before, editor.Design); break; }
                        if (random.Next(5) == 0) { Assert.True(editor.Undo()); Assert.Same(before, editor.Design); break; }
                        for (int tries = 0; tries < 6 && result is not { Ok: true }; tries++)
                        {
                            var to = Somewhere(held); shown = editor.Preview(held, to); result = editor.SetDown(held, to); what = $"moved {node} to {to}";
                            if (!result.Ok) continue; Assert.Equal(shown!.Parts.ToHashSet(), editor.Design.Parts.ToHashSet()); Assert.Equal(before.Parts.Count, editor.Design.Parts.Count);
                            var foot = editor.Design.Find(result.Id)!; Assert.True((foot.Parent, foot.At) == (to.Parent, to.At), $"run {run}, {what}: {foot} is what was put down");
                            if (!ReferenceEquals(before, editor.Design)) { Assert.True(editor.Undo()); Assert.Same(before, editor.Design); Assert.True(editor.Redo()); }
                        }
                        break;
                    case 5:
                        if (before.Parts.Count > 60 || editor.Copy(node) is not { } copy) break; Assert.Same(before, editor.Design); at = Somewhere(copy); result = editor.SetDown(copy, at); what = $"copied {node} to {at}"; break;
                    case 6: result = editor.SetSymmetry(node, Any([1, 2, 3, 4, 6, 8])); what = $"copies of {node}"; break;
                    case 7: result = editor.Reroot(node); what = $"built from {node}"; break;
                    case 8: result = editor.MoveToStage(node, random.Next(-1, 7)); what = $"staged {node}"; break;
                    case 9: result = editor.InsertStage(node, random.Next(-1, 7)); what = $"stage for {node}"; break;
                    case 10: result = random.Next(3) == 0 ? editor.AutoStage() : editor.MoveStage(random.Next(-1, 5), random.Next(-1, 5)); what = "stage order"; break;
                    default: if (random.Next(2) == 0) editor.Undo(); else editor.Redo(); what = "undo or redo"; break;
                }
                Sane(what); if (result is { Ok: false }) Assert.True(result.Message.Length > 0, what); if (result is { Ok: false } && action is not (3 or 4)) Assert.Same(before, editor.Design);
                if (result is { Ok: true }) tried[what.Split(' ')[0]] = tried.GetValueOrDefault(what.Split(' ')[0]) + 1;
                if (editor.Compiled.CanFly) { var craft = Catalog.Build(editor.Design); Assert.True(Math.Abs(craft.MassKg - editor.Stats!.MassKg) < 1e-6 * craft.MassKg, last); }
            }
            var end = editor.Design; var steps = new Stack<CraftDesign>(); while (editor.CanUndo) { steps.Push(editor.Design); editor.Undo(); Sane("undone"); }
            Assert.Same(first, editor.Design); while (editor.CanRedo) { editor.Redo(); if (steps.Count > 0) Assert.Same(steps.Pop(), editor.Design); }
        }
        output.WriteLine(string.Join(", ", tried.Select(t => $"{t.Key} {t.Value}"))); Assert.True(tried.Count >= 7);
    }
}
