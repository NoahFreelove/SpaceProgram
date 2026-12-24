using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Core.Content;

namespace Game.Core.Campaigns;

/// <summary>A compiled bonus objective.</summary>
public sealed record MissionBonus(Objective Objective, Reward Reward) { internal CampaignAction[]? Actions { get; init; } }

/// <summary>A mission or contract ready to be offered, flown and paid.</summary>
public sealed class Mission
{
    private readonly MissionJson _json;
    public string Id { get; }
    /// <summary>Content id; differs from <see cref="Id"/> for generated contracts.</summary>
    public string TemplateId => _json.Id;
    public string Title => _json.Title;
    public string Summary => _json.Summary;
    public MissionKind Kind => _json.Kind;
    public int Act => _json.Act;
    public int Order => _json.Order;
    /// <summary>Speaker id of whoever is asking.</summary>
    public string Giver => _json.Giver;
    public IReadOnlyList<string> Briefing => _json.Briefing;
    public IReadOnlyList<string> Debrief => _json.Debrief ?? [];
    public Reward Advance => _json.Advance ?? Reward.None;
    public Reward Reward { get; }
    public Reward Penalty => _json.Penalty ?? Reward.None;
    public MissionEstimate Estimate => _json.Estimate ?? new();
    public double DeadlineDays => _json.DeadlineDays;
    /// <summary>What the programme has to pay on accepting.</summary>
    public double Cost => _json.Cost;
    /// <summary>Whether its dates hang on something in the sky and not on when somebody signed.</summary>
    public bool IsDated => _json.Clock is not null;
    /// <summary>Whether it can also come true with nobody flying.</summary>
    public bool ComesByItself => _json.CompleteWhen is not null;
    /// <summary>Id of the other system it is about, or null for one at home.</summary>
    public string? Place => _json.Place;
    public bool AcrossFlights => _json.AcrossFlights;
    public bool Repeatable => _json.Repeatable;
    public IReadOnlyList<Objective> Objectives { get; }
    public IReadOnlyList<MissionBonus> Bonus { get; }
    public IReadOnlyList<ChoiceDefinition> Choices => _json.Choices ?? [];
    /// <summary>Bodies the main objectives need; without them the mission is not offered.</summary>
    public IReadOnlyList<string> Bodies { get; }
    internal MissionJson Json => _json;
    internal Condition? Requires => _json.Requires;
    internal IReadOnlyList<Objective> Fail { get; }
    internal AllObjective? Root { get; }
    internal int Slots { get; }
    internal IEnumerable<Objective> Everything => Objectives.Concat(Bonus.Select(b => b.Objective)).Concat(Fail).SelectMany(o => o.Tree());

    private readonly (Condition When, Mission Mission)[] _variants;
    /// <summary>This mission on the terms that hold at present. The goals are the same on all of them.</summary>
    internal Mission For(CampaignState state)
    { foreach (var v in _variants) if (v.When.Holds(state, TriggerContext.About(""))) return v.Mission; return this; }

    private Mission(MissionJson json, string id, Reward extra, Objective[] objectives, MissionBonus[] bonus, Objective[] fail)
    {
        _json = json; Id = id; Reward = (json.Reward ?? Reward.None) + extra; Objectives = objectives; Bonus = bonus; Fail = fail;
        if (objectives.Length > 0) Root = new(objectives);
        int slot = 0; if (Root is not null) Root.Slot = slot++;
        foreach (var o in Everything) o.Slot = slot++;
        _variants = (json.Variants ?? []).Select(v => (v.When!, new Mission(v.Over(json) with { Variants = null }, id, extra, objectives, bonus, fail))).ToArray();
        Slots = slot; Bodies = Objectives.SelectMany(o => o.Bodies).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>Compiles mission JSON; throws with every problem found, one per line.</summary>
    internal static Mission Compile(JsonObject source, CampaignContent content, string? id = null, Reward? extra = null)
    {
        MissionJson json;
        try { json = source.Deserialize<MissionJson>(GameJson.Options) ?? throw new InvalidDataException("Empty mission."); }
        catch (JsonException ex) { throw new InvalidDataException(ex.Message, ex); }
        var errors = new List<string>(); var parser = content.Objectives(errors);
        Objective[] List(IEnumerable<JsonObject>? items, string name) => (items ?? []).Select((o, i) => parser.Parse(o, $"{name}[{i}]")).OfType<Objective>().ToArray();
        var objectives = List(json.Objectives, "objectives");
        var bonus = (json.Bonus ?? []).Select((b, i) => (b.Reward, b.Actions, Goal: b.Objective is null ? null : parser.Parse(b.Objective, $"bonus[{i}].objective"))).Where(b => b.Goal is not null).Select(b => new MissionBonus(b.Goal!, b.Reward ?? Reward.None) { Actions = b.Actions }).ToArray();
        var fail = List(json.Fail, "fail");
        if (string.IsNullOrWhiteSpace(json.Title)) errors.Add("\"title\" is empty.");
        if (json.Briefing is not { Length: > 0 }) errors.Add("\"briefing\" needs at least one paragraph.");
        if (json.Choices is { Length: > 0 } && objectives.Length > 0) errors.Add("a mission has either \"objectives\" or \"choices\", not both.");
        if (json.Choices is not { Length: > 0 } && objectives.Length == 0 && errors.Count == 0) errors.Add("needs \"objectives\" (or \"choices\" for a decision).");
        if (json.OpensDays != 0 && json.Clock is null) errors.Add("\"opensDays\" needs a \"clock\": the event set it is counted from.");
        if (json.Cost < 0) errors.Add("\"cost\" cannot be negative.");
        foreach (var (variant, i) in (json.Variants ?? []).Select((v, i) => (v, i)))
        {
            if (variant.When is null) errors.Add($"variants[{i}] needs a \"when\".");
            if (variant.OpensDays is > 0 && json.Clock is null) errors.Add($"variants[{i}]: \"opensDays\" needs a \"clock\".");
        }
        foreach (var action in json.ActionLists.SelectMany(a => a))
            if (Campaign.ProblemWith(action) is { } problem) errors.Add(problem);
        if (errors.Count > 0) throw new InvalidDataException(string.Join("\n", errors));
        return new(json, id ?? json.Id, extra ?? Reward.None, objectives, bonus, fail);
    }

    internal ObjectiveProgress[] NewProgress() => Enumerable.Range(0, Slots).Select(_ => new ObjectiveProgress()).ToArray();

    /// <summary>Advances progress by one observation.</summary>
    internal (bool Done, bool BonusOpen, bool Failed) Update(FlightFacts f, ObjectiveProgress[] slots)
    {
        bool done = Root is null || Root.Update(f, slots), open = false, failed = false;
        foreach (var b in Bonus) if (!b.Objective.Update(f, slots) && !b.Objective.Hopeless(f, slots[b.Objective.Slot])) open = true;
        // Limits among the bonuses are only settled when the flight is.
        if (Bonus.Any(b => !b.Objective.Latches)) open = true;
        foreach (var o in Fail) failed |= o.Update(f, slots);
        return (done, open, failed);
    }
}

/// <summary>Deals concrete contracts from templates (missions with a <c>vary</c> block).</summary>
internal static class ContractTemplates
{
    /// <summary>Draws a value for each variable. Options and ranges may carry extra pay.</summary>
    internal static ContractOffer Deal(MissionJson template, string id, CampaignState state, double now)
    {
        var values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal); var extra = Reward.None;
        foreach (var (name, node) in template.Vary!)
        {
            JsonElement value;
            if (node is JsonArray options)
            {
                var open = options.Where(o => Allowed(o, state)).ToArray();
                if (open.Length == 0) throw new InvalidDataException($"vary.{name}: no option is available.");
                var pick = open[state.Draw(open.Length)]!; value = JsonSerializer.SerializeToElement(pick, GameJson.Options);
                if (pick is JsonObject o) extra += Pay(o);
            }
            else if (node is JsonObject range)
            {
                double min = range["min"]!.GetValue<double>(), max = range["max"]!.GetValue<double>(), step = range["step"]?.GetValue<double>() ?? 1;
                int count = (int)Math.Floor((max - min) / step + 1e-9) + 1, k = state.Draw(count);
                value = JsonSerializer.SerializeToElement(min + k * step); extra += Pay(range) * k;
            }
            else throw new InvalidDataException($"vary.{name} must be a list of options or a range with min, max and step.");
            values[name] = value;
        }
        return new(id, template.Id, values, extra, now, now + (template.OfferDays > 0 ? template.OfferDays : 40) * Units.DaySeconds);
    }
    private static Reward Pay(JsonObject o) => new(Number(o, "funds"), Number(o, "science"), Number(o, "reputation"));
    private static double Number(JsonObject o, string name) => o[name]?.GetValue<double>() ?? 0;
    private static bool Allowed(JsonNode? option, CampaignState state) =>
        (option as JsonObject)?["when"] is not { } when || when.Deserialize<Condition>(GameJson.Options)!.Holds(state, TriggerContext.About(""));

    /// <summary>Fills <c>{name}</c>, <c>{name.property}</c> and <c>{name:distance|duration|mass|speed}</c>.
    /// A string that is only a placeholder takes the value's own type.</summary>
    internal static JsonObject Fill(JsonObject template, IReadOnlyDictionary<string, JsonElement> values)
    {
        JsonElement? Find(string key)
        {
            string[] path = key.Split('.', 2);
            if (!values.TryGetValue(path[0], out var v)) return null;
            if (path.Length == 1) return v.ValueKind == JsonValueKind.Object && v.TryGetProperty("value", out var inner) ? inner : v;
            return v.ValueKind == JsonValueKind.Object && v.TryGetProperty(path[1], out var p) ? p : null;
        }
        JsonNode? Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o: var filled = new JsonObject(); foreach (var (k, v) in o) if (k is not "vary") filled[k] = Walk(v); return filled;
                case JsonArray a: return new JsonArray(a.Select(Walk).ToArray());
                case JsonValue s when s.GetValueKind() == JsonValueKind.String:
                    string text = s.GetValue<string>(); int open = text.IndexOf('{');
                    if (open < 0) return s.DeepClone();
                    if (open == 0 && text.IndexOf('}') == text.Length - 1 && Find(text[1..^1]) is { } whole) return JsonNode.Parse(whole.GetRawText());
                    return JsonValue.Create(Replace(text, key =>
                    {
                        string[] parts = key.Split(':', 2);
                        if (Find(parts[0]) is not { } v) return null;
                        if (v.ValueKind != JsonValueKind.Number) return v.ToString();
                        double n = v.GetDouble();
                        return parts.ElementAtOrDefault(1) switch { null => Units.Count(n), "distance" => Units.Distance(n), "duration" => Units.Duration(n), "mass" => Units.Mass(n), "speed" => Units.Speed(n), _ => null };
                    }));
                default: return node?.DeepClone();
            }
        }
        return (JsonObject)Walk(template)!;
    }

    internal static string Replace(string text, Func<string, string?> value)
    {
        int from = 0; var result = new System.Text.StringBuilder();
        while (text.IndexOf('{', from) is >= 0 and var open && text.IndexOf('}', open) is >= 0 and var close)
        {
            string key = text[(open + 1)..close];
            result.Append(text, from, open - from).Append(value(key) ?? throw new InvalidDataException($"unknown placeholder {{{key}}}."));
            from = close + 1;
        }
        return result.Append(text, from, text.Length - from).ToString();
    }
}
