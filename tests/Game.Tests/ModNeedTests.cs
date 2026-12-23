using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Xunit;

namespace Game.Tests;

/// <summary>Mods that need other mods, and what is said about it before and after they are switched on.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class ModNeedTests : HostileMods
{
    private void Pack(string id, string version, string needs = "", int? cost = null)
    {
        Write($"mods/{id}/pack.json", $$"""{ "id": "{{id}}", "name": "The {{id}}", "version": "{{version}}", "dependencies": [{{needs}}] }"""); if (cost is not null) Write($"mods/{id}/parts/p.json", $$"""{ "id": "tank-S", "$patch": true, "cost": {{cost}} }""");
    }
    private string Home => Path.Combine(Mods, "mods");
    private ContentDatabase Content(params string[] off) => Soon(() => PlayableContent.Load([Home], GameRules.Create(), off));
    private static string[] Used(ContentDatabase content) => content.Packs.Skip(1).Select(p => p.Manifest.Id).ToArray();

    [Theory]
    [InlineData("1.2", "1.2.0", 0)] [InlineData("1.10", "1.9", 1)] [InlineData("1.9.9", "2", -1)] [InlineData("v2.0", "2", 0)] [InlineData("2.0-beta", "2.0", 0)] [InlineData("latest", "0.1", -1)] [InlineData("", "0", 0)]
    [InlineData("01.002", "1.2", 0)] [InlineData("99999999999999999999999.1", "99999999999999999999998.9", 1)] [InlineData("1..2", "1.0.2", 0)]
    public void VersionsAreComparedByTheirNumbers(string one, string other, int order) { Assert.Equal(order, int.Sign(ModVersion.Compare(one, other))); Assert.Equal(-order, int.Sign(ModVersion.Compare(other, one))); }

    [Fact]
    public void WhatAModNeedsHasToBeNewEnough()
    {
        Pack("cup", "1.4"); Pack("tray", "1", """{ "id": "cup", "from": "1.4" }, "core" """); Assert.Equal(["cup", "tray"], Used(Content())); Pack("tray", "1", """{ "id": "cup", "from": "1.5" }"""); var content = Content(); Assert.Equal(["cup"], Used(content));
        Assert.Equal("Not loaded: it needs The cup 1.5 or newer, and the one here is 1.4.", Problem(content, "Not loaded", "tray").Message); Pack("tray", "1", """{ "id": "cup" }"""); Assert.Equal("Not loaded: it needs The cup, which is switched off.", Content("cup").Issues.Single().Message);
        Pack("tray", "1", """{ "id": "sugar", "from": "2", "name": "Sugar Bowl" }"""); Assert.Equal("Not loaded: it needs Sugar Bowl 2 or newer, which is not installed or cannot be read.", Content().Issues.Single().Message);
        Pack("tray", "1", """{ "id": "core", "from": "900" }"""); Assert.Contains("needs Space Program 900 or newer, and the one here is", Content().Issues.Single().Message); Pack("tray", "1", """ "cup", { "id": "cup", "from": "2" }, "cup" """); Assert.Contains("2 or newer", Content().Issues.Single().Message);
        Pack("cup", "1", "\"tray\""); Pack("tray", "1", "\"cup\""); Assert.Empty(Used(Content())); Assert.All(Content().Issues, i => Assert.Contains("in turn, this mod", i.Message));
    }

    [Theory] [InlineData("""{ "from": "1" }""", "no \"id\"")] [InlineData("""{ "id": "cup", "from": "soon" }""", "is not a version")] [InlineData("""{ "id": "cup", "form": "1" }""", "form")] [InlineData("""{ "id": "cup", "from": 2 }""", "from")] [InlineData("[]", "dependencies")] [InlineData("7", "dependencies")]
    public void ANeedThatMakesNoSenseIsAMistakeInTheMod(string need, string expected) { Pack("tray", "1", need); var content = Content(); Assert.Empty(Used(content)); Assert.Contains(expected, content.Issues.Single().Message); }

    [Fact]
    public void ANeedIsWrittenAsItWasRead()
    {
        var needs = JsonSerializer.Deserialize<ModNeed[]>("""[ "a", { "id": "b", "from": "1", "name": "B" } ]""", GameJson.Options)!; Assert.Equal([new("a"), new("b", "1", "B")], needs); Assert.Equal(needs, JsonSerializer.Deserialize<ModNeed[]>(JsonSerializer.Serialize(needs, GameJson.Options), GameJson.Options));
    }

    // ---- the page -------------------------------------------------------

    private (ScreenProbe Probe, MainMenuScreen Menu, ModCare Care) Page(string wanted, params string[] on)
    {
        string file = Path.Combine(Mods, "state", "mods.json"); if (File.Exists(file)) File.Delete(file); var care = new ModCare(FoundMods.In([Home]), [Home], file); foreach (string id in on) care.Use(care.Found.Packs.Single(p => p.Manifest.Id == id), true); care.Save(); care = new(FoundMods.In([Home]), [Home], file);
        var probe = new ScreenProbe(PlayableContent.Load(care.Found, GameRules.Create(), care.Idle), mods: care); var menu = new MainMenuScreen(probe.Services, new SaveStore(Path.Combine(Mods, "saves")), new CareerStore(Path.Combine(Mods, "careers")));
        menu.Overlays.Push(new ModsOverlay(probe.Services) { Wanted = wanted }); probe.Frame(menu, 3); return (probe, menu, care);
    }
    private static bool Says(ScreenProbe probe, string text) => string.Join(' ', probe.Said).Contains(text, System.StringComparison.Ordinal);
    private static bool ComesToSay(ScreenProbe probe, MainMenuScreen menu, string text) { for (int i = 0; i < 400 && !Says(probe, text); i++) { Thread.Sleep(20); probe.Frame(menu); } return Says(probe, text); }

    [Fact]
    public void ThePageSwitchesOnWhatIsNeededAndHere()
    {
        Pack("cup", "1.4", "\"spoon\""); Pack("spoon", "1"); Pack("tray", "1", """{ "id": "cup", "from": "1.2" }, "core" """); var (probe, menu, care) = Page("tray");
        using (probe)
        {
            Assert.True(Says(probe, "The cup 1.2 or newer, which is off")); Assert.False(Says(probe, "Space Program 0")); Assert.True(probe.Click(menu, "Switch all 3 on")); probe.Frame(menu); Assert.False(Says(probe, "which is off")); Assert.All(care.Found.Packs, p => Assert.Equal(ModState.On, care.State(p)));
        }
        // One that is on without what it needs says so in the list.
        (probe, menu, care) = Page("tray", "tray"); using (probe) { care.Use(care.Found.Packs.Single(p => p.Manifest.Id == "cup"), false); probe.Frame(menu, 2); Assert.True(Says(probe, "Needs The cup 1.2 or newer, which is off")); Assert.True(probe.Click(menu, "Switch on what it needs")); Assert.Equal(ModState.On, care.State(care.Found.Packs.Single(p => p.Manifest.Id == "cup"))); }
        Pack("tray", "1", """{ "id": "cup", "from": "2" }, { "id": "sugar", "name": "Sugar Bowl" }"""); (probe, menu, _) = Page("tray"); using (probe) { Assert.True(Says(probe, "The cup 2 or newer, and the one here is 1.4")); Assert.True(Says(probe, "Sugar Bowl, which is not here")); Assert.True(probe.Click(menu, "Switch it on") || probe.Click(menu, "Use it as it is now")); }
    }

    [Fact]
    public void WhatSwitchingOnWouldChangeIsSaidBefore()
    {
        Pack("cup", "1", cost: 5); Pack("tray", "1", cost: 6); Pack("alone", "1"); var (probe, menu, care) = Page("tray", "cup");
        using (probe)
        {
            Assert.True(ComesToSay(probe, menu, "Switching this on changes 1 thing that The cup also changes:"), string.Join(" | ", probe.Said)); Assert.True(Says(probe, "The tray would win, because it is loaded after The cup.")); Assert.Equal(["core", "cup"], probe.Services.Content.Packs.Select(p => p.Manifest.Id));
            // Once it is on it is a fact, and with the other one off it is none.
            Assert.True(probe.Click(menu, "Switch it on")); Assert.True(ComesToSay(probe, menu, "The tray changes 1 thing that The cup also changes:")); care.Use(care.Found.Packs.Single(p => p.Manifest.Id == "cup"), false); for (int i = 0; i < 5; i++) probe.Frame(menu); Assert.False(Says(probe, "also changes"));
        }
    }

    /// <summary>What a mod does to a start it also does to the page, and that is nothing.</summary>
    [Fact]
    public void AHostileModDoesNoHarmByBeingLookedAt()
    {
        Pack("cup", "1", cost: 5); Pack("bad", "1", cost: 6); Write("mods/bad/parts/deep.json", new string('[', 100_000)); Write("mods/bad/parts/many.json", "[" + string.Join(",", Enumerable.Range(0, 100).Select(i => $$"""{ "id": "x{{i}}", "name": "X", "lengthMeters": 1e308 }""")) + "]");
        Write("mods/bad/systems/sol.json", """{ "id": "sol", "$remove": true }"""); Write("mods/bad/sounds/x.json", """{ "id": "ui.click", "layers": [ { "source": "Sine", "repeat": 2147483647 } ] }"""); var (probe, menu, care) = Page("bad", "cup");
        using (probe) { Assert.True(ComesToSay(probe, menu, "Switching this on changes 1 thing that The cup also changes:"), string.Join(" | ", probe.Said)); Assert.Empty(probe.Services.Content.Issues); Assert.Equal(ModState.New, care.State(care.Found.Packs.Single(p => p.Manifest.Id == "bad"))); }
    }
}
