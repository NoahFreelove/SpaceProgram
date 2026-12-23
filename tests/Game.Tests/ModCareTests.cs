using System;
using System.IO;
using System.Linq;
using Game.Client;
using Game.Client.Screens;
using Game.Core.Content;
using Xunit;

namespace Game.Tests;

/// <summary>Nothing is used before the player said so, and nothing that has become something else since.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class ModCareTests : HostileMods
{
    private string Home => Path.Combine(Mods, "mods");
    private string File_ => Path.Combine(Mods, "state", "mods.json");
    private void Mod(string id, int cost = 5) { Write($"mods/{id}/pack.json", $$"""{ "id": "{{id}}", "name": "Mod {{id}}", "version": "1" }"""); Write($"mods/{id}/parts/p.json", $$"""{ "id": "tank-S", "$patch": true, "cost": {{cost}} }"""); }
    /// <summary>One start of the game.</summary>
    private ModCare Start(string[]? earlier = null, params string[] also) { string[] roots = [Home, .. also]; return new(FoundMods.In(roots), roots, File_, earlier); }
    private static ModState State(ModCare care, string id) => care.State(care.Look().Packs.Single(p => p.Manifest.Id == id));
    private static void Use(ModCare care, string id, bool on = true) { care.Use(care.Look().Packs.Single(p => p.Manifest.Id == id), on); care.Save(); }
    private static string[] News(ModCare care) => care.News.Select(p => p.Manifest.Id).Order().ToArray();

    [Fact]
    public void ANewModIsOffUntilItIsSwitchedOnAndIsMentionedOnce()
    {
        Assert.Empty(Start().News); Mod("a"); var care = Start(); Assert.Equal(ModState.New, State(care, "a")); Assert.Equal(["a"], care.Idle); Assert.Equal(["a"], News(care));
        // A start that never got as far as saying so says it next time.
        care = Start(); Assert.Equal(["a"], News(care)); care.Heard(); care = Start(); Assert.Empty(care.News); Assert.Equal(["a"], care.Idle);
        Use(care, "a"); care = Start(); Assert.Equal(ModState.On, State(care, "a")); Assert.Empty(care.Idle); Assert.Empty(care.News);
        Use(care, "a", false); care = Start(); Assert.Equal(ModState.Off, State(care, "a")); Assert.Empty(care.News);
    }

    [Fact]
    public void WhatWasInUseBeforeTheGameAskedStaysOn()
    {
        Mod("a"); Mod("b"); var care = Start(["b", "gone"]); Assert.Equal(["b"], care.Idle); Assert.Equal(ModState.On, State(care, "a")); Assert.Empty(care.News);
        // Only the first time: what comes later is new, and what was adopted is held to what it was.
        Mod("c"); care = Start(["b", "gone"]); Assert.Equal(["c"], News(care)); Assert.Equal(["b", "c"], care.Idle.Order()); Mod("a", 6); Assert.Equal(ModState.Changed, State(Start(["b"]), "a"));
    }

    [Fact]
    public void SomebodyWhoStartsWithTheModAlreadyInPlaceIsAsked() { Mod("a"); Assert.Equal(["a"], News(Start())); }

    [Fact]
    public void WhetherTheGameWasPlayedBeforeIsSeenFromWhatItLeft()
    {
        string data = Path.Combine(Mods, "data"), settings = Path.Combine(Mods, "config", "settings.json"); Assert.False(ModCare.PlayedBefore(data, settings));
        Directory.CreateDirectory(Path.Combine(data, "mods", "a")); Assert.False(ModCare.PlayedBefore(data, settings)); // the installer makes that folder
        File.WriteAllText(Path.Combine(data, "log.txt"), ""); Assert.True(ModCare.PlayedBefore(data, settings));
    }

    [Fact]
    public void AModThatIsNotTheSameAnyMoreWaitsForThePlayer()
    {
        Mod("a"); Use(Start(), "a"); Mod("a", 6); var care = Start(); Assert.Equal(ModState.Changed, State(care, "a")); Assert.Equal(["a"], care.Idle); Assert.Equal(["a"], News(care)); care.Heard();
        care = Start(); Assert.Empty(care.News); Assert.Equal(["a"], care.Idle); Mod("a", 7); care = Start(); Assert.Equal(["a"], News(care)); // changed again
        // Putting the old one back is all it takes, and so is saying yes.
        Mod("a", 5); Assert.Empty(Start().Idle); Mod("a", 6); Use(Start(), "a"); Assert.Empty(Start().Idle);
        // Another mod with the same id is another mod.
        Directory.Delete(Path.Combine(Home, "a"), true); Mod("a", 6); Write("mods/a/parts/more.json", "[]"); Assert.Equal(["a"], Start().Idle);
    }

    [Fact]
    public void WhoeverWritesAModIsNotAskedAtEveryStart()
    {
        Mod("a"); var care = Start(); var mod = care.Found.Packs.Single(); Assert.True(care.CanBeWorkedOn(mod)); care.WorkOn(mod, true); care.Save();
        for (int i = 6; i < 9; i++) { Mod("a", i); care = Start(); Assert.Empty(care.Idle); Assert.Empty(care.News); }
        // The mark is for that folder, and not for whatever calls itself the same.
        Directory.Move(Path.Combine(Home, "a"), Path.Combine(Home, "fetched")); Assert.Equal(["a"], Start().Idle); Directory.Move(Path.Combine(Home, "fetched"), Path.Combine(Home, "a"));
        care = Start(); care.WorkOn(care.Found.Packs.Single(), false); care.Save(); Assert.Empty(Start().Idle); Mod("a", 9); Assert.Equal(["a"], Start().Idle);
    }

    [Fact]
    public void AFolderNamedForOneRunWasAskedForByThat()
    {
        Write("mine/b/pack.json", """{ "id": "b", "name": "B", "version": "1" }"""); string mine = Path.Combine(Mods, "mine"); var care = Start(null, mine); Assert.Empty(care.Idle); Assert.Empty(care.News);
        Assert.False(care.CanBeWorkedOn(care.Found.Packs.Single())); Use(care, "b", false); Assert.Equal(["b"], Start(null, mine).Idle);
    }

    [Theory] [InlineData("{ half")] [InlineData("[]")] [InlineData("null")] [InlineData("""{ "a": null }""")] [InlineData("""{ "a": { "on": "yes" } }""")] [InlineData("""{ "a": { "fingerprint": 5 } }""")] [InlineData("""{ "a": {} }""")]
    public void ChoicesThatCannotBeReadSwitchNothingOn(string text)
    {
        Mod("a"); Write("state/mods.json", text); var care = Start([]); Assert.Equal(["a"], care.Idle); Use(care, "a"); Assert.Empty(Start([]).Idle);
    }

    [Fact]
    public void AStartThatDidNotLookDecidesNothing()
    {
        Mod("a"); var blind = new ModCare(null, [Home], File_, []); blind.Heard(true); blind.Save(); Assert.Empty(blind.Found.Packs); Assert.False(File.Exists(File_)); Assert.Empty(Start([]).Idle);
    }

    [Fact]
    public void ThePageSwitchesModsAndTheMenuSaysWhatIsNew()
    {
        Mod("a"); Mod("b"); Mod("c"); var care = Start(["b"]); Mod("a", 6); Mod("d"); care = Start(); var content = PlayableContent.Load(care.Found, GameRules.Create(), care.Idle); Assert.Equal(["core", "c"], content.Packs.Select(p => p.Manifest.Id));
        using var probe = new ScreenProbe(content, mods: care); var menu = new MainMenuScreen(probe.Services, new SaveStore(Path.Combine(Mods, "saves")), new Game.Client.Screens.Centre.CareerStore(Path.Combine(Mods, "careers")));
        probe.Frame(menu); Assert.Contains("1 new, 1 changed, and off until you say so", probe.Said); Assert.True(probe.Click(menu, "Mods")); probe.Frame(menu, 20);
        foreach (string line in new[] { "Changed since you switched it on", "New, and off until you switch it on" }) Assert.Contains(line, probe.Said);
        // The one that changed comes first, and has a button.
        Assert.True(probe.Click(menu, "Use it as it is now")); Assert.Equal(ModState.On, State(care, "a")); probe.Frame(menu); Assert.Contains("On from the next start", probe.Said); menu.Overlays.Clear();
        Assert.Empty(care.News); probe.Frame(menu); care = Start(); Assert.Equal(["b", "d"], care.Idle.Order()); Assert.Equal(ModState.Off, State(care, "d")); // seen, and left alone
    }
}

/// <summary>Who changes the same things, and who does not.</summary>
public sealed class ModConflictTests : HostileMods
{
    private string[] Conflicts() => Load().Conflicts.Select(c => $"{c.Earlier.Manifest.Id} < {c.Later.Manifest.Id}: {string.Join(", ", c.Things.Select(t => $"{t.Kind} {t.Name}"))}").ToArray();

    [Fact]
    public void TheLaterOneWinsAndTheThingsAreNamed()
    {
        Mod("parts/x.json", """[ { "id": "tank-S", "$patch": true, "name": "Tea urn", "cost": 5 }, { "id": "tank-M", "$patch": true, "cost": 5 } ]""", "a"); Mod("assets/sounds/ui.click.wav", "x", "a");
        Mod("parts/x.json", """[ { "id": "tank-S", "$patch": true, "cost": 6 }, { "id": "tank-M", "$patch": true, "cost": 5, "fuelKg": 9000 } ]""", "b"); Mod("assets/sounds/ui.click.wav", "y", "b");
        Assert.Equal(["a < b: part Tea urn, file ui.click.wav"], Conflicts()); Assert.Equal(6, Load().Get<Game.Craft.PartDefinition>("parts", "tank-S").Cost);
    }

    [Theory]
    [InlineData("""{ "id": "tank-S", "$patch": true, "cost": 5 }""", """{ "id": "tank-S", "$patch": true, "fuelKg": 900 }""", false)]
    [InlineData("""{ "id": "new-tank", "name": "N", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 5, "fuelKg": 5 }""", """{ "id": "new-tank", "$patch": true, "fuelKg": 900 }""", true)]
    [InlineData("""{ "id": "gear-XL", "$patch": true, "cost": 5 }""", """{ "id": "gear-XL", "$remove": true }""", true)]
    [InlineData("""{ "id": "tank-S", "$patch": true, "description": "a" }""", """{ "id": "tank-S", "name": "N", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 5, "fuelKg": 5 }""", true)]
    public void OnlyWhatIsLostCounts(string first, string second, bool clash) { Mod("parts/x.json", first, "a"); Mod("parts/x.json", second, "b"); Assert.Equal(clash ? 1 : 0, Conflicts().Length); }

    [Fact]
    public void AddingToOneListTogetherIsNoConflict()
    {
        string page = ContentDatabase.LoadDefault().Entries("credits").First().Id; foreach (string id in new[] { "a", "b" }) Mod("credits/x.json", $$"""{ "id": "{{page}}", "$patch": true, "lines": { "$append": [ "{{id}}" ] } }""", id);
        Assert.Empty(Conflicts()); Mod("credits/y.json", $$"""{ "id": "{{page}}", "$patch": true, "lines": [ "only me" ] }""", "b"); Assert.Single(Conflicts());
    }

    [Fact]
    public void AModThatBuildsOnAnotherMeansIt()
    {
        Mod("parts/x.json", """{ "id": "tank-S", "$patch": true, "cost": 5 }""", "a"); Write("b/pack.json", """{ "id": "b", "name": "b", "version": "1", "dependencies": ["a"] }"""); Mod("parts/x.json", """{ "id": "tank-S", "$patch": true, "cost": 6 }""", "b"); Assert.Empty(Conflicts());
    }

    [Fact]
    public void ManyModsOnOneThingAreStillSoon()
    {
        for (int i = 0; i < 200; i++) Mod("parts/x.json", $$"""{ "id": "tank-S", "$patch": true, "cost": {{i}} }""", $"m{i:000}"); var content = Load(); Assert.InRange(Soon(() => content.Conflicts, 5).Count, 1, 100);
    }
}
