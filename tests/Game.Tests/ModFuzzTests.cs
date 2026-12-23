using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Engine.Sim;
using Game.Client;
using Game.Client.Audio;
using Game.Client.Audio.Music;
using Game.Client.Visuals;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Thousands of random changes to the base game's own files, each shipped as if by a mod. They are what a typing
/// mistake looks like, in every place at once. The same seeds make the same mods every time; <c>MOD_FUZZ</c> in the
/// environment asks for a longer hunt (how many mods to try, 50 when not said).</summary>
public sealed class ModFuzzTests(ITestOutputHelper output) : HostileMods
{
    private const int EditsPerMod = 50;
    private static readonly string Core = Path.Combine(ContentDatabase.FindShippedContent(), "core");
    private static readonly string[] Files = Directory.GetFiles(Core, "*.json", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "pack.json")
        .Order(StringComparer.Ordinal).ToArray();

    /// <summary>A dot is a rest in a pattern. In a chord it used to be let in, and stopped the music when its bar came.</summary>
    [Theory, InlineData("Pattern", true), InlineData("Chord", false)]
    public void ARestIsForPatternsOnly(string play, bool isGood)
    {
        var mood = System.Text.Json.JsonSerializer.Deserialize<MusicDefinition>($$"""{ "id": "x", "chords": [ { "notes": "1 3 5" } ], "parts": [ { "instrument": "{{Instruments.Names.First()}}", "play": "{{play}}", "notes": "1 . 3" } ] }""", GameJson.Options)!;
        if (isGood) mood.Validate(null); else Assert.Contains("chord tone '.'", Assert.Throws<InvalidDataException>(() => mood.Validate(null)).Message);
    }

    [Fact]
    public void RandomEditsNeverStopTheGame()
    {
        int mods = int.TryParse(Environment.GetEnvironmentVariable("MOD_FUZZ"), out int asked) ? asked
            : 50, refused = 0, first = int.TryParse(Environment.GetEnvironmentVariable("MOD_FUZZ_SEED"), out int from) ? from : 1;
        for (int seed = first; seed < first + mods; seed++)
        {
            string id = $"m{seed}", folder = Path.Combine(Mods, id); Directory.CreateDirectory(folder); var random = new Random(seed);
            var clock = Stopwatch.StartNew();
            Write($"{id}/{id}/pack.json", $$"""{ "id": "{{id}}", "name": "Mistakes", "version": "1" }""");
            for (int i = 0; i < EditsPerMod; i++) Mistake(random, $"{id}/{id}", i);
            try
            {
                var content = Soon(() => PlayableContent.Load([folder], GameRules.Create()), 30); refused += content.Issues.Count;
                Assert.Equal("core", content.Packs[0].Manifest.Id);
                foreach (var i in content.Issues.Where(i => i.Message.Contains("does not work with", StringComparison.Ordinal)))
                    output.WriteLine($"{seed}: {i.Path[folder.Length..]} {i.Message}");
                long made = Soon(() => Use(content), 30); Assert.InRange(made, 0, SoundBank.MostBytes);
            }
            catch (Exception ex) { throw new InvalidOperationException($"Seed {seed}: {ex.Message}", ex); }
            Directory.Delete(folder, true); if (clock.ElapsedMilliseconds > 700) output.WriteLine($"Seed {seed}: {clock.ElapsedMilliseconds} ms");
        }
        Assert.InRange(refused, mods * 5, mods * EditsPerMod * 4); Assert.InRange(GC.GetTotalMemory(true), 0, 2L << 30);
    }

    /// <summary>What nobody does while loading: making the sounds, building the models, starting the events and writing the music.</summary>
    private static long Use(ContentDatabase content)
    {
        var bank = new SoundBank(content); bank.Start(modsOnly: true); bank.Wait(); bank.ReportProblems();
        foreach (var e in content.Entries("parts").Where(e => !e.IsCore))
            Assert.NotEmpty(PartModels.Create(content.Get<Craft.PartDefinition>("parts", e.Id)).Sections);
        foreach (var e in content.Entries("systems").Where(e => !e.IsCore)) content.Get<WorldDefinition>("systems", e.Id).Build();
        foreach (var e in content.Entries("events").Where(e => !e.IsCore))
        {
            var set = content.Get<WorldEventSet>("events", e.Id); var system = content.Get<WorldDefinition>("systems", set.World ?? "sol").Build();
            var clock = new Engine.Core.SimClock(FlightSession.TickSeconds);
            var vessels = new SimulationModeController(clock);
            var bodies = new BodyStateController(system, clock, vessels, 1) { GivesUpHopelessWindows = true }; bodies.InstallEvents(set.Build(system));
            for (int i = 0; i < 40; i++) vessels.Advance(1_000_000);
        }
        var library = content.All<MusicDefinition>("music").ToDictionary(m => m.Id, StringComparer.Ordinal);
        foreach (var e in content.Entries("music").Where(e => !e.IsCore && !library[e.Id].IsLibrary)) Listen(library, e.Id);
        foreach (var credit in content.All<Game.Client.Screens.CreditSection>("credits")) Assert.All(credit.Lines, Assert.NotNull);
        return bank.Bytes;
    }
    private static void Listen(Dictionary<string, MusicDefinition> library, string mood)
    {
        var player = new MusicPlayer { Library = library }; player.Mood = mood; float[] left = new float[Mixer.MaxBlock], right = new float[Mixer.MaxBlock];
        for (int i = 0; i < 24; i++) player.Render(left, right);
    }

    // ---- making mistakes ------------------------------------------------

    private void Mistake(Random random, string folder, int number)
    {
        if (random.Next(12) == 0)
        {
            File.WriteAllBytes(At($"{folder}/assets/sounds/{(random.Next(2) == 0 ? "ui.click" : "x" + number)}.wav"), Recording(random)); return;
        }
        string file = Files[random.Next(Files.Length)], category = Path.GetRelativePath(Core, file).Split(Path.DirectorySeparatorChar)[0],
            text = File.ReadAllText(file), target = $"{folder}/{category}/{number}.json";
        if (random.Next(8) == 0) { Write(target, Scribble(random, text)); return; }
        var node = JsonNode.Parse(text, null, new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        // One object out of a file, so that one mistake is judged on its own.
        var entry = node is JsonArray list ? list[random.Next(list.Count)]!.DeepClone() : node;
        for (int i = random.Next(1, 3); i > 0; i--) Change(random, entry);
        Write(target, entry.ToJsonString());
    }

    private static readonly double[] Numbers = [0, -1, 1e-300, -1e-12, 1e300, -1e300, 1e29, 1e12, 2147483647, -2147483648, 9007199254740993, .5, 7];
    private static JsonNode? Something(Random random) => random.Next(9) switch
    {
        0 => null, 1 => new JsonArray(), 2 => new JsonObject(), 3 => "", 4 => "wrong", 5 => true, 6 => new JsonArray(null, new JsonArray()), 7 =>
            new JsonObject { ["id"] = "x", ["$append"] = new JsonArray(1) },
        _ => Numbers[random.Next(Numbers.Length)],
    };

    private static void Change(Random random, JsonNode root)
    {
        var places = new List<JsonNode>(); Walk(root); if (places.Count == 0) return;
        void Walk(JsonNode? n) { if (n is JsonObject o) { if (o.Count > 0) places.Add(o); foreach (var p in o) Walk(p.Value); } else if (n is JsonArray a) { if (a.Count > 0) places.Add(a); foreach (var item in a) Walk(item); } }
        var place = places[random.Next(places.Count)]; string? key = place is JsonObject named ? named.ElementAt(random.Next(named.Count)).Key : null;
        int index = place is JsonArray items ? random.Next(items.Count) : 0;
        var value = key is not null ? place[key] : place[index]; var other = places[random.Next(places.Count)];
        JsonNode? changed = random.Next(10) switch
        {
            < 5 when value?.GetValueKind() == System.Text.Json.JsonValueKind.Number =>
                random.Next(3) == 0 ? double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) * Math.Pow(10,
                    random.Next(-9, 10)) : Numbers[random.Next(Numbers.Length)],
            < 7 => Something(random), 7 => other.DeepClone(), 8 when value is not null =>
                new JsonArray(Enumerable.Range(0, random.Next(2, 400)).Select(_ => value.DeepClone()).ToArray()), _ => value?.DeepClone(),
        };
        if (random.Next(12) == 0) { if (key is not null) place.AsObject().Remove(key); else place.AsArray().RemoveAt(index); return; }
        if (random.Next(20) == 0 && key is not null) { place.AsObject().Remove(key); place[key + "s"] = changed; return; }
        if (changed is JsonValue v && v.TryGetValue(out double d) && !double.IsFinite(d)) changed = null;
        if (key is not null) place[key] = changed; else place[index] = changed;
    }

    /// <summary>A slip of the keyboard, or a file that was cut short.</summary>
    private static string Scribble(Random random, string text)
    {
        var edited = new StringBuilder(text);
        for (int i = random.Next(1, 4); i > 0 && edited.Length > 2; i--)
        {
            int at = random.Next(edited.Length);
            switch (random.Next(5))
            {
                case 0: edited.Length = at; break;
                case 1: edited[at] = "{}[]\",:0-9e\\\0\u00e9"[random.Next(14)]; break;
                case 2: edited.Remove(at, Math.Min(random.Next(1, 40), edited.Length - at)); break;
                case 3: edited.Insert(at, edited.ToString(at, Math.Min(random.Next(1, 200), edited.Length - at))); break;
                default: if (char.IsDigit(edited[at])) edited.Insert(at, "99999999"); break;
            }
        }
        return edited.ToString();
    }

    private static byte[] Recording(Random random)
    {
        int frames = random.Next(0, 4000); var bytes = new byte[44 + frames * 2]; random.NextBytes(bytes.AsSpan(44));
        using var w = new BinaryWriter(new MemoryStream(bytes));
        w.Write("RIFF"u8); w.Write(bytes.Length - 8); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(44100); w.Write(88200);
        w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(frames * 2);
        for (int i = random.Next(0, 4); i > 0; i--)
        {
            int at = random.Next(44);
            if (random.Next(2) == 0) bytes[at] = (byte)random.Next(256); else BitConverter.TryWriteBytes(bytes.AsSpan(Math.Min(at / 4 * 4, 40)),
                random.Next(3) switch { 0 => -1, 1 => random.Next(5), _ => random.Next() });
        }
        return random.Next(10) == 0 ? bytes[..random.Next(bytes.Length)] : bytes;
    }
}
