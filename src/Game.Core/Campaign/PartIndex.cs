using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Core.Content;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Campaigns;

/// <summary>Career facts about parts: selection by property, price, seats and which
/// tech provides them. Reads the raw part JSON, so parts may carry properties
/// (<c>cost</c>, <c>seats</c>, <c>tags</c>...) this class was never told about.</summary>
public sealed class PartIndex
{
    private readonly PartPricing _pricing;
    private readonly IReadOnlyDictionary<string, int> _seats;
    private readonly Dictionary<string, JsonObject> _json = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _providers = new(StringComparer.Ordinal), _instruments = new(StringComparer.Ordinal);
    public PartCatalog Catalog { get; }

    internal PartIndex(ContentDatabase content, CampaignRules rules, IEnumerable<TechDefinition> tech)
    {
        Catalog = new(content); _pricing = rules.Pricing; _seats = rules.CrewSeats;
        foreach (var part in Catalog.Parts) _json[part.Id] = content.Find("parts", part.Id)!.Json;
        foreach (var (id, json) in _json)
            if (json["science"]?["experiment"]?.ToString() is { Length: > 0 } experiment) (_instruments.TryGetValue(experiment, out var list) ? list : _instruments[experiment] = []).Add(id);
        foreach (var node in tech)
            foreach (var id in _json.Keys.Where(id => node.Unlocks?.Any(s => Matches(id, s)) == true))
                (_providers.TryGetValue(id, out var list) ? list : _providers[id] = []).Add(node.Id);
    }

    private JsonObject JsonOf(string id) => _json.TryGetValue(id, out var json) ? json : [];

    public bool Matches(string partId, PartSelector selector)
    {
        var json = JsonOf(partId);
        return selector.Is.All(p => Has(json, p.Key, p.Value)) && selector.Not?.Any(p => Has(json, p.Key, p.Value)) != true;
    }
    private static bool Has(JsonObject json, string name, JsonElement wanted)
    {
        // Any of several values may be given; sizes compare against the wider end.
        if (wanted.ValueKind == JsonValueKind.Array) return wanted.EnumerateArray().Any(w => Has(json, name, w));
        if (name == "size") return string.Equals(Text(new[] { json["top"], json["bottom"] }.MaxBy(SizeRank)), wanted.ToString(), StringComparison.OrdinalIgnoreCase);
        return json[name] switch
        {
            JsonArray list => list.Any(i => string.Equals(Text(i), wanted.ToString(), StringComparison.OrdinalIgnoreCase)),
            null => false, var node => string.Equals(Text(node), wanted.ToString(), StringComparison.OrdinalIgnoreCase),
        };
    }
    private static string? Text(JsonNode? node) => node?.ToString();
    private static int SizeRank(JsonNode? node) => Enum.TryParse<PartSize>(Text(node), true, out var size) ? (int)size : -1;

    /// <summary>Parts matching a selector.</summary>
    public IEnumerable<PartDefinition> Select(PartSelector selector) => Catalog.Parts.Where(p => Matches(p.Id, selector));
    internal bool AnyMatch(PartSelector selector) => _json.Keys.Any(id => Matches(id, selector));

    /// <summary>Tech nodes that provide a part; empty means it is available from the start.</summary>
    public IReadOnlyList<string> ProvidersOf(string partId) => _providers.TryGetValue(partId, out var list) ? list : [];

    private static double? Number(JsonObject json, string name) => json[name] is { } n && n.GetValueKind() == JsonValueKind.Number ? n.GetValue<double>() : null;

    /// <summary>Parts whose <c>science.experiment</c> names an experiment. None means it needs no instrument.</summary>
    public IReadOnlyList<string> InstrumentsFor(string experiment) => _instruments.TryGetValue(experiment, out var list) ? list : [];
    internal IEnumerable<(string Part, string Experiment)> Instruments => _instruments.SelectMany(i => i.Value.Select(p => (p, i.Key)));

    /// <summary>Price of one part without propellant.</summary>
    public double CostOf(PartDefinition part)
    {
        if (Number(JsonOf(part.Id), "cost") is { } stated) return stated;
        double rate = _pricing.PerDryKg.GetValueOrDefault(part.Role != EngineRole.None ? part.Role.ToString() : part.Kind.ToString(), _pricing.PerDryKg.GetValueOrDefault("Other", 1));
        return Math.Round(_pricing.Fixed + part.DryMassKg * rate);
    }
    public double FuelCost(double kilograms) => kilograms * _pricing.PerFuelKg;
    public double CostOf(CraftLoadout craft) => Math.Round(craft.Parts.Sum(p => CostOf(p.Definition)) + FuelCost(craft.FuelKg));

    public int SeatsOf(PartDefinition part) => (Number(JsonOf(part.Id), "seats") ?? (JsonOf(part.Id)["command"] is JsonObject command ? Number(command, "crew") ?? 0 : null)) is { } stated ? (int)stated
        : part.Kind == PartKind.Command ? _seats.GetValueOrDefault(part.Bottom.ToString()) : 0;
    public int SeatsOf(CraftLoadout craft) => craft.Parts.Sum(p => SeatsOf(p.Definition));

    internal string Describe(PartSelector selector) => _json.Keys.Where(id => Matches(id, selector)).Take(2).ToArray() is [var only] ? Catalog[only].Name
        : string.Join(" ", selector.Is.Values.Select(v => v.ValueKind == JsonValueKind.Array ? string.Join(" or ", v.EnumerateArray()) : v.ToString()));
}
