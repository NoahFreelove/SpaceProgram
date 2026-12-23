using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Content;

/// <summary>Loads mods and makes sure that the game starts with them.</summary>
/// <remarks>Rules catch what is wrong with one thing. That everything together still makes a game is easiest to find out by
/// playing it: with mods present, the flight behind the menu, the sandbox and the first months of a career are gone through
/// without a window. When that fails, whatever caused it is found by trying again without it.</remarks>
public static class PlayableContent
{
    public static ContentDatabase Load(IReadOnlyCollection<string> modRoots, ContentRules? rules = null, IReadOnlyCollection<string>? off = null) =>
        Load(FoundMods.In(modRoots), rules, off);
    public static ContentDatabase Load(FoundMods mods, ContentRules? rules = null, IReadOnlyCollection<string>? off = null)
    {
        rules ??= CoreRules.Create(); string shipped = ContentDatabase.FindShippedContent();
        var leftOut = new Dictionary<string, string>(StringComparer.Ordinal);
        ContentDatabase Open(IEnumerable<string>? without = null, IReadOnlyDictionary<(string, string), string>? restore = null) =>
            ContentDatabase.Load(shipped, mods, rules, (off ?? []).Concat(without ?? []).ToArray(), leftOut, restore);
        while (true)
        {
            var content = Open(); if (content.Packs.Count == 1 || WhyNot(content) is not { } why) return content;
            if (Restored(content, why, restore => Open(null, restore)) is { } mended) return mended;
            // The first mod in load order that does not work with those before it. The base game alone does.
            int good = 0, bad = content.Packs.Count - 1;
            while (bad - good > 1)
            {
                int middle = (good + bad) / 2;
                if (WhyNot(Open(content.Packs.Skip(middle + 1).Select(p => p.Manifest.Id))) is { } reason) { bad = middle; why = reason; } else good = middle;
            }
            leftOut[content.Packs[bad].Manifest.Id] = $"This mod was left out, because the game does not work with it. {why}";
        }
    }

    /// <summary>A change to something the game cannot do without is taken back before a whole mod is.</summary>
    private static ContentDatabase? Restored(ContentDatabase content, string why, Func<IReadOnlyDictionary<(string, string), string>, ContentDatabase> open)
    {
        var restore = content.ChangedEssentials.ToDictionary(e => (e.Category, e.Id), _ => $"The game does not work with this change. {why}");
        if (restore.Count == 0 || WhyNot(open(restore)) is not null) return null;
        foreach (var key in restore.Keys.ToArray())
        {
            // Those that did no harm stay.
            if (restore.Count == 1) break; string reason = restore[key]; restore.Remove(key); if (WhyNot(open(restore)) is not null) restore[key] = reason;
        }
        return open(restore);
    }

    private static string? WhyNot(ContentDatabase content) { try { Rehearse(content); return null; } catch (Exception ex) { return Plainly.Say(ex); } }

    /// <summary>What the menu, the sandbox and the first months of a career do with the content.</summary>
    internal static void Rehearse(ContentDatabase content)
    {
        var world = content.Get<WorldDefinition>("systems", CoreRules.HomeSystem); var parts = new PartCatalog(content);
        foreach (var launch in new[] { LaunchKind.Orbit, LaunchKind.Pad })
        {
            var flight = new FlightSession(content, world, parts.Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2), launch);
            for (int i = 0; i < 5; i++) flight.Tick();
            if (launch == LaunchKind.Pad) flight.Save();
        }
        foreach (var craft in PartCatalog.StockCrafts(content)) DesignCompiler.Compile(craft, parts);
        var career = Campaign.New(content); career.AdvanceTime(90 * Units.DaySeconds); career.TakeLines(); career.Save();
        foreach (string text in career.Content.Texts.Keys) career.Compose(text);
    }
}
