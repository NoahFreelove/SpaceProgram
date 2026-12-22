using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Tests;

/// <summary>Core content over a stand-in solar system that has every world and event set
/// the story names, so campaign tests do not depend on how the real ones are authored.</summary>
internal static class CampaignWorld
{
    /// <summary>Content is deserialized lazily into a cache that is not safe to fill from two
    /// threads, so the classes that share it run one after another.</summary>
    internal const string Serial = "Campaign content";
    private const string System = """
        { "id": "sol", "name": "Test system", "root": { "name": "Sun", "mu": 1.32712440018e20, "radius": 6.96e8, "children": [
          { "name": "Cinder", "mu": 2.2e12, "radius": 250000, "orbit": { "a": 5.79e10, "e": 0.2, "i": 0.1, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 1, "epoch": 0 } },
          { "name": "Veil", "mu": 3.2e12, "radius": 570000, "atmosphere": { "seaLevelDensity": 60, "scaleHeight": 7000, "topAltitude": 90000 }, "orbit": { "a": 1.08e11, "e": 0.01, "i": 0.05, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 2, "epoch": 0 } },
          { "name": "Terra", "mu": 3531600000000.0, "radius": 600000, "physicsAltitude": 80000, "rotation": { "period": 21600, "epochAngle": 0, "epoch": 0 },
            "atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 5000, "topAltitude": 70000, "composition": "N2/O2" },
            "orbit": { "a": 149598000000.0, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "children": [ { "name": "Luna", "mu": 65138398000.0, "radius": 200000, "orbit": { "a": 12000000, "e": 0.01, "i": 0.05, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 1, "epoch": 0 } } ] },
          { "name": "Rust", "mu": 3.0e11, "radius": 320000, "orbit": { "a": 2.28e11, "e": 0.09, "i": 0.03, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0.8, "epoch": 0 } },
          { "name": "Goliath", "mu": 2.8e14, "radius": 6000000, "orbit": { "a": 7.78e11, "e": 0.05, "i": 0.02, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 3, "epoch": 0 }, "children": [
            { "name": "Forge", "mu": 1.9e12, "radius": 500000, "orbit": { "a": 27000000, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "Rime", "mu": 2.8e11, "radius": 300000, "orbit": { "a": 43000000, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 2, "epoch": 0 } },
            { "name": "Murk", "mu": 1.0e12, "radius": 450000, "orbit": { "a": 128500000, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 4, "epoch": 0 } } ] },
          { "name": "Sable", "mu": 7.0e10, "radius": 210000, "orbit": { "a": 2.9e12, "e": 0.2, "i": 0.2, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 5, "epoch": 0 } } ] },
          "launchSites": [ { "id": "cape", "name": "Cape Meridian", "body": "Terra", "latitude": 0, "longitude": -135 } ] }
        """;
    /// <summary>The first and last event of each real set, under their real names, half a minute after they are called for. The Visitor takes as long as it does.</summary>
    private static readonly Dictionary<string, (string First, string Last)> Sets = new()
    { ["first-light"] = ("first-light", "first-light-strike"), ["strays"] = ("stray-1", "stray-5-strike"), ["ring-maker"] = ("goliath-leans", "morsel-breaks"), ["visitor"] = ("visitor-passes", "visitor-gone"),
      ["moths"] = ("moth-1", "moth-4-strike") };
    private const string Arrival = """
        { "id": "visitor-found", "trigger": { "type": "atTime", "seconds": 0 }, "effects": [ { "type": "spawnIntruder", "name": "Visitor", "parent": "Sun", "mu": 2e12, "blackHole": true, "mode": "soi",
          "encounter": { "body": "Luna", "afterSeconds": 18000000, "missDistance": 5000000, "semiMajorAxis": 1.2e11, "approachAngleDegrees": -20, "inclinationDegrees": 4, "phaseDegrees": 110 } } ] },
        """;
    private static string EventSet(string id) => $$"""
        { "id": "{{id}}", "name": "{{id}}", "events": [{{(id == "visitor" ? Arrival : "")}}
          { "id": "{{Sets[id].First}}", "trigger": { "type": "atTime", "seconds": {{(id == "visitor" ? 837 * 21600 : 30)}} }, "effects": [ { "type": "addCrater", "target": "Terra", "direction": [ -1, 0, 0 ], "radiusMeters": 6000, "depthMeters": 800, "rimHeightMeters": 200 } ] },
          { "id": "{{Sets[id].Last}}", "trigger": { "type": "afterEvent", "eventId": "{{Sets[id].First}}", "delaySeconds": 5 }, "effects": [ { "type": "addCrater", "target": "Luna", "direction": [ 1, 0, 0 ], "radiusMeters": 900, "depthMeters": 100, "rimHeightMeters": 20 } ] } ] }
        """;

    internal static readonly ContentDatabase Content = Build();
    private static ContentDatabase Build()
    {
        string root = Directory.CreateTempSubdirectory("spaceprogram-campaign-").FullName;
        try
        {
            WriteWorld(root);
            return ContentDatabase.LoadDefault(root);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>Writes the stand-in solar system as a mod pack below <paramref name="root"/>.</summary>
    internal static void WriteWorld(string root)
    {
        void Write(string path, string text) { path = Path.Combine(root, "stand-in", path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Write("pack.json", """{ "id": "stand-in", "name": "Stand-in", "version": "1" }"""); Write("systems/sol.json", System);
        foreach (string id in Sets.Keys) Write($"events/{id}.json", EventSet(id));
    }

    /// <summary>The stand-in world plus one extra pack of content.</summary>
    internal static ContentDatabase With(params (string Path, string Text)[] files)
    {
        string root = Directory.CreateTempSubdirectory("spaceprogram-rules-").FullName;
        try
        {
            WriteWorld(root);
            foreach (var (path, text) in files.Append(("pack.json", """{ "id": "zz-test", "name": "Test", "version": "1" }""")))
            { string full = Path.Combine(root, "zz-test", path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
            return ContentDatabase.LoadDefault(root);
        }
        finally { Directory.Delete(root, true); }
    }

    internal static Campaign New(ulong seed = 1) => Campaign.New(Content, seed);
    internal static CraftLoadout Stack(params string[] parts) { var catalog = new PartCatalog(Content); return CraftLoadout.FromStack(parts.Select(id => catalog[id]).ToArray()); }

    internal static CraftLoadout Stock(string id) => new PartCatalog(Content).Build(Content.Get<CraftDesign>("crafts", id));

    /// <summary>Skips the ladder: everything researched, plenty of money.</summary>
    internal static Campaign Rich(ulong seed = 1)
    { var c = New(seed); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); return c; }

    /// <summary>Marks missions as done, as if their story had been played.</summary>
    internal static void Played(this Campaign c, params string[] missions)
    { foreach (string id in missions) { c.State.Active.Remove(id); c.State.Completed[id] = new(0, id, Reward.None, 0, 1); } c.Changed(); c.Settle(); }
}
