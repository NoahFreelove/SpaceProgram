using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>An invented mod. Nobody has ever made one of these.</summary>
    private sealed record SampleMod(string Id, string Name, string Version, string Author, string About, params (string File, string Json)[] Files) { public bool Zipped { get; init; } public ModNeed[] Needs { get; init; } = []; }

    private static SampleMod Trolley => new("tea-trolley", "Tea Trolley", "1.1.0", "Petra Lind", "Adds a tea trolley for long flights, somebody to push it, and a small job to earn the money for the biscuits.",
        ("parts/tank.json", """{ "id": "tank-S", "$patch": true, "name": "Tea urn", "cost": 90 }"""), ("parts/pod.json", """{ "id": "command-S", "$patch": true, "description": "With a hook for the trolley." }"""),
        ("missions/biscuits.json", """{ "id": "biscuits", "title": "Biscuits", "giver": "okafor", "briefing": ["Somebody has eaten them all."], "objectives": [ { "type": "orbit" } ] }"""), ("assets/sounds/note.txt", "x"));
    private static SampleMod Capsules => new("better-capsules", "Better Capsules", "2.3", "Ravi", "Roomier capsules that weigh a little more and cost a little less.",
        ("parts/capsules.json", """[ { "id": "tank-S", "$patch": true, "cost": 70 }, { "id": "command-S", "$patch": true, "description": "Now with a window that opens." } ]"""));
    private static SampleMod Seas => new("quiet-seas", "Quiet Seas", "0.9.1", "Ann O.", "Softer sounds for everything that hums, rattles or beeps.", ("credits/seas.json", """{ "id": "quiet-seas", "title": "Quiet Seas", "lines": ["Ann O."] }"""));
    private static SampleMod Moths => new("moth-lamps", "Moth Lamps", "1.0.0", "Jo Kettle", "Little lamps for the outside of a craft, and the moths that come with them.", ("parts/lamp.json", """{ "id": "gear-S", "$patch": true, "name": "Moth leg" }"""), ("hints/moth.json", "[]")) { Zipped = true };

    private static void Install(string folder, SampleMod mod)
    {
        string manifest = $$"""{ "id": "{{mod.Id}}", "name": "{{mod.Name}}", "version": "{{mod.Version}}", "author": "{{mod.Author}}", "description": "{{mod.About}}", "dependencies": {{JsonSerializer.Serialize(mod.Needs, GameJson.Options)}} }""";
        Directory.CreateDirectory(folder); using var zip = mod.Zipped ? ZipFile.Open(Path.Combine(folder, mod.Id + ".zip"), ZipArchiveMode.Create) : null;
        foreach (var (file, json) in mod.Files.Prepend(("pack.json", manifest)))
        {
            if (zip is not null) { using var writer = new StreamWriter(zip.CreateEntry(file).Open()); writer.Write(json); continue; }
            string path = Path.Combine(folder, mod.Id, file); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, json);
        }
    }
    /// <summary>The Mods page of somebody who has these mods, decided about them, and then started the game again.</summary>
    private static CaptureScene ModPage(string name, IEnumerable<SampleMod> mods, Action<string, ModCare>? then = null, string? pick = null) => new(name, s => Over(s, (_, _) =>
    {
        string folder = ScratchFolder(name), file = Path.Combine(ScratchFolder(name + "-choices"), "mods.json"); Directory.CreateDirectory(folder); foreach (var mod in mods) Install(folder, mod);
        var care = new ModCare(FoundMods.In([folder]), [folder], file, earlier: []); then?.Invoke(folder, care); care.Save();
        var found = FoundMods.In([folder]); care = new(found, [folder], file); return new ModsOverlay(s, PlayableContent.Load(found, GameRules.Create(), care.Idle), care) { Wanted = pick };
    }));
    private static void SwitchOff(ModCare care, string id) => care.Use(care.Found.Packs.Single(p => p.Manifest.Id == id), false);

    /// <summary>The main menu of somebody who played with some mods, did something to them, and started the game again.</summary>
    private static MainMenuScreen AfterMods(GameServices s, IEnumerable<SampleMod> before, Action<ContentDatabase, SaveStore, CareerStore> play, Action<string, ModCare> then)
    {
        string folder = ScratchFolder("mods"), file = Path.Combine(ScratchFolder("choices"), "mods.json"); Directory.CreateDirectory(folder); foreach (var mod in before) Install(folder, mod);
        var care = new ModCare(FoundMods.In([folder]), [folder], file, earlier: []); care.Save(); var careers = ScratchCareers(); var saves = new SaveStore(ScratchFolder("flights")); play(PlayableContent.Load(care.Found, GameRules.Create(), care.Idle), saves, careers);
        then(folder, care); care.Save(); var found = FoundMods.In([folder]); care = new(found, [folder], file); var content = PlayableContent.Load(found, GameRules.Create(), care.Idle);
        return new(new GameServices { App = s.App, Content = content, Settings = s.Settings, Parts = new(content), Mods = care, Renderer = s.Renderer, Ui = s.Ui, Keys = s.Keys, Audio = s.Audio, Input = s.Input, Pad = s.Pad, IsCapture = s.IsCapture }, saves, careers);
    }
    /// <summary>The solar system again, under a name of its own.</summary>
    private static string TeaSystem(GameServices s) { var system = (JsonObject)s.Content.Find("systems", "sol")!.Json.DeepClone(); system["id"] = "tea-sol"; system["name"] = "Sol, with tea"; return system.ToJsonString(); }
    private static void Days(ContentDatabase content, CareerStore careers) { var career = Career.Begin(content, careers, "Meridian", 7); career.Do("", () => career.Campaign.AdvanceTime(4 * career.Calendar.DaySeconds)); }

    private static IEnumerable<CaptureScene> ModScenes()
    {
        yield return Visit("mods-news", s => AfterMods(s, [Seas], (content, _, careers) => Days(content, careers), (folder, _) => Install(folder, Trolley)), 60, "wait 30");
        yield return Visit("mods-missing", s => AfterMods(s, [Trolley], (content, _, careers) => Days(content, careers), (_, care) => SwitchOff(care, "tea-trolley")), 90, "click Continue", "wait 30");
        yield return Visit("mods-missing-some", s => AfterMods(s, [Trolley, Capsules, Moths], (content, _, careers) => Days(content, careers), (folder, care) =>
        {
            Directory.Delete(Path.Combine(folder, "tea-trolley"), true); Install(folder, Capsules with { Version = "2.4" }); care.Use(care.Look().Packs.Single(p => p.Manifest.Id == "better-capsules"), true); SwitchOff(care, "moth-lamps");
        }), 90, "click Continue", "wait 30");
        yield return Visit("mods-cannot", s => AfterMods(s, [Trolley with { Files = [.. Trolley.Files, ("systems/tea.json", TeaSystem(s))] }], (content, saves, _) =>
            saves.Write(new(content, content.Get<WorldDefinition>("systems", "tea-sol"), s.Parts.Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), LaunchKind.Orbit), "Round the teapot"), (_, care) => SwitchOff(care, "tea-trolley")), 90, "click Continue", "wait 30");
        // Before it is switched on, and after.
        MainMenuScreen Beside(GameServices s) => AfterMods(s, [Capsules, Seas], (_, _, _) => { }, (folder, _) => Install(folder, Trolley));
        yield return Visit("mods-clash", Beside, 300, "click Mods", "wait 240"); yield return Visit("mods-restart", Beside, 200, "click Mods", "wait 30", "click Switch it on", "wait 120");
        yield return Visit("mods-stuck", s => { s.App.Again = _ => Restart.Failed; return Beside(s); }, 200, "click Mods", "wait 30", "click Switch it on", "wait 20", "click Restart now", "wait 60");
        yield return Visit("mods-back", s => AfterMods(s, [Trolley, Seas], (content, _, careers) => Days(content, careers), (_, care) => SwitchOff(care, "tea-trolley")), 200, "click Continue", "wait 20", "click Choose mods", "wait 20", "click use", "wait 90");
        yield return ModPage("mods-needs", [Capsules, Seas, Moths], (folder, care) => { SwitchOff(care, "moth-lamps"); Install(folder, Trolley with { Needs = [new("moth-lamps"), new("better-capsules", "2.4"), new("sugar", "1.2", "Sugar Bowl")] }); }, pick: "tea-trolley");
        yield return Visit("mods-before", s => AfterMods(s, [Seas, Moths], (content, _, careers) =>
        {
            Days(content, careers); careers.KeepBefore("meridian", CareerStore.Current, CareerStore.With, ["tea-trolley"]); var career = careers.Read(content, "meridian"); void Later(int days) => career.Do("", () => career.Campaign.AdvanceTime(days * career.Calendar.DaySeconds));
            Later(9); careers.KeepBefore("meridian", CareerStore.Current, CareerStore.Without, ["moth-lamps"]); Later(6);
        }, (folder, _) => { File.Delete(Path.Combine(folder, "moth-lamps.zip")); Install(folder, Trolley); }), 120, "click Load game", "wait 10", "click earlier", "wait 30");
        string[] first = ["Copper", "Quiet", "Second", "Paper", "Long", "Little", "Northern", "Slow", "Better", "Wooden"], second = ["Kettles", "Moons", "Lanterns", "Boots", "Winters", "Engines"];
        var many = Enumerable.Range(0, 58).Select(i => new SampleMod($"mod-{i}", $"{first[i % 10]} {second[i * 7 % 6]}{(i >= 30 ? " Again" : "")}", $"1.{i % 7}.0", i % 3 == 0 ? "" : second[i % 6], "One of very many.", ("credits/c.json", $$"""{ "id": "c{{i}}", "title": "C", "lines": ["x"] }"""))).ToArray();
        yield return ModPage("mods-empty", []);
        yield return ModPage("mods-few", [Trolley, Capsules, Seas], (folder, care) => { SwitchOff(care, "better-capsules"); Install(folder, Moths); }, pick: "tea-trolley");
        yield return ModPage("mods-many", [.. many, Trolley, Seas], (_, care) => { foreach (int i in new[] { 4, 9, 13, 21, 44 }) SwitchOff(care, $"mod-{i}"); }, pick: "tea-trolley");
        yield return ModPage("mods-changed", [Trolley, Capsules, Seas], (folder, _) => File.WriteAllText(Path.Combine(folder, "tea-trolley", "parts", "more.json"), "[]"));
        yield return ModPage("mods-conflict", [Trolley, Capsules, Seas], pick: "tea-trolley");
        yield return ModPage("mods-problems", [Trolley with { Needs = [new("better-capsules"), new("sugar", Name: "Sugar Bowl")] }, Capsules, Seas], (folder, _) =>
        {
            File.WriteAllText(Path.Combine(folder, "half-fetched.zip"), new string('x', 400)); File.WriteAllText(Path.Combine(folder, "better-capsules", "parts", "typo.json"), """{ "id": "tank-M", "$patch": true, "costs": 5 }""");
        }, pick: "tea-trolley");
    }
}
