using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Client.Audio.Music;
using Game.Client.Audio.Synth;
using Game.Client.Screens;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Game.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The mods in examples/mods and the snippets in docs/MODDING.md are what people copy, so both must load cleanly and do what they say.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class ExampleModTests(ITestOutputHelper output)
{
    private static readonly string Repository = Path.GetFullPath(Path.Combine(ContentDatabase.FindShippedContent(), ".."));
    private static readonly string Examples = Path.Combine(Repository, "examples", "mods");
    private static readonly Lazy<ContentDatabase> Modded = new(() => ContentDatabase.LoadDefault(Examples));

    /// <summary>Everything a player would be told about these packs, including the categories only the client reads.</summary>
    private static string[] Problems(ContentDatabase content, params string[] packs)
    {
        foreach (var entry in content.Entries("planets")) Try(content, entry, () => content.Get<PlanetAppearance>("planets", entry.Id));
        foreach (var entry in content.Entries("sounds")) Try(content, entry, () => content.Get<SoundDefinition>("sounds", entry.Id).Validate());
        foreach (var entry in content.Entries("systems")) Try(content, entry, () => content.Get<WorldDefinition>("systems", entry.Id).Build());
        foreach (var entry in content.Entries("credits")) Try(content, entry, () => content.Get<CreditSection>("credits", entry.Id));
        var moods = content.All<MusicDefinition>("music").ToDictionary(m => m.Id);
        foreach (var mood in moods.Values) Try(content, content.Find("music", mood.Id)!, () => mood.Validate(name => MusicPlayer.Phrase(moods, mood, name)));
        content.All<CoachHint>("hints"); var parts = new PartCatalog(content);
        foreach (var entry in content.Entries("crafts")) Try(content, entry, () => parts.Build(content.Get<CraftDesign>("crafts", entry.Id)));
        return ContentValidation.Run(content).Where(i => packs.Contains(i.PackId)).Select(i => $"{i.PackId} {Path.GetFileName(i.Path)}: {i.Message}").ToArray();
    }
    private static void Try(ContentDatabase content, ContentEntry entry, Action read)
    { try { read(); } catch (InvalidDataException ex) when (entry.PackId != ContentDatabase.CorePackId) { content.ReportIssue(entry, ex.Message); } }

    [Fact]
    public void TheExamplesLoadWithoutASingleIssue()
    {
        var content = Modded.Value;
        Assert.Equal(["core", "knocking", "second-moon", "tea-trolley"], content.Packs.Select(p => p.Manifest.Id));
        var problems = Problems(content, "knocking", "second-moon", "tea-trolley"); Assert.True(problems.Length == 0, string.Join("\n", problems)); Assert.Empty(content.Issues);
        // Merge patches leave the rest of the object alone.
        var texts = new CampaignContent(content).Texts; string[] end = texts["epilogue"].Passages.Select(p => p.Text).ToArray();
        // Both add to one list, after everything the game put there, and neither gets past its last words.
        Assert.StartsWith("Item: one moon, small", end[^2]); Assert.StartsWith("Item: one tea urn", end[^1]); Assert.Contains(end, t => t.StartsWith("Item: one moon, lost", StringComparison.Ordinal));
        Assert.Contains("The pad is free on Tuesday", texts["epilogue"].All.Last().Text, StringComparison.Ordinal); Assert.Equal("Takes it black. Has been asked about it.", texts["recruit-bios"].Passages[^1].Text);
        var rules = new CampaignContent(content).Rules; Assert.Equal(4, rules.BodyScience["Button"]); Assert.Equal(3, rules.BodyScience["Luna"]);
    }

    [Fact]
    public void EverySnippetInTheGuideWorks()
    {
        string guide = File.ReadAllText(Path.Combine(Repository, "docs", "MODDING.md")), root = Directory.CreateTempSubdirectory("spaceprogram-guide-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "guide")).FullName, "pack.json"), """{ "id": "guide", "name": "Guide", "version": "1" }""");
            var files = Regex.Matches(guide, @"```json\n// (?<path>[a-z]+/[\w./-]+\.json)[^\n]*\n(?<text>.*?)```", RegexOptions.Singleline);
            foreach (Match m in files) { string path = Path.Combine(root, "guide", m.Groups["path"].Value); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, m.Groups["text"].Value); }
            foreach (Match m in Regex.Matches(guide, @"```lua\n-- (?<path>scripts/[\w./-]+\.lua)\n(?<text>.*?)```", RegexOptions.Singleline)) { string path = Path.Combine(root, "guide", m.Groups["path"].Value); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, m.Groups["text"].Value); }
            Assert.True(files.Count > 15, $"{files.Count} snippets"); var content = ContentDatabase.LoadDefault(root);
            Assert.Empty(Problems(content, "guide")); Assert.Empty(content.Issues);
            // A category that exists but is not in the guide is a gap in the guide.
            foreach (string directory in Directory.EnumerateDirectories(Path.Combine(ContentDatabase.FindShippedContent(), "core"))) Assert.Contains($"`{Path.GetFileName(directory)}`", guide);
            foreach (string word in ObjectiveParser.Vocabulary.Concat(Triggers.Flight).Concat(Triggers.Office).Concat(Condition.Quantities).Concat(Situations.All).Concat(Measure.All.Keys)) Assert.Contains($"`{word}`", guide);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void TeaCanBeMadeInSpaceAndDrunkOnTheGround()
    {
        var c = Campaign.New(Modded.Value, 2); c.State.Funds = 1e5;
        Assert.False(c.IsPartAvailable("tea-urn")); c.State.Science = 10; c.Unlock("catering"); Assert.True(c.IsPartAvailable("tea-urn"));
        Assert.False(c.IsPartAvailable("thimble-XS")); foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        Assert.Contains("long-nozzles", c.Content.Parts.ProvidersOf("thimble-XS"));

        c.Played("first-hop", "sound-barrier"); c.Accept("a-proper-cup"); Say(c);
        var craft = c.Content.Parts.Catalog.Build(Modded.Value.Get<CraftDesign>("crafts", "kettles-on"));
        var flight = c.BeginFlight(new(craft, "Brown Betty")); var pilot = new TestPilot(c, flight); flight.Controls.Throttle = 1;
        Assert.True(pilot.Until(() => pilot.T.AltitudeDatum > 71000, 300, pilot.Climb), $"{pilot.T.AltitudeDatum:N0} m");
        Assert.True(flight.CollectScience("urn")); pilot.Step(); Say(c);
        var tea = Assert.Single(c.State.Flight!.Data); Assert.Equal(("brewing", Situations.LowSpace), (tea.Experiment, tea.Situation));
        Assert.True(pilot.Land(), "landed"); c.EndFlight(flight); Say(c);
        Assert.Contains("a-proper-cup", c.State.Completed.Keys); Assert.Equal(1, c.State.Completed["a-proper-cup"].BonusesMet);
    }

    [Fact]
    public void ASecondMoonArrivesAndCanBeVisited()
    {
        var c = Campaign.New(Modded.Value, 2); c.State.Funds = 1e6; c.State.Act = 2; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "first-light"); c.Accept("one-more-than-usual");
        c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName);
        FlightSession Launch(string name) => c.BeginFlight(new(c.Content.Parts.Catalog.Build(Modded.Value.Get<CraftDesign>("crafts", "switchboard")), name));
        void Run(FlightSession s, double seconds) { double end = s.Clock.CurrentSeconds + seconds; while (s.Clock.CurrentSeconds < end) { s.RequestedWarp = 100; s.Tick(); c.Observe(s); } }

        var first = Launch("Lookout"); Run(first, 1600); Say(c);
        Assert.Contains("one-more-than-usual", c.State.Completed.Keys);
        var button = first.System["Button"]; Assert.Equal("Terra", button.Parent!.Name); Assert.InRange(button.Orbit!.Value.Eccentricity, 0, .05);
        c.EndFlight(first); Assert.Contains(c.AvailableMissions, m => m.Id == "sewing-kit");
        // It is still there for the next craft, months later.
        c.AdvanceTime(100 * 21600); Assert.Contains(Launch("Thimble").System.Bodies, b => b.Name == "Button");
    }

    /// <summary>A story told by a script, from the first knock to the pay, over two flights of a career and a save in the middle of the second.</summary>
    [Fact]
    public void SomethingKnocksAndTheMissionPays()
    {
        var c = Campaign.New(Modded.Value, 2); c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); c.Played("first-hop", "first-light"); FlightSession s = null!; var heard = new List<string>();
        c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName);
        void Launch(string name) { s = c.BeginFlight(new(c.Content.Parts.Catalog.Build(Modded.Value.Get<CraftDesign>("crafts", "doorbell")), name, ["rendell"])); }
        bool Until(string words, double hours = 2) { double end = s.Clock.CurrentSeconds + hours * 3600; while (s.Clock.CurrentSeconds < end) { s.Tick(); c.Observe(s); var lines = c.TakeLines().Select(l => $"{l.SpeakerName}: {l.Text}").ToArray(); foreach (string l in lines) { heard.Add(l); output.WriteLine($"{s.MissionSeconds,6:N0} {l}"); } if (lines.Any(l => l.Contains(words, StringComparison.Ordinal))) return true; } return false; }
        void Knock(int times) { for (int i = 0; i < times * 2; i++) { s.ToggleLights(); for (int t = 0; t < 40; t++) { s.Tick(); c.Observe(s); } } }

        Assert.DoesNotContain(c.AvailableMissions, m => m.Id == "something-is-knocking"); Launch("Lookout"); s.RequestedWarp = 50; Assert.True(Until("Did one of you just knock?"), "no knock"); Assert.True(Until("open the door"));
        c.EndFlight(s); c.State.Crew["rendell"].Status = CrewStatus.Ready; c.State.Crew["rendell"].Vessel = null; c.Accept("something-is-knocking");
        Launch("Lookout Again"); s.RequestedWarp = 50; Assert.True(Until("You are on the dark side"), "nobody listens"); for (int i = 0; i < 500; i++) { s.Tick(); c.Observe(s); } Assert.DoesNotContain(heard, l => l.Contains("There. Knock", StringComparison.Ordinal));
        s.RequestedWarp = 1; Assert.True(Until("There. Knock"), "it does not knock"); c = Campaign.Load(Modded.Value, c.Save(s), out var loaded); s = loaded!; Assert.True(Until("Knock back, please"), "after loading");
        Knock(2); Assert.True(Until("That was two")); Knock(3); Assert.True(Until("It has stopped"), "three knocks"); Assert.True(Until("leave the lamps on")); for (int i = 0; i < 200; i++) { s.Tick(); c.Observe(s); }
        Assert.Contains("something-is-knocking", c.State.Completed.Keys); Assert.Equal("true", c.State.Flags["knocking.answered"]);
    }

    private void Say(Campaign c) { foreach (var line in c.TakeLines()) output.WriteLine($"  [{line.DelaySeconds:0.0}] {line.SpeakerName}: {line.Text}"); }
}
