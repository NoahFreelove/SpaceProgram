using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Game.Core.Content;

/// <summary>What one mod did to one thing.</summary>
/// <param name="Said">What it wrote; null when it took the thing away.</param>
/// <param name="Part">It only gave the properties it wanted different.</param>
internal sealed record ModChange(string PackId, JsonObject? Said, bool Part);

/// <summary>Something that two mods want different things of.</summary>
/// <param name="Kind">What it is, in a word: "part".</param>
public sealed record ContestedThing(string Kind, string Name);

/// <summary>Two mods that change the same things, and not in a way that both get what they want.</summary>
/// <param name="Later">Loaded after the other, so what it says is what the game uses.</param>
public sealed record ModConflict(LoadedPack Earlier, LoadedPack Later, IReadOnlyList<ContestedThing> Things)
{
    /// <summary>More mods than this at work on one thing are not compared each with every other.</summary>
    private const int Crowd = 12;
    private static readonly Dictionary<string, string> Kinds = new(StringComparer.Ordinal)
    {
        ["parts"] = "part", ["missions"] = "mission", ["tech"] = "research", ["science"] = "experiment", ["characters"] = "character", ["crew"] = "crew member", ["texts"] = "text",
        ["dialogue"] = "conversation", ["events"] = "event", ["systems"] = "solar system", ["bodies"] = "world", ["planets"] = "looks of a world", ["ground"] = "ground",
        ["sounds"] = "sound", ["music"] = "music", ["strategies"] = "policy", ["facilities"] = "facility", ["crafts"] = "craft", ["hints"] = "hint", ["credits"] = "credits",
        ["places"] = "place", ["strays"] = "strays", ["campaign"] = "career rules",
    };

    internal static IReadOnlyList<ModConflict> Between(IReadOnlyList<LoadedPack> packs, IReadOnlyDictionary<(string Category, string Id), List<ModChange>> changes, Func<string, string, JsonObject?> now)
    {
        var order = packs.Select((p, i) => (p, i)).ToDictionary(x => x.p.Manifest.Id, x => x.i, StringComparer.Ordinal);
        var found = new SortedDictionary<(int, int), List<ContestedThing>>();
        // A mod that builds on another one means what it does to it.
        void Add(int earlier, int later, ContestedThing thing)
        {
            if (earlier == later || packs[later].Manifest.Dependencies?.Contains(packs[earlier].Manifest.Id) == true) return;
            if (!found.TryGetValue((earlier, later), out var things)) found[(earlier, later)] = things = []; if (!things.Contains(thing)) things.Add(thing);
        }
        foreach (var ((category, id), all) in changes.OrderBy(c => c.Key.Category, StringComparer.Ordinal).ThenBy(c => c.Key.Id, StringComparer.Ordinal))
        {
            var last = all.TakeLast(Crowd).ToArray(); if (last.Length < 2) continue;
            for (int b = 1; b < last.Length; b++) for (int a = 0; a < b; a++)
                if (last[a].PackId != last[b].PackId && Clash(last[a], last[b])) Add(order[last[a].PackId], order[last[b].PackId], Name(category, id, now(category, id) ?? last[a].Said));
        }
        var files = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int i = 1; i < packs.Count; i++) foreach (string name in packs[i].Files.Names.Where(n => n.StartsWith(PackFiles.Assets + "/", StringComparison.Ordinal)))
            if (files.TryGetValue(name, out var who)) who.Add(i); else files[name] = [i];
        foreach (var (name, who) in files.Where(f => f.Value.Count > 1).OrderBy(f => f.Key, StringComparer.Ordinal))
            for (int b = Math.Max(1, who.Count - Crowd); b < who.Count; b++) Add(who[b - 1], who[b], new("file", name[(name.LastIndexOf('/') + 1)..]));
        return found.Select(f => new ModConflict(packs[f.Key.Item1], packs[f.Key.Item2], f.Value)).ToArray();
    }

    private static ContestedThing Name(string category, string id, JsonObject? json)
    {
        string? Text(string name) => json?[name] is JsonValue v && v.TryGetValue(out string? text) && text.Length > 0 ? FoundMods.Printable(text, 60) : null;
        return new(Kinds.GetValueOrDefault(category, category), Text("name") ?? Text("title") ?? id);
    }

    private static bool Clash(ModChange earlier, ModChange later)
    {
        if (earlier.Said is null || later.Said is null) return earlier.Said != later.Said;
        // Given whole, the later one stands for everything, also for what the earlier one had only added.
        return later.Part ? Clash(earlier.Said, later.Said) : !JsonNode.DeepEquals(earlier.Said, later.Said);
    }

    /// <summary>Whether something of what was said first is no longer so afterwards.</summary>
    private static bool Clash(JsonNode? earlier, JsonNode? later)
    {
        if (later is JsonObject l)
        {
            if (earlier is not JsonObject e) return earlier is not JsonArray || !IsEdit(l);   // adding to a list somebody wrote leaves it as it was
            bool first = IsEdit(e), then = IsEdit(l); if (first != then) return !then;
            return then ? SameItems(e, l) : l.Any(p => p.Key != "id" && e.TryGetPropertyValue(p.Key, out var was) && Clash(was, p.Value));
        }
        return !JsonNode.DeepEquals(earlier, later);
    }
    private static bool IsEdit(JsonObject o) => o.Any(p => p.Key.StartsWith('$'));
    /// <summary>Two edits of one list get in each other's way only where they speak of the same item.</summary>
    private static bool SameItems(JsonObject earlier, JsonObject later)
    {
        static HashSet<string> Gone(JsonObject edit) => (edit["$remove"] as JsonArray ?? []).Select(i => i?.ToString() ?? "").ToHashSet(StringComparer.Ordinal);
        static JsonObject Changed(JsonObject edit) => edit["$items"] as JsonObject ?? [];
        return Changed(later).Any(i => Changed(earlier).TryGetPropertyValue(i.Key, out var was) && Clash(was, i.Value)) || Gone(later).Any(Changed(earlier).ContainsKey);
    }
}
