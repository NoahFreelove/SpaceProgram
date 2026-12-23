using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>What kind of ground a spot is.</summary>
/// <param name="Id">Stable, unique across bodies, e.g. <c>terra/meridian-highlands</c>.</param>
/// <param name="Region">The broad part of the body it lies in, e.g. "Near Side"; "Surface" where none is named.</param>
public sealed record Biome(string Id, string Name, string Region);

/// <summary>One kind of ground on a body. Every condition given must hold; the first rule that fits wins, so
/// the list runs from the particular to the general and ends with a rule that has no conditions.</summary>
/// <param name="MinHeight">Metres above sea level, or above the datum where there is no sea.</param>
/// <param name="MinLatitude">Distance from the equator in degrees, either hemisphere.</param>
/// <param name="Ground">A landform the spot must belong to; see <see cref="Biomes.Grounds"/>.</param>
/// <param name="Least">How strongly, 0 to 1. Canyon floors and thin cracks want less than the usual half.</param>
/// <param name="Near">Id of a place the spot must lie within; <paramref name="Within"/> replaces the place's own radius.</param>
public sealed record BiomeRule(string Id, string Name, double? MinHeight = null, double? MaxHeight = null, double? MinLatitude = null, double? MaxLatitude = null,
    string? Ground = null, double Least = .5, string? Near = null, double? Within = null);

/// <summary>A broad named part of a body, in degrees. A longitude range may run through 180.</summary>
public sealed record BiomeRegion(string Name, double South = -90, double North = 90, double West = -180, double East = 180);

/// <summary>The ground rules of one body, from the <c>ground</c> category.</summary>
public sealed record BiomeSet(string Id, string Body, BiomeRule[] Rules, BiomeRegion[]? Regions = null);

/// <summary>Names the ground at a position, from the same terrain function that shapes it: the same spot is
/// the same biome on every machine and at any time.</summary>
public static class Biomes
{
    /// <summary>What <see cref="BiomeRule.Ground"/> may say.</summary>
    public static IReadOnlyCollection<string> Grounds => Traits.Keys;
    private static readonly Dictionary<string, Func<TerrainTraits, double>> Traits = new(StringComparer.Ordinal)
    {
        ["mountains"] = t => t.Mountains, ["rugged"] = t => t.Rugged, ["flooded"] = t => t.Flooded, ["crater"] = t => t.Crater, ["canyon"] = t => t.Canyon,
        ["dunes"] = t => t.Dunes, ["cracks"] = t => t.Cracks, ["ice"] = t => t.Ice, ["volcano"] = t => t.Volcano, ["plateau"] = t => t.Plateau
    };
    private sealed record Loaded(BiomeSet Set, Place?[] Near);
    private static readonly ConditionalWeakTable<ContentDatabase, ConcurrentDictionary<string, Loaded>> Cache = [];
    private static readonly Biome Nowhere = new("unknown", "Unmapped ground", "Surface");

    public static Biome At(ContentDatabase content, CelestialBody body, double latitude, double longitude) => At(content, body, Geography.Direction(latitude, longitude));

    /// <summary>The biome at a body-fixed direction; on a gas giant, the cloud band.</summary>
    public static Biome At(ContentDatabase content, CelestialBody body, Vec3d bodyFixedDirection)
    {
        ArgumentNullException.ThrowIfNull(content); ArgumentNullException.ThrowIfNull(body);
        if (Find(content, body) is not { } loaded) return Nowhere;
        if (body.Remade) return new($"{loaded.Set.Id}/{Cooled.Id}", Cooled.Name, "Surface");
        var (latitude, longitude) = Geography.FromDirection(bodyFixedDirection);
        var ground = body.Terrain?.TraitsAt(bodyFixedDirection.Normalized()) ?? default;
        double height = ground.Height - (body.SeaLevelAltitude ?? 0);
        for (int i = 0; i < loaded.Set.Rules.Length; i++)
        {
            var r = loaded.Set.Rules[i];
            if (height < r.MinHeight || height > r.MaxHeight || Math.Abs(latitude) < r.MinLatitude || Math.Abs(latitude) > r.MaxLatitude) continue;
            if (r.Ground is { } kind && Traits[kind](ground) < r.Least) continue;
            if (loaded.Near[i] is { } place && place.DistanceFrom(body, bodyFixedDirection) > (r.Within ?? place.Radius)) continue;
            return new($"{loaded.Set.Id}/{r.Id}", r.Name, Region(loaded.Set, latitude, longitude));
        }
        return Nowhere;
    }

    /// <summary>Every biome a body can have, in rule order.</summary>
    public static IReadOnlyList<BiomeRule> On(ContentDatabase content, CelestialBody body) => Find(content, body) is not { } loaded ? [] : body.Remade ? [Cooled] : loaded.Set.Rules;
    /// <summary>All there is on a world that has melted and cooled down again: ground that nobody has charted, and worth new readings.</summary>
    private static readonly BiomeRule Cooled = new("new-ground", "New Ground");

    private static string Region(BiomeSet set, double latitude, double longitude) => set.Regions?.FirstOrDefault(r => latitude >= r.South && latitude <= r.North
        && (r.West <= r.East ? longitude >= r.West && longitude <= r.East : longitude >= r.West || longitude <= r.East))?.Name ?? "Surface";

    private static Loaded? Find(ContentDatabase content, CelestialBody body)
    {
        var sets = Cache.GetValue(content, static _ => new(StringComparer.Ordinal)); string id = BodyInfo.IdOf(body.Name);
        if (sets.TryGetValue(id, out var known)) return known;
        return content.Find("ground", id) is null ? null : sets.GetOrAdd(id, Prepare(content, content.Get<BiomeSet>("ground", id)));
    }
    /// <summary>Throws with the reason when a set cannot be used.</summary>
    internal static void Check(ContentDatabase content, BiomeSet set) => Prepare(content, set);
    private static Loaded Prepare(ContentDatabase content, BiomeSet set)
    {
        void Require(bool good, string problem) { if (!good) throw new InvalidDataException($"ground/{set.Id}: {problem}"); }
        Require(set.Rules is { Length: > 0 }, "no rules.");
        Require(set.Rules.Select(r => r.Id).Distinct().Count() == set.Rules.Length, "two rules share an id.");
        Require(set.Rules[^1] with { Id = "", Name = "" } == new BiomeRule("", ""), "the last rule must have no conditions, so that every spot has a biome.");
        foreach (var r in set.Rules)
        {
            Require(r.Ground is null || Traits.ContainsKey(r.Ground), $"rule '{r.Id}' names unknown ground '{r.Ground}'; use one of {string.Join(", ", Traits.Keys)}.");
            Require(r.Least is > 0 and <= 1, $"rule '{r.Id}' asks for a strength of {r.Least}; use more than 0, at most 1.");
            Require(r.Near is null || content.Find("places", r.Near) is not null, $"rule '{r.Id}' is near unknown place '{r.Near}'.");
            Require(r.Within is null || r.Near is not null, $"rule '{r.Id}' has a distance but no place.");
        }
        return new(set, set.Rules.Select(r => r.Near is null ? null : content.Get<Place>("places", r.Near)).ToArray());
    }
}
