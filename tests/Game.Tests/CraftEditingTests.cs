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

    // ---- anything at all ---------------------------------------------------------------

    private static readonly string[] Shelf = Catalog.Parts.Select(p => p.Id).Append("warp-ring").ToArray();

    /// <summary>Files made by hand, by other programs and by mods hold every kind of nonsense. It has to be explained, not thrown.</summary>
    [Fact]
    public void NonsenseIsExplainedAndNeverThrown()
    {
        var random = new Random(20261222); double[] odd = [0, 1, -1, .5, 1e9, -1e300, 1e300, double.MaxValue]; int built = 0;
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
                foreach (var p in parts) { editor.Lift(p.Id); editor.Undo(); editor.Reroot(p.Id); editor.Add("starter-S", new(p.Id)); editor.Add("fin-S", new(p.Id, DesignSocket.Side, 0, .2, 3)); editor.SetSymmetry(p.Id, 2); editor.Replace(p.Id, "tank-S"); }
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { output.WriteLine(System.Text.Json.JsonSerializer.Serialize(editor.Design)); throw; }
        }
        output.WriteLine($"{built} could be built"); Assert.True(built > 1000);
    }
}
