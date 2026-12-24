using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Game.Core.Content;
using Game.Core.Scripts;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Core.Campaigns;

/// <summary>
/// Checks that everything content refers to exists: bodies, parts, speakers, tech,
/// missions, events, experiments. Loading already reports broken files; this finds
/// the ones that are well formed and wrong.
/// </summary>
public static class ContentValidation
{
    /// <summary>All problems found, in pack and path order. Empty means the content is sound.</summary>
    public static IReadOnlyList<ContentIssue> Run(ContentDatabase content, string rulesId = "meridian")
    {
        CampaignContent campaign;
        try { campaign = new(content, rulesId); }
        catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException) { return [.. content.Issues, new(ContentDatabase.CorePackId, "campaign/" + rulesId, ex.Message)]; }
        var check = new Checker(content, campaign); check.All();
        return content.Issues.Concat(check.Found).Distinct().OrderBy(i => i.PackId, StringComparer.Ordinal).ThenBy(i => i.Path, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Files of mods that the game never looks at, usually because of a misspelt folder.</summary>
    /// <param name="categories">Every kind of content there is.</param>
    public static IReadOnlyList<ContentIssue> Strays(ContentDatabase content, IReadOnlyCollection<string> categories)
    {
        var found = new List<ContentIssue>();
        foreach (var pack in content.Packs.Skip(1))
        {
            var said = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in pack.Files.Names)
            {
                string[] at = name.Split('/'); if (at.Length == 1) continue; bool sound = at is [PackFiles.Assets, "sounds", _];
                string? why = at[0] != PackFiles.Assets ? !at[^1].EndsWith(".json", StringComparison.Ordinal)
                    || categories.Contains(at[0]) ? null : $"\"{at[0]}\" is not a kind of content the game knows{Fields.Guess(at[0], categories)}."
                    : at[1] == "fonts" ? pack.Manifest.Id == ContentDatabase.CorePackId ? null : "This file is not used: the game only takes its own fonts, because a damaged one could do harm."
                    : at[1] != "sounds" || at.Length == 2 ? "This file is not used: only assets/sounds is used so far."
                    : at[1] == "sounds" && !(sound && at[2].EndsWith(".wav", StringComparison.Ordinal))
                    ? "This file is not used. Only .wav files right inside assets/sounds are, each named after the sound it replaces." : null;
                // Once for a folder is enough.
                if (why is not null && said.Add(at[0] == PackFiles.Assets && at.Length > 2 && !sound ? at[0] + "/" + at[1] : sound ? name : at[0]))
                    found.Add(new(pack.Manifest.Id, pack.Files.Find(name)!, why));
            }
        }
        return found;
    }

    private sealed class Checker(ContentDatabase content, CampaignContent campaign)
    {
        internal readonly List<ContentIssue> Found = [];
        private readonly HashSet<string> _missionIds = content.Entries("missions").Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        private readonly HashSet<string> _setFlags = new(StringComparer.Ordinal);
        private HashSet<string> _scripted = [];
        private readonly HashSet<string> _dates = new(StringComparer.Ordinal);
        private readonly HashSet<string> _eventBodies = new(StringComparer.OrdinalIgnoreCase), _events = new(StringComparer.Ordinal);
        private static readonly HashSet<string> Statistics = new(StringComparer.Ordinal)
        { "flights", "fundsEarned", "fundsSpent", "scienceEarned", "missionsCompleted", "contractsCompleted", "missionsFailed", "bonusesMet", "reliefs", "crewLost", "vesselsLost",
          "recoveries", "landings", "maxAltitude", "maxSpeed", "flightSeconds", "experiments", "straysFound", "straysPassed" };
        private static readonly HashSet<string> Outcomes = Enum.GetNames<FlightOutcome>().Select(n => char.ToLowerInvariant(n[0]) + n[1..]).ToHashSet(StringComparer.Ordinal);

        private void Report(string category, string id, string message)
        { var entry = content.Find(category, id); Found.Add(new(entry?.PackId ?? "", entry?.SourcePath ?? category, $"{id}: {message}")); }
        private static string Missing(string kind, string id, IEnumerable<string> known) => $"unknown {kind} \"{id}\"{Fields.Guess(id, known)}.";

        internal void All()
        {
            foreach (var set in content.All<WorldEventSet>("events")) { CollectNames(JsonSerializer.SerializeToElement(set.Events)); foreach (var e in set.Events) if ((string?)e?["id"] is { } name) _events.Add(name); }
            foreach (string e in _events) _setFlags.Add("seen." + e); var notes = ScriptLibrary.Notes(content); _setFlags.UnionWith(notes.Names); _scripted = notes.Beginnings;
            foreach (var action in campaign.Missions.Values.Select(m => m.Json).Concat(campaign.Templates.Values).SelectMany(Actions)) if (action.Type == "setFlag") _setFlags.Add(action.Name!); else if (action.Type == "markDate") _dates.Add(action.Id!);
            foreach (var way in campaign.Rules.Crossings ?? []) if (way.Flag is { } raised) _setFlags.Add(raised);
            CheckEvents(); CheckMissions(); CheckTech(); CheckDialogue(); CheckTexts(); CheckOthers();
        }

        private static IEnumerable<CampaignAction> Actions(MissionJson m) => m.ActionLists.SelectMany(a => a);
        /// <summary>Bodies that events create are legitimate places to send a mission.</summary>
        private void CollectNames(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) CollectNames(item);
            if (node.ValueKind != JsonValueKind.Object) return;
            if (node.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) _eventBodies.Add(name.GetString()!);
            foreach (var property in node.EnumerateObject()) CollectNames(property.Value);
        }
        /// <summary>Ground and places may describe any installed system, not only the one the career is set in.</summary>
        private bool MappedBody(string name) => KnownBody(name) || content.All<WorldDefinition>("systems").Any(s => Names(s.Root).Contains(name, StringComparer.OrdinalIgnoreCase));
        private static IEnumerable<string> Names(JsonObject body) => (body["children"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(Names).Prepend((string?)body["name"] ?? "");
        private readonly string[] _systems = [.. content.All<WorldDefinition>("systems").Select(s => s.Id)];
        /// <summary>A world of another system, with that system in front.</summary>
        private bool IsElsewhere(string name) => name.Split(':', 2) is [var system, var body] && _systems.Contains(system) && Names(content.Get<WorldDefinition>("systems", system).Root).Contains(body, StringComparer.OrdinalIgnoreCase);
        private bool KnownBody(string name) => campaign.HasBody(name) || _eventBodies.Contains(name);

        private void CheckEvents()
        {
            foreach (var (part, experiment) in campaign.Parts.Instruments) if (!campaign.Experiments.ContainsKey(experiment)) Report("parts", part, Missing("experiment", experiment, campaign.Experiments.Keys));
            foreach (var body in campaign.World.Build().Bodies)
                try { Biomes.On(content, body); } catch (InvalidDataException ex) { Report("ground", BodyInfo.IdOf(body.Name), ex.Message); }
            foreach (var set in content.All<WorldEventSet>("events"))
                try { set.Validate(); set.Build((set.World is null ? campaign.World : content.Get<WorldDefinition>("systems", set.World)).Build()); }
                catch (Exception ex) when (ex is InvalidDataException or KeyNotFoundException or JsonException or ArgumentException) { Report("events", set.Id, ex.Message); }
        }

        private void CheckMissions()
        {
            foreach (var (id, mission) in campaign.Missions.Select(m => (m.Key, m.Value)).Concat(campaign.Templates.Values.SelectMany(Samples)))
            {
                Speaker("missions", id, mission.Giver); When("missions", id, mission.Requires); When("missions", id, mission.Json.CompleteWhen);
                foreach (var variant in mission.Json.Variants ?? []) When("missions", id, variant.When);
                if (mission.Json.Clock is { } clock) Events("missions", id, clock);
                if (mission.Place is { } place && !_systems.Contains(place)) { Report("missions", id, Missing("system", place, _systems)); continue; }
                foreach (string body in mission.Everything.SelectMany(o => o.Bodies).Distinct(StringComparer.OrdinalIgnoreCase).Where(b => mission.Place is { } there ? !IsElsewhere($"{there}:{b}") : !KnownBody(b)))
                    Report("missions", id, $"unknown body \"{body}\"{(mission.Bodies.Contains(body, StringComparer.OrdinalIgnoreCase) ? "; the mission will not be offered" : "")}.");
                foreach (var action in Actions(mission.Json)) Check("missions", id, action);
                foreach (var choice in mission.Choices)
                {
                    When("missions", id, choice.When); Speaker("missions", id, choice.Speaker);
                    if (string.IsNullOrWhiteSpace(choice.Result)) Report("missions", id, $"choice \"{choice.Id}\" has no \"result\": the player would get no answer.");
                }
                foreach (var o in mission.Everything.SelectMany(Deep))
                {
                    if (o is CarryObjective c && !campaign.Parts.AnyMatch(c.Part)) Report("missions", id, $"no part matches the one to be carried in \"{o.Text}\".");
                    if (o is WitnessObjective { EventSet: { } set }) Events("missions", id, set);
                    if (o is WitnessObjective { Event: { } happening } && !_events.Contains(happening)) Report("missions", id, Missing("event", happening, _events));
                    if (o is ScienceObjective { Experiment: { } e, Situation: { } s } && campaign.Experiments[e].Situations is { } places && !places.Contains(s)) Report("missions", id, $"\"{e}\" cannot be run in the situation \"{s}\".");
                }
            }
        }
        private static IEnumerable<Objective> Deep(Objective o) => o switch
        { TogetherObjective t => t.Parts.SelectMany(Deep).Prepend(o), HoldObjective h => Deep(h.Condition).Prepend(o), NotObjective n => Deep(n.Condition).Prepend(o), NeverObjective n => Deep(n.Condition).Prepend(o), _ => [o] };

        /// <summary>A template is checked through many deals, so that every option gets a turn.</summary>
        private IEnumerable<(string, Mission)> Samples(MissionJson template)
        {
            var state = new CampaignState { Random = 7, Act = 9, Reputation = 1000 }; var bad = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in _missionIds) state.Completed[id] = new(0, "", Reward.None, 0, 1);
            var result = new List<(string, Mission)>();
            for (int i = 0; i < 24; i++)
                try { result.Add((template.Id, campaign.Expand(ContractTemplates.Deal(template, template.Id, state, 0)))); }
                catch (InvalidDataException ex) { if (bad.Add(ex.Message)) Report("missions", template.Id, ex.Message); }
            return result;
        }

        private void Check(string category, string id, CampaignAction a)
        {
            When(category, id, a.When);
            switch (a.Type)
            {
                case "openFacility" or "closeFacility" when !campaign.Facilities.ContainsKey(a.Id!): Report(category, id, Missing("facility", a.Id!, campaign.Facilities.Keys)); break;
                case "startEvents" or "startEventsNow": Events(category, id, a.Id!); break;
                case "unlockTech" when !campaign.Tech.ContainsKey(a.Id!): Report(category, id, Missing("tech", a.Id!, campaign.Tech.Keys)); break;
                case "say" when campaign.Dialogue.All(d => d.Id != a.Id): Report(category, id, Missing("dialogue", a.Id!, campaign.Dialogue.Select(d => d.Id))); break;
                case "joinCrew" when !campaign.Crew.ContainsKey(a.Id!): Report(category, id, Missing("crew member", a.Id!, campaign.Crew.Keys)); break;
                case "bringHome" when !KnownBody(a.Id!): Report(category, id, $"unknown body \"{a.Id}\"."); break;
                case "unlockMission" or "completeMission" or "cancelMission": MissionRef(category, id, a.Id!); break;
            }
        }
        private void Events(string category, string id, string set)
        { if (content.Find("events", set) is null) Report(category, id, Missing("event set", set, content.Entries("events").Select(e => e.Id))); }
        private void MissionRef(string category, string id, string mission) { if (!_missionIds.Contains(mission)) Report(category, id, Missing("mission", mission, _missionIds)); }
        private void Speaker(string category, string id, string? speaker)
        { if (speaker is not null && !campaign.Characters.ContainsKey(speaker)) Report(category, id, Missing("speaker", speaker, campaign.Characters.Keys)); }

        private void When(string category, string id, Condition? when, string? trigger = null)
        {
            if (when is null) return;
            foreach (string m in (when.Missions ?? []).Concat(when.NotMissions ?? []).Concat(when.Active ?? [])) MissionRef(category, id, m);
            foreach (string t in when.Tech ?? []) if (!campaign.Tech.ContainsKey(t)) Report(category, id, Missing("tech", t, campaign.Tech.Keys));
            foreach (string f in when.Facilities ?? []) if (!campaign.Facilities.ContainsKey(f)) Report(category, id, Missing("facility", f, campaign.Facilities.Keys));
            foreach (string b in when.Visited ?? []) if (!KnownBody(b) && !IsElsewhere(b)) Report(category, id, $"unknown body \"{b}\".");
            foreach (string q in (when.Min?.Keys ?? Enumerable.Empty<string>()).Concat(when.Max?.Keys ?? Enumerable.Empty<string>()))
                if (q.StartsWith(Condition.Until, StringComparison.Ordinal)) { if (!_dates.Contains(q[Condition.Until.Length..])) Report(category, id, Missing("date", q[Condition.Until.Length..], _dates)); }
                else if (!Condition.Quantities.Contains(q) && !Statistics.Contains(q)) Report(category, id, Missing("quantity", q, Condition.Quantities.Concat(Statistics)));
            foreach (string f in when.Flags?.Keys ?? Enumerable.Empty<string>())
                if (!_setFlags.Contains(f) && f != "stranded" && !((f.StartsWith("lost.", StringComparison.Ordinal) || f.StartsWith("found.", StringComparison.Ordinal) || f.StartsWith("remade.", StringComparison.Ordinal)) && KnownBody(f[(f.IndexOf('.') + 1)..])) && !_scripted.Any(s => f.StartsWith(s, StringComparison.Ordinal))) Report(category, id, $"flag \"{f}\" is never set{Fields.Guess(f, _setFlags)}.");
            if (when.Place is { } place && !_systems.Contains(place)) Report(category, id, Missing("system", place, _systems));
            if (when.Aboard is { } person && !campaign.Crew.ContainsKey(person)) Report(category, id, Missing("crew member", person, campaign.Crew.Keys));
            if (when.Subject is not { } subject || trigger is null) return;
            IEnumerable<string>? known = trigger switch
            {
                "missionAccepted" or "missionCompleted" or "missionFailed" or "missionAbandoned" or "objectiveMet" or "objectiveFailed" or "objectivesComplete" => _missionIds,
                "techUnlocked" => campaign.Tech.Keys, "crewHired" or "crewLost" or "crewInjured" or "crewReturned" or "crewPromoted" => campaign.Crew.Keys, "strategyAdopted" => campaign.Strategies.Keys,
                "facilityOpened" or "facilityClosed" or "facilityDark" => campaign.Facilities.Keys,
                "choiceMade" => campaign.Missions.Values.SelectMany(m => m.Choices).Select(c => c.Id), "flightEnded" => Outcomes, "science" => campaign.Experiments.Keys, "worldEvent" => _events, _ => null,
            };
            if (known is not null && !known.Contains(subject)) Report(category, id, Missing("subject", subject, known));
            if (trigger is "enteredBody" or "impact" or "bodyLost" or "worldsCollided" or "orbit" or "landed" && !(when.Place is { } there ? IsElsewhere($"{there}:{subject}") : KnownBody(subject))) Report(category, id, $"unknown body \"{subject}\".");
        }

        private void CheckTech()
        {
            foreach (var tech in campaign.Tech.Values)
            {
                foreach (string r in tech.Requires ?? []) if (!campaign.Tech.ContainsKey(r)) Report("tech", tech.Id, Missing("tech", r, campaign.Tech.Keys));
                if (tech.Cost < 0) Report("tech", tech.Id, "\"cost\" is negative.");
                foreach (var s in tech.Unlocks ?? []) if (!campaign.Parts.AnyMatch(s)) Report("tech", tech.Id, $"no part matches {JsonSerializer.Serialize(s.Is)}.");
                var seen = new HashSet<string>(StringComparer.Ordinal); var open = new Stack<string>(tech.Requires ?? []);
                while (open.TryPop(out var id)) { if (id == tech.Id) { Report("tech", tech.Id, "requires itself, directly or in a circle."); break; } if (seen.Add(id) && campaign.Tech.TryGetValue(id, out var next)) foreach (string r in next.Requires ?? []) open.Push(r); }
            }
        }

        private void CheckDialogue()
        {
            foreach (var d in campaign.Dialogue)
            {
                if (d.Speaker is not null) Speaker("dialogue", d.Id, d.Speaker);
                foreach (var line in d.Exchange ?? []) Speaker("dialogue", d.Id, line.Speaker);
                When("dialogue", d.Id, d.When, d.On);
                foreach (string text in (d.Say ?? []).Concat((d.Exchange ?? []).Select(l => l.Text))) Placeholders("dialogue", d.Id, text);
            }
        }
        private void CheckTexts()
        {
            foreach (var text in campaign.Texts.Values)
                foreach (var p in text.All) { Speaker("texts", text.Id, p.Speaker); When("texts", text.Id, p.When); if (text.Id != "epitaphs") Placeholders("texts", text.Id, p.Text); }
        }
        private void Placeholders(string category, string id, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) { Report(category, id, "has an empty line."); return; }
            try { ContractTemplates.Replace(text, key => key is "lost" or "vessel" or "days" or "years" or "stray" or "strayAbout" or "straySize" or "strayCost" || key.StartsWith("flag.", StringComparison.Ordinal)
                || key.StartsWith(Condition.Until, StringComparison.Ordinal) && _dates.Contains(key[Condition.Until.Length..]) || Statistics.Contains(key) ? "" : null); }
            catch (InvalidDataException ex) { Report(category, id, ex.Message); }
        }

        private void CheckOthers()
        {
            foreach (var e in campaign.Experiments.Values)
            {
                if (e.Instrument is { } i && !campaign.Parts.AnyMatch(i)) Report("science", e.Id, "no part matches \"instrument\"; the requirement is ignored.");
                foreach (string s in (e.Situations ?? []).Concat(e.Results.Select(r => r.Situation).OfType<string>())) if (!Situations.All.Contains(s)) Report("science", e.Id, Missing("situation", s, Situations.All));
                foreach (string b in e.Results.Select(r => r.Body).OfType<string>()) if (!MappedBody(b)) Report("science", e.Id, $"unknown body \"{b}\".");
            }
            foreach (var set in content.All<BiomeSet>("ground")) if (!MappedBody(set.Body)) Report("ground", set.Id, $"unknown body \"{set.Body}\".");
            foreach (var place in content.All<Game.Core.World.Place>("places")) if (!MappedBody(place.Body)) Report("places", place.Id, $"unknown body \"{place.Body}\".");
            foreach (var way in campaign.Rules.Crossings ?? [])
            {
                When("campaign", campaign.Rules.Id, way.When); if (!_systems.Contains(way.To)) { Report("campaign", campaign.Rules.Id, Missing("system", way.To, _systems)); continue; }
                foreach (string b in (string[])[way.Catch, way.Goal]) if (!IsElsewhere($"{way.To}:{b}")) Report("campaign", campaign.Rules.Id, $"unknown body \"{b}\" in {way.To}.");
                if (way.By is { } by && !KnownBody(by)) Report("campaign", campaign.Rules.Id, $"unknown body \"{by}\".");
                if (!(way.Least >= 0 && way.Most > way.Least && way.Within is > 0 and <= 180 && way.Distance > 0)) Report("campaign", campaign.Rules.Id, $"nothing can leave for {way.To}: least must be below most, within above 0 degrees and distance above 0.");
            }
            foreach (var c in campaign.Crew.Values) { Speaker("crew", c.Id, c.Character); When("crew", c.Id, c.When); }
            foreach (var f in campaign.Facilities.Values) { Speaker("facilities", f.Id, f.Speaker); When("facilities", f.Id, f.When); if (f.Body is { } b && !KnownBody(b)) Report("facilities", f.Id, $"unknown body \"{b}\"."); }
            foreach (var s in campaign.Strategies.Values) { Speaker("strategies", s.Id, s.Speaker); When("strategies", s.Id, s.When); }
            if (!_missionIds.Contains(campaign.Rules.StartMission)) Found.Add(new(ContentDatabase.CorePackId, "campaign", Missing("mission", campaign.Rules.StartMission, _missionIds)));
        }
    }
}
