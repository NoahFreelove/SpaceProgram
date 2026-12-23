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
}
