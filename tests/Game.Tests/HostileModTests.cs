using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Game.Client;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Mods that are wrong in every way we know of. Whatever they do is said about them, and the game carries on.</summary>
public abstract class HostileMods : IDisposable
{
    protected string Mods { get; } = Directory.CreateTempSubdirectory("spaceprogram-hostile-").FullName;
    public void Dispose()
    {
        Unlock(new(Mods)); Directory.Delete(Mods, true); GC.SuppressFinalize(this);
        // Some of these mods lock their own folders.
        static void Unlock(DirectoryInfo folder)
        {
            if (folder.LinkTarget is not null) return;
            if (!OperatingSystem.IsWindows()) folder.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            foreach (var inner in folder.EnumerateDirectories()) Unlock(inner);
        }
    }

    protected string At(string path) { string full = Path.Combine(Mods, path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); return full; }
    protected void Write(string path, string text) => File.WriteAllText(At(path), text);
    /// <summary>A mod called <c>bad</c>, or another name, with one file in it.</summary>
    protected void Mod(string file, string json, string id = "bad")
    {
        if (!File.Exists(At($"{id}/pack.json"))) Write($"{id}/pack.json", $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "1" }""");
        Write($"{id}/{file}", json);
    }

    /// <summary>Runs something that must neither throw nor take long.</summary>
    protected static T Soon<T>(Func<T> work, double seconds = 20)
    {
        var task = Task.Factory.StartNew(work, TaskCreationOptions.LongRunning);
        Assert.True(Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds))).Result == task, $"still busy after {seconds} s");
        return task.GetAwaiter().GetResult();
    }
    protected ContentDatabase Load() => Soon(() => PlayableContent.Load([Mods], GameRules.Create()));

    protected static ContentIssue Problem(ContentDatabase content, string text, string pack = "bad")
    {
        var issue = content.Issues.FirstOrDefault(i => i.PackId == pack && (i.Path + " " + i.Message).Contains(text, StringComparison.OrdinalIgnoreCase));
        Assert.True(issue is not null, $"Nobody was told about \"{text}\". Said: {string.Join(" | ", content.Issues.Select(i => $"[{i.PackId}] {i.Path}: {i.Message}"))}"); return issue!;
    }
    /// <summary>What the menu and the sandbox do with the content.</summary>
    protected static void Playable(ContentDatabase content)
    {
        var session = new FlightSession(content, content.Get<WorldDefinition>("systems", "sol"),
            new PartCatalog(content).Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), LaunchKind.Orbit);
        for (int i = 0; i < 5; i++) session.Tick();
        Assert.Equal("core", content.Packs[0].Manifest.Id); Assert.Equal("Space Program", content.Packs[0].Manifest.Name);
    }
}

public sealed class HostileFileTests : HostileMods
{
    [Fact]
    public void AModCannotPassItselfOffAsTheBaseGame()
    {
        Write("core/pack.json", "{ nope"); Write("claims/pack.json", """{ "id": "core", "name": "Not the game", "version": "9" }""");
        Write("claims/parts/x.json", "{ nope");
        Write("shouts/pack.json", """{ "id": "CORE", "name": "Not the game", "version": "9" }""");
        var content = Load(); Playable(content);
        Assert.Single(content.Packs); Assert.Equal(3, content.Issues.Count); Assert.DoesNotContain(content.Issues, i => i.PackId == "core");
        Problem(content, "reserved for the base game", "claims"); Problem(content, "reserved for the base game", "shouts");
    }

    [Theory]
    [InlineData("\\u0000")] [InlineData("a b")] [InlineData("../../etc/passwd")] [InlineData("a/b")] [InlineData("é")] [InlineData("...")]
    public void OddIdsAreRefused(string id)
    {
        Mod("sounds/odd.json", $$"""[ { "id": "{{id}}", "seconds": 1, "layers": [ { "source": "White" } ] }, { "id": "fine", "layers": [ { "source": "White" } ] } ]""");
        Write("odd/pack.json", $$"""{ "id": "{{id}}", "name": "Odd", "version": "1" }""");
        var content = Load(); Playable(content);
        // Its neighbours in the file are unharmed.
        Problem(content, "letters, digits"); Problem(content, "letters, digits", "odd"); Assert.NotNull(content.Find("sounds", "fine"));
        Assert.Null(content.ResolveAsset("sounds/\0.wav"));
    }

    [Fact]
    public void FoldersNobodyMayReadAreReported()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }"""); Mod("missions/hidden/x.json", "{}");
        Mod("sounds/x.json", "{}", "shut");
        File.SetUnixFileMode(At("bad/missions/hidden"), UnixFileMode.None); File.SetUnixFileMode(Path.Combine(Mods, "shut"), UnixFileMode.None);
        var content = Load(); Playable(content);
        Problem(content, "hidden"); Problem(content, "cannot be read", "shut"); Assert.Equal(2500, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
        File.SetUnixFileMode(Mods, UnixFileMode.None); content = Load(); Playable(content); Assert.Contains(content.Issues, i => i.Path == Mods);
    }

    [Fact]
    public void LinksAreNotFollowed()
    {
        if (OperatingSystem.IsWindows()) return;
        string secret = At("secret.txt"); File.WriteAllText(secret, "hunter2 is the password");
        Mod("parts/fine.json", "[]");
        File.CreateSymbolicLink(At("bad/parts/outside.json"), secret); File.CreateSymbolicLink(At("bad/parts/zero.json"), "/dev/zero");
        File.CreateSymbolicLink(At("bad/assets/sounds/ui.click.wav"), secret); File.CreateSymbolicLink(At("bad/assets/dangling.png"), At("nowhere"));
        Directory.CreateSymbolicLink(At("bad/parts/again"), At("bad/parts")); Directory.CreateSymbolicLink(At("bad/parts/loop"), Path.Combine(Mods, "bad"));
        Directory.CreateSymbolicLink(At("linked"), Path.Combine(Mods, "bad"));
        Directory.CreateDirectory(At("manifest/x")); File.CreateSymbolicLink(At("manifest/pack.json"), "/dev/zero");
        var content = Load(); Playable(content);
        foreach (string name in new[] { "outside.json", "zero.json", "ui.click.wav", "dangling.png", "again", "loop" })
            Assert.Contains("link", Problem(content, name).Message, StringComparison.Ordinal);
        Problem(content, "link", "linked"); Problem(content, "link", "manifest");
        Assert.DoesNotContain(content.Issues, i => i.Message.Contains("hunter2", StringComparison.Ordinal));
        Assert.Null(content.ResolveAsset("sounds/ui.click.wav"));
    }

    /// <summary>What reads fonts is a C library whose authors ask never to be given a font from a stranger. Whatever a mod brings, the letters are ours.</summary>
    [Fact]
    public void TheLettersAreAlwaysTheGamesOwn()
    {
        foreach (var font in Game.Client.Ui.Fonts.All) Mod($"assets/fonts/{font.File}.ttf", "not a font at all");
        var content = Load(); Playable(content);
        foreach (var font in Game.Client.Ui.Fonts.All)
            Assert.Equal(File.ReadAllBytes(Path.Combine(content.Packs[0].Directory, "assets", "fonts", font.File + ".ttf")), Game.Client.Ui.Fonts.Read(content, font.File));
    }

    [Fact]
    public void PipesAndDevicesAreNotOpened()
    {
        if (OperatingSystem.IsWindows()) return;
        Mod("parts/fine.json", "[]"); Mod("assets/note.txt", "x"); Directory.CreateDirectory(At("piped/x"));
        foreach (string path in new[] { "bad/parts/pipe.json", "bad/assets/pipe.wav", "piped/pack.json" }) Process.Start("mkfifo", At(path)).WaitForExit();
        var content = Load(); Playable(content);
        Problem(content, "pipe.json"); Problem(content, "pack.json", "piped"); Assert.Null(content.ResolveAsset("pipe.wav"));
        Assert.NotNull(content.ResolveAsset("note.txt"));
    }

    [Fact]
    public void AHugeFileIsNotRead()
    {
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }""");
        foreach (string path in new[] { "bad/parts/huge.json", "bad/assets/huge.wav", "vast/pack.json" }) using (var file = File.Create(At(path)))
            file.SetLength(3L << 30);
        long before = GC.GetTotalAllocatedBytes(); var content = Load(); Playable(content);
        Assert.InRange(GC.GetTotalAllocatedBytes() - before, 0, 500L << 20);
        Problem(content, "huge.json"); Problem(content, "huge.wav"); Problem(content, "too large", "vast"); Assert.Null(content.ResolveAsset("huge.wav"));
        Assert.Equal(2500, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
    }

    [Fact]
    public void AModWithTooMuchInItIsLeftOut()
    {
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2500 }""", "many"); Directory.CreateDirectory(At("many/notes/x"));
        for (int i = 0; i <= ModLimits.Files; i++) File.Create(At($"many/notes/{i}")).Dispose();
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2600 }""", "heavy"); string filler = new(' ', ModLimits.JsonFileBytes - 10);
        for (int i = 0; i <= ModLimits.JsonBytes / ModLimits.JsonFileBytes; i++) Write($"heavy/parts/{i}.json", "[]" + filler);
        string deep = "bad/parts/" + string.Concat(Enumerable.Repeat("d/", 40)) + "x.json";
        Mod("parts/fine.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2700 }"""); Write(deep, "[]");
        var content = Load(); Playable(content);
        Problem(content, "files", "many"); Problem(content, "MB", "heavy"); Problem(content, "deep");
        Assert.Equal(2700, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
        Assert.Equal(["core", "bad"], content.Packs.Select(p => p.Manifest.Id));
    }

    [Theory]
    [InlineData("""{ "id": "bad", "name": "Bad", "version": "1", "dependencies": [null, "", "x"], "loadAfter": [null] }""")]
    [InlineData("""{ "id": "bad", "name": null, "version": null, "author": null, "description": null, "dependencies": null }""")]
    [InlineData("""{ "id": "bad" }""")] [InlineData("""{ "id": 7 }""")] [InlineData("null")] [InlineData("[]")] [InlineData("")] [InlineData("""{ "id": "bad", "format": 2 }""")]
    public void AnyManifestIsSurvived(string manifest)
    {
        Write("bad/pack.json", manifest); var content = Load(); Playable(content);
        Assert.All(content.Packs, p => { Assert.NotNull(p.Manifest.Name); Assert.NotNull(p.Manifest.Version); Assert.NotNull(p.Manifest.Author); Assert.NotNull(p.Manifest.Description); });
    }
}

/// <summary>Well formed JSON that asks for something no game can give.</summary>
public sealed class HostileContentTests : HostileMods
{
    [Fact]
    public void WhatTheGameNeedsCannotBeTakenAway()
    {
        foreach (string entry in new[] { "systems/sol", "campaign/meridian", "missions/first-hop", "parts/command-S", "parts/tank-S", "parts/gear-S",
            "parts/starter-S", "parts/decoupler-S", "parts/adapter-S-M", "parts/tank-M", "parts/heavy-M" })
            Mod(entry + ".json", $$"""{ "id": "{{entry.Split('/')[1]}}", "$remove": true }""");
        Mod("parts/spare.json", """{ "id": "gear-XL", "$remove": true }""");
        var content = Load(); Playable(content);
        Assert.Equal(11, content.Issues.Count(i => i.Message.Contains("cannot start without this", StringComparison.Ordinal)));
        Assert.Null(content.Find("parts", "gear-XL"));
    }

    [Theory]
    [InlineData("parts", """{ "id": "command-S", "$patch": true, "lengthMeters": 1e9 }""", "lengthMeters")]
    [InlineData("parts", """{ "id": "command-S", "$patch": true, "dryMassKg": null }""", "dryMassKg")]
    [InlineData("parts", """{ "id": "command-S", "$patch": true, "dryMassKg": "heavy" }""", "should be a number")]
    [InlineData("parts", """{ "id": "command-S", "$patch": true, "top": "L", "bottom": "L" }""", "does not work with this change")]
    [InlineData("systems", """{ "id": "sol", "$patch": true, "launchSites": [] }""", "launchSites")]
    [InlineData("systems", """{ "id": "sol", "$patch": true, "launchSites": null }""", "launchSites")]
    [InlineData("systems", """{ "id": "sol", "$patch": true, "root": { "children": { "$remove": [ "Terra" ] } } }""", "Terra")]
    [InlineData("systems", """{ "id": "sol", "$patch": true, "root": { "children": { "$items": { "Terra": { "radius": 1e-3 } } } } }""", "radius")]
    [InlineData("missions", """{ "id": "first-hop", "$patch": true, "objectives": [ { "type": "tea" } ] }""", "unknown objective type")]
    [InlineData("campaign", """{ "id": "meridian", "$patch": true, "system": "nowhere" }""", "nowhere")]
    [InlineData("campaign", """{ "id": "meridian", "$patch": true, "startMission": "nowhere" }""", "nowhere")]
    public void AnImpossibleChangeFallsBackToTheBaseGame(string category, string json, string expected)
    {
        Mod($"{category}/x.json", json); var content = Load(); Playable(content);
        var issue = Problem(content, expected); Assert.EndsWith("The base game's version is used instead.", issue.Message, StringComparison.Ordinal);
        Assert.Single(content.Issues);
        Assert.Equal(["core", "bad"], content.Packs.Select(p => p.Manifest.Id));
    }

    /// <summary>Each of these is one entry of a category, and what the player should be told about it.</summary>
    public static TheoryData<string, string, string> Impossible => new()
    {
        // Wrong shapes: nothing the JSON reader minds, everything that later code trips over.
        { "credits", """{ "id": "x" }""", "title" }, { "credits", """{ "id": "x", "title": "X", "lines": [null] }""", "lines[0]" },
        { "sounds", """{ "id": "x", "layers": null }""", "layers" }, { "sounds", """{ "id": "x", "layers": [null] }""", "layers[0]" },
        { "sounds", """{ "id": "x", "layers": [ { "source": "Sine", "partials": [[]] } ] }""", "partials" },
        { "sounds", """{ "id": "x", "layers": [ { "filters": [null] } ] }""", "filters[0]" },
        { "sounds", """{ "id": "x", "layers": [ { "hz": [null] } ] }""", "hz" }, { "music", """{ "id": "x", "parts": null }""", "parts" },
        { "music", """{ "id": "x", "phrases": { "a": null } }""", "phrases.a" }, { "music", """{ "id": "x", "mode": null }""", "mode" },
        { "planets", """{ "id": "x", "lowColor": [1] }""", "lowColor" }, { "planets", """{ "id": "x", "lowColor": null }""", "lowColor" },
        { "planets", """{ "id": "x", "clouds": { "color": [1, 2, 3, 4] } }""", "clouds.color" },
        { "crafts", """{ "id": "x", "name": "X", "parts": [null] }""", "parts[0]" },
        { "crafts", """{ "id": "x", "name": "X", "parts": [], "stages": [null] }""", "stages[0]" },
        { "events", """{ "id": "x", "name": "X", "events": [ 7 ] }""", "objects" }, { "events", """{ "id": "x", "name": "X", "events": null }""", "events" },
        { "missions", """{ "id": "x", "title": "X", "giver": "okafor", "briefing": null }""", "briefing" },
        { "missions", """{ "id": "x", "title": "X", "giver": "okafor", "briefing": ["b"], "objectives": [null] }""", "objectives[0]" },
        { "missions", """{ "id": "x", "title": "X", "giver": "okafor", "briefing": ["b"], "objectives": [ { "type": "orbit" } ], "onAccept": [ { "type": null } ] }""", "type" },
        { "dialogue", """{ "id": "x", "on": "liftoff", "speaker": "okafor", "say": [null] }""", "say[0]" },
        { "dialogue", """{ "id": "x", "on": null }""", "on" },
        { "tech", """{ "id": "x", "name": "X", "description": "", "cost": 1, "unlocks": [ { "is": null } ] }""", "unlocks[0].is" },
        { "science", """{ "id": "x", "name": "X", "description": "", "baseValue": 1, "results": [ { "text": [] } ] }""", "text" },
        { "texts", """{ "id": "x", "passages": null }""", "passages" }, { "ground", """{ "id": "luna", "body": "Luna", "rules": [] }""", "rules" },
        { "places", """{ "id": "x", "name": "X", "body": "Luna" }""", "kind" },
        // Said twice: the last one would win, or the reader would stumble over it much later.
        { "parts", """{ "id": "x", "ID": "y", "name": "X", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 1, "fuelKg": 1 }""", "twice" },
        { "systems", """{ "id": "x", "name": "X", "launchSites": [], "root": { "mu": 1, "mu": 2 } }""", "twice" },
        { "music", """{ "id": "x", "phrases": { "a b.c": 7 } }""", "should be text" },
        { "music", """{ "id": "x", "phrases": { "]": 7, "[": 8 } }""", "should be text" },
        // Work without end.
        { "sounds", """{ "id": "x", "layers": [ { "source": "Sine", "repeat": 2147483647 } ] }""", "repeat" },
        { "sounds", """{ "id": "x", "layers": [ { "source": "Crackle", "rate": 1e30 } ] }""", "rate" },
        { "sounds", """{ "id": "x", "layers": [ { "source": "Crackle", "rate": [[0, 60], [0.5, 1e30]], "shockMs": 1e30 } ] }""", "rate" },
        { "sounds", """{ "id": "x", "layers": [ { "source": "Crackle", "shockMs": 1e9 } ] }""", "shockMs" },
        { "sounds", """{ "id": "x", "layers": [ { "source": "White" } ], "room": { "size": 200000 } }""", "room.size" },
        { "sounds", """{ "id": "x", "layers": [ { "source": "Pluck", "hz": 1e-9 } ] }""", "hz" },
        { "sounds", """{ "id": "x", "seconds": 1e9, "layers": [ { "source": "White" } ] }""", "seconds" },
        { "sounds", """{ "id": "voice.x", "speaker": { "pause": 1e9 } }""", "pause" },
        { "sounds", """{ "id": "x", "speaker": { "pitchHz": 100 } }""", "voice." },
        { "music", """{ "id": "x", "chords": [ { "notes": "1" } ], "parts": [ { "play": "Pattern", "notes": "1", "steps": 1e9 } ] }""", "steps" },
        { "music", """{ "id": "x", "phrases": { "a": "1:1e-9" }, "chords": [ { "notes": "1" } ], "parts": [ { "play": "Phrase", "notes": "a" } ] }""",
                "beats" },
        { "music", """{ "id": "x", "phrases": { "a": "1:1" }, "chords": [ { "notes": "1", "bars": 500 } ], "parts": [ { "play": "Phrase", "notes": "a", "shuffle": true, "stretch": 1e-12 } ] }""", "stretch" },
        { "music", """{ "id": "x", "phrases": { "a": "r:1" }, "chords": [ { "notes": "1" } ], "parts": [ { "play": "Phrase", "notes": "a" } ] }""", "rests" }, { "music", """{ "id": "x", "chords": [ { "notes": "1", "bars": 2147483647 }, { "notes": "1", "bars": 2147483647 }, { "notes": "1", "bars": 10 } ], "parts": [ { "notes": "1" } ] }""", "bars" },
        { "music", """{ "id": "x", "chords": [ { "notes": "" } ], "parts": [ { "notes": "1" } ] }""", "notes" },
        { "music", """{ "id": "x", "root": 2147483647, "chords": [ { "notes": "1" } ], "parts": [ { "notes": "1" } ] }""", "root" },
        { "music", """{ "id": "x", "chords": [ { "notes": "1", "bars": 4 } ], "parts": [ { "notes": "1", "bars": [ [-2147483648, 2147483647] ] } ] }""",
            "bars" },
        { "parts", """{ "id": "x", "name": "X", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 1, "fuelKg": 1, "lengthMeters": 3e8 }""", "lengthMeters" }, { "parts", """{ "id": "x", "name": "X", "kind": "Command", "top": "S", "bottom": "S", "dryMassKg": 1, "command": { "crew": 2000000000 } }""", "crew" },
        { "parts", """{ "id": "x", "name": "X", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 1e29, "fuelKg": 1e29 }""", "dryMassKg" },
        { "crafts", """{ "id": "x", "name": "X", "parts": [ { "id": "a", "part": "command-S", "symmetry": 2147483647 } ] }""", "symmetry" },
        { "planets", """{ "id": "x", "atmosphere": { "rayleigh": [0, 0, 0], "scaleHeightMeters": 0 } }""", "scaleHeightMeters" },
        { "planets", """{ "id": "x", "ground": [ { "pattern": "ripples", "size": 0 } ] }""", "ground.size" }, { "planets", """{ "id": "x", "ground": [ { "pattern": "ripples", "size": 1, "echoes": 900 } ] }""", "ground.echoes" },
        { "planets", """{ "id": "x", "ground": [ { "pattern": "cracks", "size": 1 }, { "pattern": "cracks", "size": 1 }, { "pattern": "cracks", "size": 1 }, { "pattern": "cracks", "size": 1 }, { "pattern": "cracks", "size": 1 } ] }""", "ground" },
        { "planets", """{ "id": "x", "stones": { "largest": 1e9 } }""", "stones.largest" }, { "planets", """{ "id": "x", "stones": null }""", "stones" },
        { "tech", """{ "id": "x", "name": "X", "description": "", "cost": 1, "column": 1e9 }""", "column" },
        { "facilities", """{ "id": "x", "name": "X", "description": "", "funds": 1e20 }""", "funds" },
        { "facilities", """{ "id": "x", "name": "X", "description": "", "sight": 1e9 }""", "sight" },
        { "strays", """{ "id": "x", "name": "X", "around": "Sun", "belts": [ { "count": 2147483647, "from": 1e9, "to": 2e9 } ], "kinds": [ { "id": "a", "name": "A stray", "about": "a" } ], "names": [] }""", "count" },
        { "strays", """{ "id": "x", "name": "X", "around": "Sun", "belts": [ { "count": 10, "from": 2e9, "to": 1e9 } ], "kinds": [ { "id": "a", "name": "A stray", "about": "a" } ], "names": [] }""", "to" },
        { "strays", """{ "id": "x", "name": "X", "around": "Sun", "belts": [ { "count": 10, "from": 1e9, "to": 2e9, "eccentricity": 1 } ], "kinds": [ { "id": "a", "name": "A stray", "about": "a" } ], "names": [] }""", "eccentricity" },
        { "strays", """{ "id": "x", "name": "X", "around": "Sun", "belts": [ { "count": 10, "from": 1e9, "to": 2e9 } ], "kinds": [], "names": [] }""", "kinds" },
        { "strays", """{ "id": "x", "name": "X", "around": "Sun", "watch": "guessing", "belts": [ { "count": 10, "from": 1e9, "to": 2e9 } ], "kinds": [ { "id": "a", "name": "A stray", "about": "a" } ], "names": [] }""", "guessing" },
        { "campaign", """{ "id": "meridian", "$patch": true, "monthDays": 0 }""", "monthDays" },
        { "campaign", """{ "id": "meridian", "$patch": true, "contractRefreshDays": -1 }""", "contractRefreshDays" },
        { "campaign", """{ "id": "meridian", "$patch": true, "maxStrategies": 0 }""", "maxStrategies" },
        { "campaign", """{ "id": "meridian", "$patch": true, "yearMonths": 0 }""", "yearMonths" },
        { "missions", """{ "id": "x", "title": "X", "giver": "okafor", "briefing": ["b"], "objectives": [ { "type": "orbit" } ], "onAccept": [ { "type": "advanceDays", "amount": 1e29 } ] }""", "advanceDays" },
        { "missions", """{ "id": "x", "title": "X", "giver": "okafor", "briefing": ["b"], "objectives": [ { "type": "orbit" } ], "vary": { "n": { "min": 0, "max": 10, "step": 0 } } }""", "step" },
        { "missions", """{ "id": "x", "title": "X", "giver": "okafor", "briefing": ["b"], "objectives": [ { "type": "orbit" } ], "vary": { "n": [] } }""",
            "vary.n" },
        { "events", """{ "id": "x", "name": "X", "events": [ { "id": "x1", "trigger": { "type": "atTime", "seconds": 1e29 }, "effects": [ { "type": "removeBody", "target": "Luna" } ] } ] }""", "seconds" },
        { "events", """{ "id": "x", "name": "X", "events": [ { "id": "x1", "trigger": { "type": "onFlag", "flag": 7 }, "effects": [ { "type": "removeBody", "target": "Luna" } ] } ] }""", "flag" },
    };

    [Theory] [MemberData(nameof(Impossible))]
    public void TheImpossibleIsRefusedAndExplained(string category, string json, string expected)
    {
        Mod($"{category}/x.json", json); var content = Load(); Playable(content);
        var issue = Problem(content, expected); Assert.Single(content.Issues); Assert.EndsWith("x.json", issue.Path, StringComparison.Ordinal);
        Assert.DoesNotContain("System.", issue.Message, StringComparison.Ordinal); Assert.DoesNotContain("Exception", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AStarSystemHasRoomForOnlySoManyBodies()
    {
        static string Moon(int i) => $$"""{ "name": "M{{i}}", "mu": 1, "radius": 10, "orbit": { "a": {{1e9 + i * 1e5}}, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } }""";
        Mod("systems/many.json", $$"""{ "id": "many", "name": "Many", "launchSites": [ { "id": "a", "name": "A", "body": "Sun", "latitude": 0, "longitude": 0 } ], "root": { "name": "Sun", "mu": 1e20, "radius": 1e8, "children": [ {{string.Join(",", Enumerable.Range(0, 2000).Select(Moon))}} ] } }""");
        var content = Load(); Playable(content); Problem(content, "bodies"); Assert.Null(content.Find("systems", "many"));
    }

    [Fact]
    public void OneBadEntryDoesNotTakeItsNeighboursWithIt()
    {
        Mod("parts/mine.json", """
            [ { "id": "good-1", "name": "G", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 1, "fuelKg": 1 }, 7, { "name": "no id" },
                { "id": "bad-1", "kind": "Tank" },
              { "id": "good-2", "name": "G", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 1, "fuelKg": 1 },
                  { "id": "nobody", "$patch": true, "cost": 1 }, { "id": "tank-S", "$patch": "yes" } ]
            """);
        var content = Load(); Playable(content); Assert.NotNull(content.Find("parts", "good-1")); Assert.NotNull(content.Find("parts", "good-2"));
        Assert.Equal(5, content.Issues.Count);
    }

    [Fact]
    public void ABadChangeToAnotherModLeavesThatModAsItWas()
    {
        Write("a/pack.json", """{ "id": "a", "name": "Tea Urns", "version": "1" }"""); Mod("parts/p.json", """{ "id": "urn", "name": "Urn", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 1, "fuelKg": 1 }""", "a");
        Mod("parts/p.json", """{ "id": "urn", "$patch": true, "fuelKg": -1 }""", "b");
        var content = Load(); Playable(content);
        Assert.EndsWith("The version from Tea Urns is used instead.", Problem(content, "fuelKg", "b").Message, StringComparison.Ordinal);
        Assert.Equal("a", content.Find("parts", "urn")!.PackId);
    }

    [Fact]
    public void ManySmallEditsCannotAddUp()
    {
        string more = string.Join(",", Enumerable.Range(0, 9000).Select(i => $"\"{i}\"")),
            many = string.Join(",", Enumerable.Repeat("""{ "id": "x", "$patch": true, "description": "y" }""", 5000));
        Mod("texts/t.json", $$"""[ { "id": "x", "passages": [] }, {{many}} ]""");
        Mod("tech/t.json", $$"""{ "id": "y", "name": "Y", "description": "", "cost": 1, "requires": [ {{more}} ] }""");
        Mod("tech/u.json", """{ "id": "workshop", "$patch": true, "requires": { "$append": [""" + more + "] } }", "worse");
        var content = Load(); Playable(content); Problem(content, "16 times"); Problem(content, "requires");
        Assert.InRange(content.Issues.Count, 2, 2 * (ModLimits.Problems + 1));
    }

    [Fact]
    public void WhenOnlyTheWholeIsWrongTheModAtFaultIsFound()
    {
        // Each of these keeps every rule; together with the base game they make a career nobody can start.
        Mod("parts/p.json", """{ "id": "tank-S", "$patch": true, "fuelKg": 2100 }""", "a");
        Mod("parts/p.json", """{ "id": "tank-S", "$patch": true, "cost": 5 }""", "c");
        Mod("parts/p.json", """{ "id": "command-S", "$patch": true, "top": "L", "bottom": "L" }""", "b");
        var content = Load(); Playable(content);
        Problem(content, "command-S", "b"); Assert.Single(content.Issues); Assert.Equal(["core", "a", "b", "c"], content.Packs.Select(p => p.Manifest.Id));
        Assert.Equal(2100, content.Get<PartDefinition>("parts", "tank-S").FuelKg);
    }

    [Fact]
    public void ALongChainOfConsequencesEnds()
    {
        string chain = string.Join(",", Enumerable.Range(0, 3000).Select(i => $$"""{ "id": "c{{i}}", "title": "C", "giver": "okafor", "briefing": ["b"], "hidden": true, "objectives": [ { "type": "orbit" } ], "onComplete": [ { "type": "completeMission", "id": "c{{i + 1}}" } ] }"""));
        Mod("missions/chain.json", $"[ {chain} ]"); Mod("missions/start.json", """{ "id": "go", "title": "Go", "giver": "okafor", "briefing": ["b"], "autoAccept": true, "repeatable": true, "choices": [ { "id": "a", "label": "A", "text": "t", "result": "r", "actions": [ { "type": "completeMission", "id": "c0" } ] } ], "completeWhen": {}, "onComplete": [ { "type": "completeMission", "id": "c0" } ] }""");
        var content = Load(); Playable(content);
    }
}

/// <summary>The base game has to pass the rules mods are held to, with room to spare.</summary>
public sealed class ContentRulesTests
{
    [Fact]
    public void TheBaseGameKeepsEveryRule()
    {
        var content = ContentDatabase.LoadDefault(); var rules = CoreRules.Create(); var wrong = new System.Collections.Generic.List<string>();
        foreach (string category in rules.Categories)
        {
            Assert.NotEmpty(content.Entries(category));
            foreach (var entry in content.Entries(category))
                try { rules.Check(entry); if (rules.Linked.Contains(category)) rules.CheckFit(content, entry); }
                catch (InvalidDataException ex) { wrong.Add($"{category}/{entry.Id}: {ex.Message}"); }
        }
        Assert.Empty(wrong);
        Assert.All(new[] { "systems/sol", "campaign/meridian", "missions/first-hop" }, e => Assert.True(rules.IsEssential(e.Split('/')[0], e.Split('/')[1])));
    }
}
