using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;

namespace Game.Core.Campaigns;

internal sealed record ReadyMade(string Name, string[] Parts, double DeltaV, int Seats);

/// <summary>Typed, checked view of the career content of all loaded packs. Broken entries
/// from mods are reported to the database and left out; broken core entries throw.</summary>
public sealed class CampaignContent
{
    public ContentDatabase Database { get; }
    public CampaignRules Rules { get; }
    public WorldDefinition World { get; }
    public LaunchSite Home { get; }
    public IReadOnlyDictionary<string, CharacterDefinition> Characters { get; }
    public IReadOnlyDictionary<string, TechDefinition> Tech { get; }
    public IReadOnlyDictionary<string, ExperimentDefinition> Experiments { get; }
    public IReadOnlyDictionary<string, StrategyDefinition> Strategies { get; }
    public IReadOnlyDictionary<string, CrewDefinition> Crew { get; }
    public IReadOnlyList<DialogueDefinition> Dialogue { get; }
    public IReadOnlyDictionary<string, TextDefinition> Texts { get; }
    /// <summary>Authored missions in story order, without contract templates.</summary>
    public IReadOnlyDictionary<string, Mission> Missions { get; }
    public PartIndex Parts { get; }
    /// <summary>The craft that come with the game, and what each can do. Worked out when first asked for.</summary>
    internal IReadOnlyList<ReadyMade> ReadyMade => _readyMade ??= PartCatalog.StockCrafts(Database).Select(Measured).OfType<ReadyMade>().ToArray();
    private ReadyMade? Measured(CraftDesign design)
    {
        try
        {
            var craft = Parts.Catalog.Build(design);
            return new(design.Name, craft.Parts.Select(p => p.Definition.Id).Distinct().ToArray(), FlightSession.ComputeDeltaV(craft, 1).Total, Parts.SeatsOf(craft));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return null; } // the drawing office says what is wrong with it
    }
    private ReadyMade[]? _readyMade;
    internal IReadOnlyDictionary<string, MissionJson> Templates { get; }
    /// <summary>Ways to other systems. One to a system that is not installed is as good as none.</summary>
    internal IReadOnlyList<Crossing> Crossings => _crossings ??= (Rules.Crossings ?? []).Where(c => StarOf(c) is not null).ToArray();
    private Crossing[]? _crossings;
    /// <summary>Where a way leads, as a star in the sky at home.</summary>
    internal FarStar? StarOf(Crossing way) => _stars.TryGetValue(way, out var known) ? known : _stars[way] = Seen(way);
    private readonly Dictionary<Crossing, FarStar?> _stars = new(ReferenceEqualityComparer.Instance);
    private FarStar? Seen(Crossing way)
    {
        if (Database.Find("systems", way.To) is null) return null; var there = Database.Get<WorldDefinition>("systems", way.To); var far = Heavens.PositionOf(Database, there) - Heavens.PositionOf(Database, World);
        return far.Length < 1e-6 ? null : new(there.Name, far.Normalized(), far.Length, way.Least, way.Most, way.Within * Math.PI / 180, way.By);
    }
    /// <summary>Story flags that some authored universe event listens for.</summary>
    internal IReadOnlyList<string> HeededFlags { get; }
    /// <summary>What the newsroom says about each authored event.</summary>
    internal IReadOnlyDictionary<string, string> Headlines { get; }
    /// <summary>Names of rocks that may fall one day. A craft that had one would keep the rock from appearing: nothing can share a name.</summary>
    internal IReadOnlySet<string> TakenNames { get; }
    /// <summary>Things to keep running, in the order the bills are paid.</summary>
    public IReadOnlyDictionary<string, FacilityDefinition> Facilities { get; }
    /// <summary>Missions whose dates are counted from an event set.</summary>
    internal IReadOnlyList<Mission> Dated { get; }
    internal IReadOnlyDictionary<string, DialogueDefinition[]> DialogueByTrigger { get; }
    private readonly HashSet<string> _bodies;

    /// <param name="missions">False leaves the missions out, to check them one at a time.</param>
    public CampaignContent(ContentDatabase database, string rulesId = "meridian", bool missions = true)
    {
        Database = database; Rules = database.Get<CampaignRules>("campaign", rulesId);
        World = database.Get<WorldDefinition>("systems", Rules.System);
        Home = World.Site(Rules.HomeSite); _bodies = World.Build().Bodies.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Characters = Index(Load<CharacterDefinition>("characters"), c => c.Id); Tech = Index(Load<TechDefinition>("tech"), t => t.Id);
        Experiments = Index(Load<ExperimentDefinition>("science"), e => e.Id); Strategies = Index(Load<StrategyDefinition>("strategies"), s => s.Id);
        Crew = Index(Load<CrewDefinition>("crew"), c => c.Id); Texts = Index(Load<TextDefinition>("texts"), t => t.Id);
        Parts = new(database, Rules, Tech.Values);
        HeededFlags = Load<WorldEventSet>("events").SelectMany(s => s.Events.OfType<JsonObject>()).SelectMany(e => TriggersOf(e).Select(t => (string?)t["flag"]).Append((string?)e["unlessFlag"])).OfType<string>().Distinct().ToArray();
        Headlines = Load<WorldEventSet>("events").SelectMany(s => s.Headlines ?? []).GroupBy(h => h.Key).ToDictionary(g => g.Key, g => g.First().Value.Text, StringComparer.Ordinal);
        TakenNames = Load<WorldEventSet>("events").SelectMany(s => s.Events.OfType<JsonObject>()).SelectMany(e => (e["effects"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(f => (string?)f["type"] == "spawnImpactor").Select(f => (string?)f["name"] ?? $"{e["id"]}-impactor")).ToHashSet(StringComparer.Ordinal);
        StrayKinds = Load<StrayFamily>("strays").SelectMany(f => f.Kinds).GroupBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        Facilities = Index(Load<FacilityDefinition>("facilities").OrderBy(f => f.Order), f => f.Id);
        Dialogue = Load<DialogueDefinition>("dialogue", WhyNot);
        DialogueByTrigger = Dialogue.GroupBy(d => d.On).ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.Priority).ToArray(), StringComparer.Ordinal);

        var authored = new Dictionary<string, Mission>(StringComparer.Ordinal);
        var templates = new SortedDictionary<string, MissionJson>(StringComparer.Ordinal);
        foreach (var entry in missions ? database.Entries("missions") : [])
            try
            {
                if (entry.Json.ContainsKey("vary")) { templates.Add(entry.Id, database.Get<MissionJson>("missions", entry.Id)); Sample(templates[entry.Id]); }
                else authored.Add(entry.Id, Mission.Compile(entry.Json, this));
            }
            catch (Exception ex) when (!entry.IsCore || ex is InvalidDataException)
            { templates.Remove(entry.Id); foreach (string line in ex.Message.Split('\n')) database.ReportIssue(entry, line); }
        Missions = authored; Templates = templates; Dated = authored.Values.Where(m => m.Json.Clock is not null).ToArray();
    }

    private static Dictionary<string, T> Index<T>(IEnumerable<T> items, Func<T, string> id) => items.ToDictionary(id, StringComparer.Ordinal);
    private List<T> Load<T>(string category, Func<T, string?>? check = null) where T : class
    {
        var result = new List<T>();
        foreach (var item in Database.All<T>(category))
        {
            var id = (string)typeof(T).GetProperty("Id")!.GetValue(item)!;
            if (check?.Invoke(item) is { } problem) Database.ReportIssue(Database.Find(category, id)!, problem); else result.Add(item);
        }
        return result;
    }
    /// <summary>A body's name as the system spells it.</summary>
    internal string BodyName(string body) => _bodies.TryGetValue(body, out var name) ? name : body;
    internal IReadOnlyCollection<string> BodyNames => _bodies;

    /// <summary>Events of a set that will never happen unless somebody raises a flag; the set does not wait for them.</summary>
    internal static bool WaitsForFlag(WorldEventSet set, string id) => set.Events.OfType<JsonObject>().Where(e => (string?)e["id"] == id)
        .SelectMany(TriggersOf).Any(t => (string?)t["type"] == "onFlag");
    private static IEnumerable<JsonObject> TriggersOf(JsonObject e) => (e["triggers"] as JsonArray ?? []).Append(e["trigger"]).OfType<JsonObject>();
    /// <summary>What is wrong with a line of dialogue, or null.</summary>
    internal static string? WhyNot(DialogueDefinition d) =>
        !Triggers.IsKnown(d.On) ? $"unknown trigger \"{d.On}\"{Fields.Guess(d.On, Triggers.Flight.Concat(Triggers.Office))}."
        : (d.Say is { Length: > 0 }) == (d.Exchange is { Length: > 0 }) ? "needs exactly one of \"say\" and \"exchange\"."
        : d.Say is not null && d.Speaker is null ? "\"say\" needs a \"speaker\"." : null;

    internal ObjectiveParser Objectives(List<string> errors) => new(Rules, id => Experiments.TryGetValue(id, out var e) ? e.Name.ToLowerInvariant() : null,
        id => World.LaunchSites.FirstOrDefault(s => s.Id == id) is { } s ? new(s.Name, s.Latitude, s.Longitude, 0, false) : null, Parts.Describe, errors);

    internal Mission Expand(ContractOffer offer)
    {
        var entry = Database.Find("missions", offer.Template) ?? throw new InvalidDataException($"Unknown contract template \"{offer.Template}\".");
        return Mission.Compile(ContractTemplates.Fill(entry.Json, offer.Values), this, offer.Id, offer.Extra);
    }
    /// <summary>Deals and compiles one contract, to see whether the template works.</summary>
    internal Mission Sample(MissionJson template) =>
        Expand(ContractTemplates.Deal(template, template.Id, new CampaignState { Random = 1, Act = 4, Reputation = 1000 }, 0));

    /// <summary>Kinds of stray by the name their readings are filed under. A mission may ask for one as it would for a world.</summary>
    public IReadOnlyDictionary<string, StrayKind> StrayKinds { get; }
    /// <summary>Worth of a place to an experiment, as a multiplier.</summary>
    internal double ScienceAt(string body, string experiment) => StrayKinds.TryGetValue(body, out var kind) ? kind.Science * (kind.Favours == experiment ? 2 : 1) : Rules.BodyScience.GetValueOrDefault(body, 1);
    public bool HasBody(string name) => _bodies.Contains(name) || StrayKinds.ContainsKey(name);
    internal string Name(string character) => Characters.TryGetValue(character, out var c) ? c.Name : character;
}
