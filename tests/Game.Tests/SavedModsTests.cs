using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Screens.Hangar;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>What was saved with a mod, when the mod is gone, off, or another one.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class SavedModsTests : HostileMods
{
    private readonly CareerStore _careers; private readonly SaveStore _flights;
    public SavedModsTests() { _careers = new(Path.Combine(Mods, "state", "careers")); _flights = new(Path.Combine(Mods, "state", "saves")); }
    private string Home => Path.Combine(Mods, "mods");
    private ContentDatabase Content(params string[] off) => ContentDatabase.Load(ContentDatabase.FindShippedContent(), FoundMods.In([Home]), GameRules.Create(), off);
    private static readonly double DaySeconds = Units.DaySeconds;

    /// <summary>A mission, a contract that is dealt before all others, and a part.</summary>
    private void Trolley(string version = "1.0")
    {
        Write("mods/tea-trolley/pack.json", $$"""{ "id": "tea-trolley", "name": "Tea Trolley", "version": "{{version}}" }""");
        Write("mods/tea-trolley/parts/urn.json", """{ "id": "tea-urn", "name": "Tea urn", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 40, "fuelKg": 10 }""");
        Write("mods/tea-trolley/missions/tea.json", """
            [ { "id": "tea", "title": "Tea", "kind": "Program", "act": 1, "giver": "okafor", "briefing": ["Tea."], "deadlineDays": 50, "objectives": [ { "type": "orbit" } ] },
              { "id": "cake", "title": "Cake to {altitude:distance}", "kind": "Contract", "act": 1, "giver": "okafor", "briefing": ["Cake."], "offerDays": 40, "deadlineDays": 60, "weight": 1e6,
                "vary": { "altitude": { "min": 1000, "max": 2000, "step": 1000 } }, "objectives": [ { "type": "altitude", "min": "{altitude}", "body": "Terra" } ] } ]
            """);
    }
    /// <summary>A career with the mod's mission and its contract under way.</summary>
    private Career Busy(ContentDatabase content)
    {
        var career = Career.Begin(content, _careers, "Meridian", 5); career.Campaign.AdvanceTime(DaySeconds); career.Campaign.Accept("tea"); career.Campaign.Accept(career.State.Contracts.Values.First(c => c.Template == "cake").Id);
        Assert.True(career.Save()); return career;
    }
    private sealed class Menu(ScreenProbe probe, MainMenuScreen screen) : IDisposable
    {
        internal ScreenProbe Probe => probe;
        internal bool Click(string label) { bool there = probe.Click(screen, label); probe.Frame(screen, 2); return there; }
        internal bool Says(string text) => string.Join(' ', probe.Said).Contains(text, StringComparison.Ordinal);
        internal Career? Opened() => (probe.Next() as SpaceCentreScreen)?.Career;
        public void Dispose() => probe.Dispose();
    }
    private Menu Start(ContentDatabase content, ModCare? care = null)
    {
        if (care is null) { care = new(content.Found); foreach (var mod in content.Idle) care.Use(mod, false); }
        var probe = new ScreenProbe(content, mods: care); return new(probe, new(probe.Services, _flights, _careers));
    }

    [Fact]
    public void ACareerGoesOnWithoutItsModAndFindsEverythingAgainWhenItIsBack()
    {
        Trolley(); var before = Busy(Content()); string file = _careers.FileOf("meridian"), text = File.ReadAllText(file); string contract = before.State.Contracts.Values.First(c => c.Template == "cake").Id; Assert.Equal(2, before.State.Active.Keys.Count(k => k == "tea" || k == contract));
        using (var menu = Start(Content("tea-trolley")))
        {
            Assert.True(menu.Click("Continue")); Assert.True(menu.Says("This career was saved with a mod that is not in use now."), string.Join(" | ", menu.Probe.Said)); Assert.True(menu.Says("Tea Trolley")); Assert.True(menu.Says("Switched off"));
            Assert.True(menu.Click("Go back")); Assert.False(menu.Says("Tea Trolley")); Assert.Null(menu.Opened()); Assert.Equal(text, File.ReadAllText(file)); Assert.Null(_careers.Holding);
            Assert.True(menu.Click("Continue")); Assert.True(menu.Click("Go on without it")); var without = menu.Opened()!;
            Assert.DoesNotContain("tea", without.State.Active.Keys); Assert.DoesNotContain(contract, without.State.Contracts.Keys); Assert.Equal(["cake", "tea"], without.State.Shelf.Values.Select(s => s.Offer?.Template ?? s.Mission!.Id).Order());
            without.Wait(100 * DaySeconds); Assert.True(without.Save()); Assert.DoesNotContain("tea", without.State.Completed.Keys);
        }
        // Asked once: the career has got used to it. The copy from before is there.
        using (var menu = Start(Content("tea-trolley"))) { Assert.True(menu.Click("Continue")); Assert.NotNull(menu.Opened()); }
        var copy = Assert.Single(_careers.Earlier("meridian"), e => CareerStore.BeforeMods(e.File) is not null); Assert.Equal(CareerStore.Without, CareerStore.BeforeMods(copy.File)!.Value.Why); Assert.Equal(before.State.TimeSeconds, _careers.Read(Content(), "meridian", copy.File).State.TimeSeconds);

        using (var menu = Start(Content())) { Assert.True(menu.Click("Continue")); var again = menu.Opened()!; Assert.Empty(again.State.Shelf); foreach (string id in new[] { "tea", contract }) Assert.Equal(before.State.Active[id].DeadlineAt + 100 * DaySeconds, again.State.Active[id].DeadlineAt); Assert.True(again.Save()); }
        Assert.Single(_careers.Earlier("meridian"), e => CareerStore.BeforeMods(e.File) is not null); // it is no stranger to the career
    }

    /// <summary>The strays do not wait for a mod, so neither does the last day of a mission that counts from them.</summary>
    [Fact]
    public void AMissionWithADateInTheWorldKeepsItWhileItsModIsAway()
    {
        Trolley(); Write("mods/tea-trolley/missions/dated.json", """{ "id": "tide", "title": "Tide", "kind": "Program", "act": 1, "giver": "okafor", "briefing": ["Tide."], "clock": "strays", "deadlineDays": 30, "objectives": [ { "type": "orbit" } ] }""");
        var campaign = Busy(Content()).Campaign; campaign.Accept("tide"); Assert.Null(campaign.State.Active["tide"].DeadlineAt);
        campaign = Campaign.Load(Content("tea-trolley"), campaign.Save(), out _); Assert.Contains("tide", campaign.State.Shelf.Keys); double began = campaign.State.TimeSeconds; campaign.State.Events.Add(new("strays", began) { StartedAt = began, Over = true }); campaign.AdvanceTime(10 * DaySeconds);
        campaign = Campaign.Load(Content(), campaign.Save(), out _); Assert.Equal(began + 30 * DaySeconds, campaign.State.Active["tide"].DeadlineAt);
    }

    [Theory] [InlineData("gone", "Not installed")] [InlineData("off", "Switched off")] [InlineData("changed", "Changed: it was 1.0, and is 1.1 now")] [InlineData("broken", "Left out, because it does not work")] [InlineData("waiting", "Changed, and off until you say that it is fine")]
    public void TheQuestionSaysWhatHasBecomeOfTheMod(string what, string said)
    {
        Trolley(); string choices = Path.Combine(Mods, "state", "mods.json"); _ = new ModCare(FoundMods.In([Home]), [Home], choices, []); Busy(Content());
        if (what == "gone") Directory.Delete(Home, true); else if (what is "changed" or "waiting") Trolley("1.1"); else if (what == "broken") Write("mods/tea-trolley/pack.json", """{ "id": "tea-trolley", "name": "Tea Trolley", "version": "1.0", "dependencies": ["sugar"] }""");
        var care = new ModCare(FoundMods.In([Home]), [Home], choices); if (what is "changed" or "broken") foreach (var mod in care.Found.Packs) care.Use(mod, true); var content = ContentDatabase.Load(ContentDatabase.FindShippedContent(), care.Found, GameRules.Create(), what == "off" ? ["tea-trolley"] : care.Idle);
        if (what == "off") care.Use(care.Found.Packs.Single(), false);
        using var menu = Start(content, care); Assert.True(menu.Click("Continue")); Assert.True(menu.Says(said), string.Join(" | ", menu.Probe.Said)); Assert.True(menu.Click(what == "changed" ? "Go on" : "Go on without it")); Assert.Equal(what == "changed", menu.Opened()!.State.Active.ContainsKey("tea"));
    }

    [Fact]
    public void WhoeverWritesTheModAndWhoeverOnlyMissesItsSoundsIsNotAsked()
    {
        Trolley(); Write("mods/hum/pack.json", """{ "id": "hum", "name": "Hum", "version": "1" }"""); Write("mods/hum/credits/x.json", """{ "id": "hum", "title": "Hum", "lines": [] }"""); string choices = Path.Combine(Mods, "state", "mods.json");
        var care = new ModCare(FoundMods.In([Home]), [Home], choices, []); care.WorkOn(care.Found.Packs.Single(p => p.Manifest.Id == "tea-trolley"), true); care.Save(); Busy(Content());
        Trolley("1.1"); Directory.Delete(Path.Combine(Home, "hum"), true); care = new(FoundMods.In([Home]), [Home], choices); using var menu = Start(Content(), care); Assert.True(menu.Click("Continue")); Assert.NotNull(menu.Opened());
    }

    [Fact]
    public void ACopyIsMadeBeforeAModTouchesACareerForTheFirstTime()
    {
        var plain = Career.Begin(Content(), _careers, "Meridian", 5); string file = _careers.FileOf("meridian"), text = File.ReadAllText(file); Assert.Empty(_careers.Earlier("meridian")); Trolley();
        for (int i = 0; i < 2; i++) using (var menu = Start(Content())) { Assert.True(menu.Click("Continue")); Assert.NotNull(menu.Opened()); Assert.Contains(menu.Probe.App.Said, t => t.Contains("Tea Trolley is new to this career", StringComparison.Ordinal)); }
        // Looking in twice before anything has happened makes one copy, and it outlives all the others.
        var copy = Assert.Single(_careers.Earlier("meridian")); Assert.Equal(["tea-trolley"], CareerStore.BeforeMods(copy.File)!.Value.Mods); Assert.Equal(text, File.ReadAllText(Path.Combine(Mods, "state", "careers", "meridian", copy.File + ".json")));
        var career = _careers.Read(Content(), "meridian"); var clock = DateTime.UtcNow; _careers.Now = () => clock; for (int i = 0; i < 40; i++) { clock = clock.AddHours(7); career.Wait(DaySeconds); Assert.True(career.Save()); }
        Assert.Contains(_careers.Earlier("meridian"), e => e.File == copy.File); Assert.True(_careers.Earlier("meridian").Count < 20);
        using var again = Start(Content()); Assert.True(again.Click("Continue")); Assert.NotNull(again.Opened()); Assert.Empty(again.Probe.App.Said); Assert.True(again.Click("Load game")); Assert.True(again.Click("earlier")); Assert.True(again.Says("Before Tea Trolley")); _ = plain;
    }

    [Fact]
    public void WithoutTheCopyTheCareerStaysShut()
    {
        Career.Begin(Content(), _careers, "Meridian", 5); Trolley(); File.WriteAllText(Path.Combine(Mods, "state", "careers", "meridian", "before-mods"), "a file where the folder should be");
        using var menu = Start(Content()); Assert.True(menu.Click("Continue")); Assert.Null(menu.Opened()); Assert.True(menu.Says("could not be made")); Assert.Equal(0, _careers.Read(Content(), "meridian").State.TimeSeconds);
    }

    [Fact]
    public void ANewCareerNeedsNoCopyAndAModOfSoundsMakesNone()
    {
        Trolley(); Busy(Content()); Write("mods/hum/pack.json", """{ "id": "hum", "name": "Hum", "version": "1" }"""); Write("mods/hum/credits/x.json", """{ "id": "hum", "title": "Hum", "lines": [] }""");
        using var menu = Start(Content()); Assert.True(menu.Click("Continue")); Assert.NotNull(menu.Opened()); Assert.DoesNotContain(_careers.Earlier("meridian"), e => CareerStore.BeforeMods(e.File) is not null);
    }

    /// <param name="format">2 knew the ids, and 1 did not know mods at all.</param>
    [Theory] [InlineData(2)] [InlineData(1)]
    public void OlderSavesOpenAsBefore(int format)
    {
        Trolley(); Busy(Content()); _flights.Write(new FlightSession(Content(), TestWorld.World, TestWorld.Launcher(), LaunchKind.Orbit), "Orbit"); string career = _careers.FileOf("meridian"), flight = Path.Combine(Mods, "state", "saves", "orbit.json");
        foreach (string file in new[] { career, flight })
        {
            var json = (JsonObject)JsonNode.Parse(File.ReadAllText(file))!; json["format"] = format; json.Remove("past"); if (format == 1) json.Remove("mods"); else json["mods"] = new JsonArray("tea-trolley");
            if (json["campaign"] is { } text) { var state = (JsonObject)JsonNode.Parse((string)text!)!; state.Remove("shelf"); json["campaign"] = state.ToJsonString(); } File.WriteAllText(file, json.ToJsonString());
        }
        Assert.Null(_flights.List().Single().Problem); Assert.Null(_careers.List().Single().Problem); _flights.Read(Content(), _flights.List().Single());
        using (var menu = Start(Content())) { Assert.True(menu.Click("Load game")); Assert.True(menu.Click("row")); Assert.NotNull(menu.Opened()); }
        // Before saves knew about mods this one may well have been there, but nobody can tell.
        Assert.Equal(format == 1 ? 1 : 0, _careers.Earlier("meridian").Count(e => CareerStore.BeforeMods(e.File) is not null));
        using (var menu = Start(Content("tea-trolley"))) { menu.Click("Load game"); menu.Click("row"); Assert.Equal(format == 2, menu.Says("Tea Trolley")); Assert.Equal(format == 1, menu.Opened() is not null); }
    }

    [Fact]
    public void AFlightAsksToo()
    {
        Trolley(); var content = Content(); _flights.Write(new FlightSession(content, TestWorld.World, TestWorld.Launcher(), LaunchKind.Orbit), "Orbit"); using var menu = Start(Content("tea-trolley")); Assert.True(menu.Click("Continue")); Assert.True(menu.Says("This flight was saved with a mod that is not in use now."));
        Assert.Null(menu.Probe.Next()); Assert.True(menu.Click("Go on without it")); Assert.IsType<FlightScreen>(menu.Probe.Next());
    }

    [Fact]
    public void WhatCannotGoOnSaysWhy()
    {
        Trolley(); string sol = Content().Find("systems", "sol")!.Json.ToJsonString(); var system = (JsonObject)JsonNode.Parse(sol)!; system["id"] = "tea-sol"; Write("mods/tea-trolley/systems/tea.json", system.ToJsonString()); var content = Content();
        _flights.Write(new FlightSession(content, content.Get<WorldDefinition>("systems", "tea-sol"), TestWorld.Launcher(), LaunchKind.Orbit), "Orbit"); using var menu = Start(Content("tea-trolley")); Assert.True(menu.Click("Continue"));
        Assert.True(menu.Says("needs the solar system \"tea-sol\""), string.Join(" | ", menu.Probe.Said)); Assert.False(menu.Click("Go on without it")); Assert.True(menu.Click("Go back")); Assert.Null(menu.Probe.Next());
        // It is still a good save, and opens once the mod is there again.
        Assert.Null(_flights.List().Single().Problem); Assert.NotNull(_flights.Read(content, _flights.List().Single()));
    }

    [Fact]
    public void ACraftRemembersWhoseItsPartsAre()
    {
        Trolley(); var content = Content(); string folder = Path.Combine(Mods, "state", "crafts"); var library = new CraftLibrary(folder, content); var urn = new CraftDesign("urn", "Urn", [new("pod", "command-S"), new("tank", "tea-urn", "pod")]);
        library.Save(urn); library.Save(new("plain", "Plain", [new("pod", "command-S")])); var saved = library.Own().Single(e => e.Name == "Urn").Design!; var mod = Assert.Single(saved.Mods!); Assert.Equal(("tea-trolley", "Tea Trolley", "1.0"), (mod.Id, mod.Name, mod.Version)); Assert.Equal(content.Packs[1].Fingerprint, mod.Fingerprint);
        Assert.DoesNotContain("mods", File.ReadAllText(Path.Combine(folder, "plain.json")), StringComparison.Ordinal);
        // Saved again without the mod, it still knows.
        library = new(folder, Content("tea-trolley")); library.Save(saved); Assert.Equal(mod, Assert.Single(library.Own().Single(e => e.Name == "Urn").Design!.Mods!)); Assert.Equal(ModGap.Off, Assert.Single(SavedMods.Since(saved.Mods, Content("tea-trolley"))).Gap);
        library.Save(saved with { Parts = [saved.Parts[0]] }); Assert.Null(library.Own().Single(e => e.Name == "Urn").Design!.Mods);
    }

    [Theory] [InlineData("7")] [InlineData("[ 7, null, {}, [], { \"id\": 5 } ]")] [InlineData("{ \"id\": \"x\" }")] [InlineData("[ { \"id\": \"x\", \"version\": {} } ]")]
    public void ANoteAboutModsNeverKeepsASaveFromBeingListed(string mods)
    {
        Career.Begin(Content(), _careers, "Meridian", 5); string file = _careers.FileOf("meridian"); var json = (JsonObject)JsonNode.Parse(File.ReadAllText(file))!; json["mods"] = JsonNode.Parse(mods); File.WriteAllText(file, json.ToJsonString()); Assert.Null(_careers.List().Single().Problem);
        _ = SavedMods.Since(_careers.List().Single().Mods, Content()); if (mods[0] == '[') Assert.NotNull(_careers.Read(Content(), "meridian"));
    }
}
