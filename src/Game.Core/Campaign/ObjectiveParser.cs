using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Game.Core.Campaigns;

/// <summary>Turns objective JSON into a tree. The vocabulary is this table and nothing else.</summary>
internal sealed class ObjectiveParser(CampaignRules rules, Func<string, string?> experimentName, Func<string, Place?> site, Func<PartSelector, string> partName, List<string> errors)
{
    private static readonly string[] Types = ["altitude", "speed", "mach", "measure", "orbit", "reach", "escape", "land", "return", "impact", "crew", "seats", "carry", "limit",
        "proximity", "science", "witness", "event", "flag", "all", "any", "sequence", "together", "hold", "not", "never"];
    internal static IReadOnlyList<string> Vocabulary => Types;

    internal Objective? Parse(JsonObject json, string path)
    {
        var f = new Fields(json, path, errors);
        string type = f.Need("type"); string? label = f.Text("text");
        Objective? result = type switch
        {
            "altitude" => new MeasureObjective(Measure.All[f.OneOf("above", "datum", "terrain") == "terrain" ? "terrainAltitude" : "altitude"], NeedRange(f), f.Text("body"), false, rules.HomeBody),
            "speed" => new MeasureObjective(Measure.All[(f.OneOf("frame", "surface", "orbit", "vertical", "horizontal") ?? "surface") switch
                { "orbit" => "orbitalSpeed", "vertical" => "verticalSpeed", "horizontal" => "horizontalSpeed", _ => "surfaceSpeed" }], NeedRange(f), f.Text("body"), false, rules.HomeBody),
            "mach" => new MeasureObjective(Measure.All["mach"], NeedRange(f), f.Text("body"), false, rules.HomeBody),
            "measure" => MeasureOf(f),
            "orbit" => new OrbitObjective(f.Text("body"), f.Range("Periapsis"), f.Range("Apoapsis"), f.Range("Inclination"), f.Range("Eccentricity"), f.Range("Period")),
            "reach" => new ReachBodyObjective(f.Need("body"), Positive(f, "within")),
            "escape" => new EscapeObjective(f.Need("body")),
            "land" => new LandObjective(f.Text("body"), false, Positive(f, "maxSpeed"), f.Flag("undamaged"), PlaceOf(f)),
            "return" => new LandObjective(null, true, Positive(f, "maxSpeed"), f.Flag("undamaged"), PlaceOf(f)),
            "impact" => new ImpactObjective(f.Need("body"), f.Range("Speed")),
            "crew" => new CrewObjective(f.Has("min") || f.Has("max") ? f.Range() : new(1, null), f.OneOf("role", "pilot", "engineer", "scientist") is { } r ? Enum.Parse<CrewRole>(r, true) : null),
            "seats" => new SeatsObjective(NeedRange(f)),
            "carry" => Carry(f),
            "limit" => Limit(f),
            "proximity" => new ProximityObjective(f.Need("to"), f.Range("Distance") is { IsOpen: false } d ? d : Missing(f, "minDistance or maxDistance"), Positive(f, "maxSpeed")),
            "science" => Science(f),
            "witness" => new WitnessObjective(f.Text("event"), f.Text("events"), f.OneOf("what", "any", "impact", "breakup", "all") ?? "any", f.Text("body")),
            "event" => Event(f),
            "flag" => new FlagObjective(f.Need("name"), f.Text("value") ?? "true"),
            "all" => new AllObjective(Children(f)),
            "any" => new AnyObjective(Children(f)),
            "sequence" => new SequenceObjective(Children(f)),
            "together" => new TogetherObjective(Instant(f, Children(f))),
            "hold" => Hold(f),
            "never" => Child(f) is { } c ? new NeverObjective(Instant(f, [c])[0]) : null,
            "not" => Child(f) is { } c ? new NotObjective(Instant(f, [c])[0]) : null,
            _ => null,
        };
        if (!Types.Contains(type)) { if (f.Has("type")) f.Error($"unknown objective type \"{type}\"{Fields.Guess(type, Types)}."); return null; }
        f.Finish();
        if (result is not null) result.Label = string.IsNullOrWhiteSpace(label) ? null : label;
        return result;
    }

    private static Bounds Missing(Fields f, string what) { f.Error($"needs {what}."); return default; }
    private static Bounds NeedRange(Fields f) { var b = f.Range(); return b.IsOpen ? Missing(f, "\"min\" or \"max\"") : b; }
    private static double? Positive(Fields f, string name)
    { var v = f.Number(name); if (v <= 0) f.Error($"\"{name}\" must be above zero."); return v; }

    private MeasureObjective MeasureOf(Fields f)
    {
        string name = f.Need("field");
        if (!Measure.All.TryGetValue(name, out var measure)) { if (name != "") f.Error($"unknown field \"{name}\"{Fields.Guess(name, Measure.All.Keys)}."); measure = Measure.All["altitude"]; }
        return new(measure, NeedRange(f), f.Text("body"), f.Flag("limit"), rules.HomeBody);
    }

    private Objective[] Children(Fields f)
    {
        var children = f.Objects("of").Select((c, i) => Parse(c, $"{f.Path}.of[{i}]")).OfType<Objective>().ToArray();
        if (children.Length == 0) f.Error("needs \"of\": a list with at least one objective.");
        return children;
    }
    private Objective? Child(Fields f)
    {
        if (f.Object("condition") is { } c) return Parse(c, f.Path + ".condition");
        f.Error("needs \"condition\": one objective."); return null;
    }
    private static Objective[] Instant(Fields f, Objective[] children)
    {
        foreach (var c in children.Where(c => !c.Instant)) f.Error($"\"{c.Text}\" takes time to complete and cannot be used as a momentary condition here.");
        return children;
    }
    private HoldObjective? Hold(Fields f)
    {
        double seconds = f.Number("seconds", 0); if (seconds <= 0) f.Error("needs \"seconds\" above zero.");
        return Child(f) is { } c ? new(seconds, Instant(f, [c])[0]) : null;
    }
    private CarryObjective Carry(Fields f)
    {
        var part = f.As<PartSelector>("part"); if (part is null) f.Error("needs \"part\": {\"is\": {...}}.");
        part ??= new([]); return new(part, f.Number("count", 1), f.Text("name") ?? partName(part));
    }
    private LimitObjective Limit(Fields f)
    {
        var limit = (cost: Positive(f, "cost"), mass: Positive(f, "massKg"), stages: Positive(f, "stages"), parts: Positive(f, "parts"), seconds: Positive(f, "seconds"));
        if (limit == default) f.Error("needs at least one of cost, massKg, stages, parts, seconds.");
        return new(limit.cost, limit.mass, limit.stages, limit.parts, limit.seconds ?? (limit == default ? 1 : null), rules.Currency.Name);
    }
    private ScienceObjective Science(Fields f)
    {
        string? id = f.Text("experiment"), name = id is null ? "any measurement" : experimentName(id);
        if (name is null) f.Error($"unknown experiment \"{id}\".");
        return new(id, name ?? "", f.Text("body"), f.OneOf("situation", Situations.All), f.Text("biome"), f.Flag("recovered"));
    }
    private static EventObjective Event(Fields f)
    {
        string name = f.Need("name");
        if (name != "" && !Triggers.Flight.Contains(name)) f.Error($"unknown flight event \"{name}\"{Fields.Guess(name, Triggers.Flight)}.");
        return new(name, f.Number("count", 1), f.Range("Magnitude"), f.Text("body"));
    }
    private Place? PlaceOf(Fields f)
    {
        if (f.Object("place") is not { } json) return null;
        var p = new Fields(json, f.Path + ".place", errors);
        double radius = p.Number("radius", 0); if (radius <= 0) p.Error("needs \"radius\" in metres.");
        Place? place;
        if (p.Text("site") is { } id) { place = site(id); if (place is null) p.Error($"unknown launch site \"{id}\"."); }
        else if (p.Flag("crater")) place = new("a crater", 0, 0, radius, true);
        else
        {
            if (!p.Has("latitude") || !p.Has("longitude")) p.Error("needs \"site\", \"crater\": true, or \"latitude\" and \"longitude\" in degrees.");
            place = new(p.Text("name") ?? "the marked place", p.Number("latitude", 0), p.Number("longitude", 0), radius, false);
        }
        p.Finish();
        return place is null ? null : place with { Radius = radius };
    }
}
