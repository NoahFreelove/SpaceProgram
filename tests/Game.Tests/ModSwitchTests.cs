using System;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Core.Content;
using Xunit;

namespace Game.Tests;

/// <summary>How a player gets rid of a mod: the switch, and the start that leaves them all out.</summary>
public sealed class ModSwitchTests : HostileMods
{
    private string Marker => Path.Combine(Mods, "state", "start-with-mods");

    [Fact]
    public void ASwitchedOffModIsListedButNotUsed()
    {
        Mod("parts/p.json", """{ "id": "tank-S", "$patch": true, "cost": 5 }""", "a");
        Mod("parts/p.json", """{ "id": "tank-S", "$patch": true, "cost": """, "b");
        Write("c/pack.json", """{ "id": "c", "name": "C", "version": "1", "dependencies": ["a"] }""");
        var content = PlayableContent.Load([Mods], GameRules.Create(), ["a", "b"]); Playable(content);
        Assert.Equal(["core"], content.Packs.Select(p => p.Manifest.Id)); Assert.Equal(["a", "b", "c"], content.Idle.Select(p => p.Manifest.Id).Order());
        Assert.Contains("switched off", Problem(content, "\"a\"", "c").Message, StringComparison.Ordinal); Assert.Single(content.Issues);
        Assert.NotEqual(5, content.Get<Game.Craft.PartDefinition>("parts", "tank-S").Cost);
    }

    [Fact]
    public void EveryModCanBeLeftOutAtOnce()
    {
        Mod("parts/p.json", """{ "id": "tank-S", "$patch": true, "cost": 5 }""", "a"); Mod("parts/p.json", "{", "b");
        var content = PlayableContent.Load([Mods], GameRules.Create(), [ContentDatabase.EveryMod]);
        Assert.Single(content.Packs); Assert.Equal(2, content.Idle.Count); Assert.Empty(content.Issues);
    }

    [Fact]
    public void TheSwitchIsKeptInTheSettings()
    {
        string file = Path.Combine(Mods, "settings.json"); var settings = GameSettings.Load(file); Assert.True(settings.Uses("a"));
        settings.Use("a", false); settings.Use("a", false); settings.Use("b", false); settings.Use("b", true); settings.Save(file);
        settings = GameSettings.Load(file); Assert.False(settings.Uses("a")); Assert.True(settings.Uses("b")); Assert.Equal(["a"], settings.DisabledMods);
    }

    [Theory] [InlineData("""{ "disabledMods": null, "learnedHints": null, "bindings": null }""")] [InlineData("null")] [InlineData("{ half")] [InlineData("""{ "fromTheFuture": 1 }""")]
    public void DamagedSettingsDoNotStopTheGame(string json)
    {
        string file = Path.Combine(Mods, "settings.json"); File.WriteAllText(file, json); var settings = GameSettings.Load(file);
        Assert.Empty(settings.DisabledMods); Assert.Empty(settings.LearnedHints); Assert.Empty(settings.Bindings);
    }

    [Fact]
    public void AStartThatDoesNotReachTheMenuLeavesModsOutOfTheNextOne()
    {
        using (var first = new StartGuard(Marker)) Assert.Equal(ModUse.All, first.Begin());                        // stops here
        using (var second = new StartGuard(Marker)) { Assert.Equal(ModUse.Listed, second.Begin()); Assert.True(second.LeftOut); second.Reached(); }
        using (var third = new StartGuard(Marker)) { Assert.Equal(ModUse.All, third.Begin()); Assert.False(third.LeftOut); third.Reached(); }
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void WhenEvenLookingAtTheModsStopsTheGameItDoesNotLook()
    {
        using (var first = new StartGuard(Marker)) first.Begin(); using (var second = new StartGuard(Marker)) second.Begin();
        using var third = new StartGuard(Marker); Assert.Equal(ModUse.None, third.Begin()); Assert.True(third.LeftOut); third.Reached();
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void ASecondGameStartedMeanwhileIsNotACrash()
    {
        using var first = new StartGuard(Marker); first.Begin(); using var second = new StartGuard(Marker);
        Assert.Equal(ModUse.All, second.Begin()); second.Reached(); Assert.True(File.Exists(Marker)); first.Reached(); Assert.False(File.Exists(Marker));
    }

    [Fact]
    public void AMarkerThatCannotBeWrittenIsDoneWithout()
    {
        File.WriteAllText(Path.Combine(Mods, "state"), "a file where the folder should be"); using var guard = new StartGuard(Marker);
        Assert.Equal(ModUse.All, guard.Begin()); guard.Reached();
    }
}
