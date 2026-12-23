using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Scripts;
using Game.Core.World;
using Place = Game.Core.World.Place;
using Game.Craft;
using static Game.Core.Content.ContentRules;

namespace Game.Core.Content;

/// <summary>What the categories read by the simulation and the career must satisfy. Upper limits are far above anything
/// in the base game: they stop loops that never end and sums that overflow, not ambition.</summary>
public static class CoreRules
{
    /// <summary>The system the menu, the sandbox and the career take place in, and the rules of that career.</summary>
    internal const string HomeSystem = "sol", CareerRules = "meridian";
    private const double Money = 1e12, Days = 1e5;

    public static ContentRules Create()
    {
        // Checking every mission against the career it belongs to means knowing that career; once is enough.
        (ContentDatabase? Content, int Revision, CampaignContent? Career) known = default;
        CampaignContent CareerOf(ContentDatabase content)
        {
            if (known.Content != content || known.Revision != content.Revision) known = (content, content.Revision, new(content, CareerRules, missions: false));
            return known.Career!;
        }
        return new ContentRules()
            .Add<PartDefinition>("parts", CheckPart)
            .Add<Galaxy>("galaxies", Galaxy.Check)
            .Add<WorldDefinition>("systems", CheckSystem, FitSystem)
            .Add<WorldEventSet>("events", CheckEvents, FitEvents)
            .Add<Place>("places", p => { LatitudeAndLongitude(p.Latitude, p.Longitude); Range("radius", p.Radius, 0, 1e12); })
            .Add<BiomeSet>("ground", g => { Count("rules", g.Rules.Length, 500, 1); Count("regions", g.Regions?.Length ?? 0, 500); }, Biomes.Check)
            .Add<BodyInfo>("bodies").Add<CoachHint>("hints").Add<CharacterDefinition>("characters")
            .Add<CraftDesign>("crafts", CheckCraft)
            .Add<TechDefinition>("tech", CheckTech).Add<ExperimentDefinition>("science", CheckExperiment)
            .Add<CrewDefinition>("crew", c => { Range("hireCost", c.HireCost, 0, Money); Range("level", c.Level, 0, 5); })
            .Add<StrategyDefinition>("strategies", s => { Range("reputationCost", s.ReputationCost, 0, 1000); Effects(s); })
            .Add<FacilityDefinition>("facilities",
                f => { Range("cost", f.Cost, 0, Money); Range("upkeep", f.Upkeep, 0, Money); Pay("yield", f.Yield); Effects(f); })
            .Add<StrayFamily>("strays", CheckStrays, FitStrays)
            .Add<TextDefinition>("texts").Add<DialogueDefinition>("dialogue", CheckDialogue)
            .Add<CampaignRules>("campaign", CheckCampaign, FitCampaign)
            .Add<MissionJson>("missions", CheckMission, (content, m) => FitMission(CareerOf(content), content, m))
            .Add<ScriptDefinition>(ScriptLibrary.Folder, ScriptLibrary.Check, ScriptLibrary.Fit)
            .Decor("bodies", "hints", "crafts", "galaxies")
            .Keep("systems", HomeSystem).Keep("campaign", CareerRules).Keep("missions", "first-hop")
            .Keep("parts", "command-S", "tank-S", "gear-S", "starter-S", "decoupler-S", "adapter-S-M", "tank-M", "heavy-M");
    }

    // ---- worlds ----------------------------------------------------------

    private static void LatitudeAndLongitude(double latitude, double longitude)
    {
        Range("latitude", latitude, -90, 90); Range("longitude", longitude, -360, 360);
    }

    private static void CheckSystem(WorldDefinition world)
    {
        Count("launchSites", world.LaunchSites.Length, 100, 1);
        foreach (var site in world.LaunchSites) LatitudeAndLongitude(site.Latitude, site.Longitude);
        CheckBody(world.Root, "root"); if (world.Place is { } place) Galaxy.CheckPlace(place);
        var errors = StarSystem.Validate(world.Root.ToJsonString()).Issues.Where(i => i.Severity == ValidationSeverity.Error).ToArray();
        if (errors.Length > 0) throw new InvalidDataException(string.Join(" ",
            errors.Take(3).Select(e => $"{e.BodyPath}: {e.Message}.")) + (errors.Length > 3 ? $" And {errors.Length - 3} more like these." : ""));
        var bodies = world.Build().Bodies.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var site in world.LaunchSites)
            Require(bodies.Contains(site.Body), $"Launch site \"{site.Id}\" is on \"{site.Body}\", which is not in this system.");
    }

    /// <summary>The engine accepts any finite number, down to moons that go round a billion times a second.</summary>
    private static void CheckBody(JsonObject body, string path)
    {
        void In(JsonObject? of, string name, double least, double most, string inside = "")
        { if (of?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number) Range($"{path}.{inside}{name}", v.GetValue<double>(), least, most); }
        In(body, "mu", 1e-9, 1e28); In(body, "radius", .1, 1e14); In(body, "physicsAltitude", 0, 1e12); In(body, "seaLevel", -1e9, 1e9);
        In(body, "luminosity", 0, 1e7);
        foreach (string kind in new[] { "orbit", "barycentre" }) if (body[kind] is JsonObject orbit)
        {
            In(orbit, "a", -1e19, 1e19, kind + "."); In(orbit, "e", 0, 1e6, kind + "."); In(orbit, "epoch", -1e13, 1e13, kind + ".");
            foreach (string angle in new[] { "i", "raan", "argPe", "meanAnomalyAtEpoch" }) In(orbit, angle, -1e6, 1e6, kind + ".");
        }
        In(body["rotation"] as JsonObject, "epoch", -1e13, 1e13, "rotation."); In(body["rotation"] as JsonObject, "epochAngle", -1e6, 1e6, "rotation.");
        if (body["rotation"]?["period"] is JsonValue period && period.GetValueKind() == JsonValueKind.Number)
            Range($"{path}.rotation.period", Math.Abs(period.GetValue<double>()), 1, 1e15);
        In(body["atmosphere"] as JsonObject, "scaleHeight", 1, 1e9, "atmosphere."); In(body["atmosphere"] as JsonObject, "topAltitude", 1, 1e10, "atmosphere.");
        In(body["atmosphere"] as JsonObject, "seaLevelDensity", 0, 1e6, "atmosphere.");
        In(body["terrain"] as JsonObject, "amplitude", 0, 1e7, "terrain.");
        double mu = Mass(body); if (body["barycentre"] is JsonObject pair && Read(pair, "a") is > 0 and var apart && mu > 0) Range($"{path}: seconds for one orbit", 2 * Math.PI * Math.Sqrt(apart / mu) * apart, 1, 1e18);
        foreach (var child in (body["children"] as JsonArray ?? []).OfType<JsonObject>())
        {
            string inner = $"{path}.{(string?)(child["name"] as JsonValue) ?? "?"}"; double a = Read(child["orbit"] as JsonObject, "a");
            if (a > 0 && mu > 0) Range($"{inner}: seconds for one orbit", 2 * Math.PI * Math.Sqrt(a / mu) * a, 1, 1e18);
            CheckBody(child, inner);
        }
        // A point between two bodies has the mass of both.
        static double Mass(JsonObject of) => of["barycentre"] is not JsonObject ? Read(of, "mu") : (of["children"] as JsonArray ?? []).OfType<JsonObject>().Take(2).Sum(Mass);
        static double Read(JsonObject? of, string name) => of?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : 0;
    }

    /// <summary>A career that plays here needs its home and its launch site.</summary>
    private static void FitSystem(ContentDatabase content, WorldDefinition world)
    {
        if (world.Place is { } place) Require(content.Find("galaxies", place.Galaxy) is not null, $"unknown galaxy \"{place.Galaxy}\".");
        foreach (var entry in content.Entries("campaign"))
            if (content.Get<CampaignRules>("campaign", entry.Id) is var rules && rules.System == world.Id && WhyNotHome(world, rules) is { } problem)
                throw new InvalidDataException(problem);
    }
    private static string? WhyNotHome(WorldDefinition world, CampaignRules rules) =>
        !world.Build().Bodies.Any(b => b.Name == rules.HomeBody) ? $"The career needs \"{rules.HomeBody}\", which is not in this system."
        : !world.LaunchSites.Any(s => s.Id == rules.HomeSite) ? $"The career needs a launch site \"{rules.HomeSite}\"." : null;

    private static void CheckEvents(WorldEventSet set)
    {
        Count("events", set.Events.Count, 256, 1); Require(set.Events.All(e => e is JsonObject), "\"events\" must be a list of objects."); set.Validate();
    }
    private static void FitEvents(ContentDatabase content, WorldEventSet set)
    {
        string home = set.World ?? HomeSystem; Require(content.Find("systems", home) is not null, $"unknown system \"{home}\".");
        set.Build(content.Get<WorldDefinition>("systems", home).Build());
        // Ids are unique in a world, and sooner or later both sets may be started in the same one.
        var mine = set.Events.Select(e => (string)e!["id"]!).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in content.Entries("events"))
            if (entry.Id != set.Id && content.Get<WorldEventSet>("events", entry.Id) is var other && (other.World ?? home) == home
                && other.Events.OfType<JsonObject>().Select(e => e["id"]?.ToString()).FirstOrDefault(id => id is not null && mine.Contains(id)) is { } twice)
                throw new InvalidDataException($"event \"{twice}\" already exists in \"{entry.Id}\". Every event needs an id of its own.");
    }

    // ---- hangar and career -----------------------------------------------

    private static void CheckPart(PartDefinition part)
    {
        // Whoever reads this is told which part it is anyway.
        try { PartRules.Validate(part); } catch (InvalidDataException ex) when (ex.Message.StartsWith($"Invalid part {part.Id}: ", StringComparison.Ordinal))
        {
            throw new InvalidDataException(ex.Message[$"Invalid part {part.Id}: ".Length..], ex);
        }
    }
    private static void CheckCraft(CraftDesign craft)
    {
        Count("parts", craft.Parts.Count, 500, 1); Count("stages", craft.Stages?.Count ?? 0, 200);
        foreach (var stage in craft.Stages ?? []) Count("stages", stage.Count, 500);
        foreach (var p in craft.Parts) { Range("height", p.Height, -1000, 1000); Range("angle", p.Angle, -1e6, 1e6); Range("symmetry", p.Symmetry, 1, 8); }
    }

    private static void CheckTech(TechDefinition tech)
    {
        Range("cost", tech.Cost, 0, Money); Range("column", tech.Column, -100, 200); Range("row", tech.Row, -100, 200);
        Count("unlocks", tech.Unlocks?.Length ?? 0, 200); Count("requires", tech.Requires?.Length ?? 0, 200);
    }

    private static void CheckExperiment(ExperimentDefinition e)
    {
        Range("baseValue", e.BaseValue, 0, 1e6); Range("repeat", e.Repeat, 0, 1); Range("transmit", e.Transmit, 0, 1);
        foreach (var result in e.Results) Count("results: text", result.Text.Length, 1000, 1);
    }

    private static void CheckStrays(StrayFamily f)
    {
        Count("belts", f.Belts.Length, 20, 1); Count("kinds", f.Kinds.Length, 50, 1); Range("sight", f.Sight, 0, 1e9); Range("pass", f.Pass, 1, 1e9); Range("limit", f.Limit, 1, 2000);
        foreach (var b in f.Belts)
        {
            Range("count", b.Count, 1, 100_000); Range("from", b.From, 1, 1e15); Range("to", b.To, b.From, 1e15); Range("eccentricity", b.Eccentricity, 0, .9); Range("inclination", b.Inclination, 0, 180);
            Range("smallest", b.Smallest, 1, 1e6); Range("largest", b.Largest, b.Smallest, 1e6);
        }
        Range("count", f.Belts.Sum(b => (double)b.Count), 1, 100_000);
        foreach (var k in f.Kinds) { Range("share", k.Share, 1e-6, 1e6); Range("science", k.Science, 0, 1000); Range("tail", k.Tail, 0, 1e12); Require(!string.IsNullOrWhiteSpace(k.Name), "Every kind needs a \"name\"."); }
    }
    private static void FitStrays(ContentDatabase content, StrayFamily f)
    {
        foreach (string e in f.Kinds.Select(k => k.Favours).Append(f.Watch).OfType<string>()) Require(content.Find("science", e) is not null, $"unknown experiment \"{e}\".");
    }

    private static void Effects(IStandingEffects e)
    {
        Range("funds", e.Funds, 0, 100); Range("science", e.Science, 0, 100); Range("reputation", e.Reputation, 0, 100);
        Range("craftCost", e.CraftCost, 0, 100); Range("recovery", e.Recovery, 0, 100); Range("sight", e.Sight, 0, 10);
    }
    private static void Pay(string name, Reward? r)
    {
        if (r is null) return; Range(name + ".funds", r.Funds, -Money, Money); Range(name + ".science", r.Science, -1e9, 1e9);
        Range(name + ".reputation", r.Reputation, -1e6, 1e6);
    }

    private static void CheckDialogue(DialogueDefinition d)
    {
        if (CampaignContent.WhyNot(d) is { } problem) throw new InvalidDataException(problem);
        Count("say", d.Say?.Length ?? 0, 1000); Count("exchange", d.Exchange?.Length ?? 0, 200);
        Range("priority", d.Priority, 0, 9); Range("cooldown", d.Cooldown, 0, 1e9); Range("chance", d.Chance, 0, 1);
    }

    private static void CheckCampaign(CampaignRules r)
    {
        // Days of zero length would come round for ever.
        Range("monthDays", r.MonthDays, 1, Days); Range("contractRefreshDays", r.ContractRefreshDays, 1, Days); Range("yearMonths", r.YearMonths, 1, 1000);
        Range("grantMonths", r.GrantMonths, 0, 1e6);
        Range("maxContracts", r.MaxContracts, 0, 50); Range("maxStrategies", r.MaxStrategies, 1, 100);
        Range("startFunds", r.StartFunds, 0, Money); Range("startScience", r.StartScience, 0, Money); Range("startReputation", r.StartReputation, 0, 1000);
        Range("grantBase", r.GrantBase, 0, Money); Range("grantPerReputation", r.GrantPerReputation, 0, 1e9); Range("quietGrant", r.QuietGrant, 0, 10);
        Range("carryOver", r.CarryOver, 0, double.PositiveInfinity); Range("reclaim", r.Reclaim, 0, 1);
        Range("reliefBelow", r.ReliefBelow, 0, Money); Range("reliefTo", r.ReliefTo, 0, Money); Range("reliefReputation", r.ReliefReputation, 0, 1000);
        Range("abandonReputation", r.AbandonReputation, 0, 1000);
        Range("crewSurvivalSpeed", r.CrewSurvivalSpeed, 0, 1e6); Range("injuryDays", r.InjuryDays, 0, Days);
        Range("recoveryNear", r.RecoveryNear, 0, 10); Range("recoveryFar", r.RecoveryFar, 0, 10); Range("damagedRecovery", r.DamagedRecovery, 0, 10);
        Range("wreckScience", r.WreckScience, 0, 1e6); Range("wreckRepeat", r.WreckRepeat, 0, 1);
        foreach (var (body, k) in r.BodyScience) Range("bodyScience." + body, k, 0, 1e6);
        foreach (var (size, seats) in r.CrewSeats) Range("crewSeats." + size, seats, 0, 1000);
        Range("pricing.perFuelKg", r.Pricing.PerFuelKg, 0, 1e9); Range("pricing.fixed", r.Pricing.Fixed, 0, 1e9);
        foreach (var (kind, price) in r.Pricing.PerDryKg) Range("pricing.perDryKg." + kind, price, 0, 1e9);
    }
    private static void FitCampaign(ContentDatabase content, CampaignRules rules)
    {
        Require(content.Find("systems", rules.System) is not null, $"unknown system \"{rules.System}\".");
        if (WhyNotHome(content.Get<WorldDefinition>("systems", rules.System), rules) is { } problem) throw new InvalidDataException(problem);
        Require(content.Find("missions", rules.StartMission) is not null, $"unknown mission \"{rules.StartMission}\".");
    }

    private static void CheckMission(MissionJson m)
    {
        Range("act", m.Act, 0, 1000); Range("deadlineDays", m.DeadlineDays, 0, Days); Range("offerDays", m.OfferDays, 0, Days);
        Range("opensDays", m.OpensDays, 0, Days); Range("weight", m.Weight, 0, 1e6); Range("cost", m.Cost, 0, Money);
        Pay("advance", m.Advance); Pay("reward", m.Reward); Pay("penalty", m.Penalty); foreach (var bonus in m.Bonus ?? []) Pay("bonus.reward", bonus.Reward);
        Count("objectives", m.Objectives?.Length ?? 0, 100); Count("bonus", m.Bonus?.Length ?? 0, 100); Count("fail", m.Fail?.Length ?? 0, 100);
        Count("choices", m.Choices?.Length ?? 0, 20);
        Count("variants", m.Variants?.Length ?? 0, 20);
        foreach (var v in m.Variants ?? [])
        {
            Range("variants.deadlineDays", v.DeadlineDays ?? 0, 0, Days); Range("variants.opensDays", v.OpensDays ?? 0, 0, Days);
            Range("variants.cost", v.Cost ?? 0, 0, Money); Pay("variants.advance", v.Advance); Pay("variants.reward", v.Reward);
        }
        foreach (var actions in m.ActionLists)
        {
            Count("actions", actions.Length, 100);
            foreach (var a in actions)
                if (Campaign.ProblemWith(a) is { } problem) throw new InvalidDataException(problem);
                else if (a.Type == "advanceDays") Range("advanceDays: amount", a.Amount, 0, 4000);
                else if (a.Type == "setAct") Range("setAct: amount", a.Amount, 0, 1000);
                else if (a.Type == "markDate") Range("markDate: amount", a.Amount, -Days, Days);
                else Range(a.Type + ": amount", a.Amount, -Money, Money);
        }
        if (m.Vary is null) return;
        Count("vary", m.Vary.Count, 100);
        foreach (var (name, node) in m.Vary)
        {
            if (node is JsonArray options)
            {
                Count("vary." + name, options.Count, 1000, 1);
                foreach (var o in options.OfType<JsonObject>()) { ContractPay(o, name); _ = o["when"]?.Deserialize<Condition>(GameJson.Options); }
                continue;
            }
            Require(node is JsonObject, $"\"vary.{name}\" must be a list of options or a range with min, max and step."); var range = (JsonObject)node!;
            double Number(string key, double? otherwise) => range[key] switch
            {
                null => otherwise ?? throw new InvalidDataException($"\"vary.{name}.{key}\" is missing."),
                JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.GetValue<double>(),
                _ => throw new InvalidDataException($"\"vary.{name}.{key}\" should be a number.")
            };
            double min = Number("min", null), max = Number("max", null), step = Number("step", 1);
            Require(max >= min, $"\"vary.{name}\": \"min\" is larger than \"max\".");
            Require(step > 0 && (max - min) / step <= 1e6, $"\"vary.{name}.step\" must be above zero, and leave at most a million values.");
            ContractPay(range, name);
        }
        static void ContractPay(JsonObject o, string name)
        {
            foreach (string pay in new[] { "funds", "science", "reputation" })
                if (o[pay] is { } v)
                {
                    Require(v is JsonValue n && n.GetValueKind() == JsonValueKind.Number, $"\"vary.{name}.{pay}\" should be a number.");
                    Range($"vary.{name}.{pay}", v.GetValue<double>(), -Money, Money);
                }
        }
    }
    private static void FitMission(CampaignContent career, ContentDatabase content, MissionJson m)
    { if (m.Vary is null) Mission.Compile(content.Find("missions", m.Id)!.Json, career); else career.Sample(m); }
}
