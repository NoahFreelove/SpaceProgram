using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Game.Client.Screens;
using Game.Core.Content;

namespace Game.Client.Capture;

internal static partial class CaptureScenes
{
    /// <summary>An invented mod. Nobody has ever made one of these.</summary>
    private sealed record SampleMod(string Id, string Name, string Version, string Author, string About, params (string File, string Json)[] Files) { public bool Zipped { get; init; } public string[] Needs { get; init; } = []; }

    private static SampleMod Trolley => new("tea-trolley", "Tea Trolley", "1.1.0", "Petra Lind", "Adds a tea trolley for long flights, somebody to push it, and a small job to earn the money for the biscuits.",
        ("parts/tank.json", """{ "id": "tank-S", "$patch": true, "name": "Tea urn", "cost": 90 }"""), ("parts/pod.json", """{ "id": "command-S", "$patch": true, "description": "With a hook for the trolley." }"""),
        ("missions/biscuits.json", """{ "id": "biscuits", "title": "Biscuits", "giver": "okafor", "briefing": ["Somebody has eaten them all."], "objectives": [ { "type": "orbit" } ] }"""), ("assets/sounds/note.txt", "x"));
    private static SampleMod Capsules => new("better-capsules", "Better Capsules", "2.3", "Ravi", "Roomier capsules that weigh a little more and cost a little less.",
        ("parts/capsules.json", """[ { "id": "tank-S", "$patch": true, "cost": 70 }, { "id": "command-S", "$patch": true, "description": "Now with a window that opens." } ]"""));
    private static SampleMod Seas => new("quiet-seas", "Quiet Seas", "0.9.1", "Ann O.", "Softer sounds for everything that hums, rattles or beeps.", ("credits/seas.json", """{ "id": "quiet-seas", "title": "Quiet Seas", "lines": ["Ann O."] }"""));
    private static SampleMod Moths => new("moth-lamps", "Moth Lamps", "1.0.0", "Jo Kettle", "Little lamps for the outside of a craft, and the moths that come with them.", ("parts/lamp.json", """{ "id": "gear-S", "$patch": true, "name": "Moth leg" }"""), ("hints/moth.json", "[]")) { Zipped = true };

    private static void Install(string folder, SampleMod mod)
    {
        string manifest = $$"""{ "id": "{{mod.Id}}", "name": "{{mod.Name}}", "version": "{{mod.Version}}", "author": "{{mod.Author}}", "description": "{{mod.About}}", "dependencies": [{{string.Join(", ", mod.Needs.Select(n => $"\"{n}\""))}}] }""";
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

    private static IEnumerable<CaptureScene> ModScenes()
    {
        string[] first = ["Copper", "Quiet", "Second", "Paper", "Long", "Little", "Northern", "Slow", "Better", "Wooden"], second = ["Kettles", "Moons", "Lanterns", "Boots", "Winters", "Engines"];
        var many = Enumerable.Range(0, 58).Select(i => new SampleMod($"mod-{i}", $"{first[i % 10]} {second[i * 7 % 6]}{(i >= 30 ? " Again" : "")}", $"1.{i % 7}.0", i % 3 == 0 ? "" : second[i % 6], "One of very many.", ("credits/c.json", $$"""{ "id": "c{{i}}", "title": "C", "lines": ["x"] }"""))).ToArray();
        yield return ModPage("mods-empty", []);
        yield return ModPage("mods-few", [Trolley, Capsules, Seas], (folder, care) => { SwitchOff(care, "better-capsules"); Install(folder, Moths); }, pick: "tea-trolley");
        yield return ModPage("mods-many", [.. many, Trolley, Seas], (_, care) => { foreach (int i in new[] { 4, 9, 13, 21, 44 }) SwitchOff(care, $"mod-{i}"); }, pick: "tea-trolley");
        yield return ModPage("mods-changed", [Trolley, Capsules, Seas], (folder, _) => File.WriteAllText(Path.Combine(folder, "tea-trolley", "parts", "more.json"), "[]"));
        yield return ModPage("mods-conflict", [Trolley, Capsules, Seas], pick: "tea-trolley");
        yield return ModPage("mods-problems", [Trolley with { Needs = ["better-capsules", "sugar"] }, Capsules, Seas], (folder, _) =>
        {
            File.WriteAllText(Path.Combine(folder, "half-fetched.zip"), new string('x', 400)); File.WriteAllText(Path.Combine(folder, "better-capsules", "parts", "typo.json"), """{ "id": "tank-M", "$patch": true, "costs": 5 }""");
        }, pick: "better-capsules");
    }
}
