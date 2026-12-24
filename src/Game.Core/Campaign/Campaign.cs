using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;

namespace Game.Core.Campaigns;

/// <remarks>ComesPast: another craft of ours, the subject, is about to be nearest to the world the flown one is at. The amount is the time left, seconds.</remarks>
public enum NoticeKind { Funds, Science, Reputation, Tech, MissionAccepted, MissionCompleted, MissionFailed, ObjectiveMet, Crew, Act, Events, StrayFound, StrayPassed, ComesPast }

/// <summary>Something worth a toast. <paramref name="Subject"/> is the id it concerns.</summary>
public sealed record CampaignNotice(NoticeKind Kind, string Text, double Amount = 0, string Subject = "");

/// <param name="Craft">What it leads to, by name.</param>
/// <param name="Mission">What that craft would be good for.</param>
public sealed record DrawingAdvice(TechDefinition Tech, string Craft, Mission Mission);

public enum TechStatus { Locked, Affordable, TooExpensive, Unlocked }

/// <summary>
/// A running career: <see cref="CampaignState"/> plus the content that gives it
/// meaning. Headless and deterministic. It watches a <see cref="FlightSession"/>
/// through its public telemetry and events and never changes it.
/// </summary>
/// <remarks>
/// Between flights: <see cref="AvailableMissions"/>, <see cref="Accept"/>, <see cref="Unlock"/>, <see cref="Hire"/>,
/// <see cref="AdvanceTime"/>. To fly: <see cref="PlanFlight"/>, <see cref="BeginFlight"/>, then <see cref="Observe"/>
/// after every session tick, then <see cref="EndFlight"/>. Speech is collected with <see cref="TakeLines"/>.
/// </remarks>
public sealed partial class Campaign
{
    private readonly Dictionary<string, Mission> _contracts = new(StringComparer.Ordinal);
    private IReadOnlyList<Mission>? _available;
    private int _settling, _consequences;

    public CampaignContent Content { get; }
    public CampaignState State { get; }
    public event Action<CampaignNotice>? Noticed;

    private Campaign(CampaignContent content, CampaignState state) { Content = content; State = state; }

    // ---- lifetime -------------------------------------------------------

    public static Campaign New(ContentDatabase database, ulong seed = 1, string rulesId = "meridian")
    {
        var content = new CampaignContent(database, rulesId); var rules = content.Rules;
        var campaign = new Campaign(content, new()
        {
            RulesId = rules.Id, Seed = seed, Random = seed, Funds = rules.StartFunds, Science = rules.StartScience, Reputation = rules.StartReputation,
            NextGrantAt = rules.MonthDays * Units.DaySeconds, NextContractsAt = 0,
        });
        foreach (var tech in content.Tech.Values.Where(t => t.Cost <= 0 && t.Requires is not { Length: > 0 })) campaign.State.Tech.Add(tech.Id);
        foreach (var person in content.Crew.Values.Where(c => c.OnStaff)) campaign.Join(person);
        campaign.Trigger("campaignStarted", TriggerContext.About(rules.Id));
        campaign.Settle();
        return campaign;
    }

    /// <summary>Saves the career, and the flight in progress when there is one.</summary>
    public string Save(FlightSession? session = null)
    {
        State.Session = State.Flight is null ? null : (session ?? _session)?.Save();
        return State.ToJson();
    }

    /// <summary>Restores a career. <paramref name="session"/> is the flight that was in progress, if any.</summary>
    public static Campaign Load(ContentDatabase database, string json, out FlightSession? session)
    {
        var state = CampaignState.FromJson(json);
        var campaign = new Campaign(new(database, state.RulesId), state);
        campaign.TakeOut();
        session = null;
        if (state is { Flight.Place: { } place, Session: { } away } && !campaign.CanVisit(place)) campaign.PutAside(away);
        if (state.Flight is not null && state.Session is not null) { session = FlightSession.Load(database, state.Session); campaign.Attach(session); }
        return campaign;
    }

    /// <summary>Puts away the work whose mod is gone, and takes out again what has its mod back.</summary>
    private void TakeOut()
    {
        foreach (var (id, kept) in State.Shelf.ToArray())
        {
            double away = Math.Max(0, State.TimeSeconds - kept.Since); if (State.Active.ContainsKey(id) || State.Contracts.ContainsKey(id)) continue;
            if (kept.Offer is null ? Find(id) is null : !CanExpand(kept.Offer)) continue;
            State.Shelf.Remove(id); if (kept.Offer is { } offer) State.Contracts[id] = offer with { ExpiresAt = offer.ExpiresAt + away };
            // What counts from something in the world counts on, and that may have begun in the meantime.
            if (kept.Mission is { } mission) State.Active[id] = mission with { DeadlineAt = Find(id) is { IsDated: true } dated ? DueAt(dated) : mission.DeadlineAt + away };
        }
        foreach (var offer in State.Contracts.Values.ToArray()) if (!CanExpand(offer)) { State.Contracts.Remove(offer.Id); State.Active.Remove(offer.Id, out var taken); State.Shelf[offer.Id] = new(State.TimeSeconds, taken, offer); }
        foreach (string id in State.Active.Keys.Where(id => Find(id) is null).ToArray()) { State.Active.Remove(id, out var mission); State.Shelf[id] = new(State.TimeSeconds, mission, null); }
        bool CanExpand(ContractOffer offer) { try { _contracts[offer.Id] = Content.Expand(offer); return true; } catch (Exception ex) when (ex is not OutOfMemoryException) { return false; } }
    }

    // ---- missions -------------------------------------------------------

    public Mission? Find(string id) => Content.Missions.GetValueOrDefault(id)?.For(State) ?? _contracts.GetValueOrDefault(id);

    /// <summary>Missions that can be accepted now: story first, then programme work, then contracts.</summary>
    public IReadOnlyList<Mission> AvailableMissions => _available ??= Content.Missions.Values.Select(m => m.For(State)).Where(IsOpen).Concat(_contracts.Values.Where(c => !State.Active.ContainsKey(c.Id)))
        .OrderBy(m => m.Kind).ThenBy(m => m.Act).ThenBy(m => m.Order).ThenBy(m => m.Id, StringComparer.Ordinal).ToArray();

    /// <summary>What there is to do in the system the flight in progress is in, or at home when nobody is flying.</summary>
    public IReadOnlyList<Mission> ActiveMissions => State.Active.Keys.Select(Find).OfType<Mission>().Where(IsHere).OrderBy(m => m.Kind).ThenBy(m => m.Order).ToArray();

    private bool IsOpen(Mission m) => IsHere(m) && InSeason(m) && !State.Active.ContainsKey(m.Id) && !State.Closed.Contains(m.Id) && (m.Repeatable || !State.Completed.ContainsKey(m.Id))
        && InReach(m) && (State.Opened.Contains(m.Id) || !m.Json.Hidden && m.Act <= State.Act && (m.Requires?.Holds(State, TriggerContext.About("")) ?? true));

    /// <summary>When day 0 of a dated mission was; null while its events have not begun, or if it has none.</summary>
    private double? DayZero(Mission m)
    { if (m.Json.Clock is { } clock) foreach (var e in State.Events) if (e.Id == clock) return e.StartedAt; return null; }
    private double? OpensAt(Mission m) => DayZero(m) + m.Json.OpensDays * Units.DaySeconds;
    private double? DueAt(Mission m) => m.DeadlineDays > 0 ? DayZero(m) + m.DeadlineDays * Units.DaySeconds : null;
    /// <summary>When this has to be done by, whether it has been taken on yet or not; null if nobody is counting.</summary>
    public double? DueDate(Mission m) => State.Active.TryGetValue(m.Id, out var active) ? active.DeadlineAt : DueAt(m);
    private bool InSeason(Mission m) => m.Json.Clock is null || (OpensAt(m) <= State.TimeSeconds || OpensAt(m) is null && m.Json.OpensDays <= 0) && !(DueAt(m) <= State.TimeSeconds);

    private bool InReach(Mission m) => m.Place is { } place ? CanVisit(place) : m.Bodies.All(Reachable);
    private bool Reachable(string body) => (Content.HasBody(body) || Known("found.", body)) && !Known("lost.", body);
    private bool Known(string prefix, string body) => State.Flags.Keys.Any(k => k.Length == prefix.Length + body.Length && k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(body, StringComparison.OrdinalIgnoreCase));
    /// <summary>Notes bodies that events have added to the system, so that missions can be flown to them.</summary>
    private void Find(IEnumerable<string> bodies)
    { foreach (string b in bodies) if (!Content.HasBody(b) && State.Flags.TryAdd("found." + b, "true")) Changed(); }

    /// <summary>Whether a mission is on offer and its <see cref="Mission.Cost"/> can be met.</summary>
    public bool CanAccept(string id) => AvailableMissions.FirstOrDefault(m => m.Id == id) is { } m && State.Funds >= m.Cost;

    public void Accept(string id)
    {
        var mission = AvailableMissions.FirstOrDefault(m => m.Id == id) ?? throw new InvalidOperationException($"Mission \"{id}\" is not on offer.");
        if (State.Funds < mission.Cost) throw new InvalidOperationException($"{mission.Title} costs {Units.Count(mission.Cost)} {Content.Rules.Currency.Name}; the account holds {Units.Count(Math.Floor(State.Funds))}.");
        State.Active[id] = new(id, State.TimeSeconds, mission.Json.Clock is not null ? DueAt(mission) : mission.DeadlineDays > 0 ? State.TimeSeconds + mission.DeadlineDays * Units.DaySeconds : null);
        Spend(mission.Cost);
        if (State.Flight is { } flight && mission.Root is not null) AttemptFor(mission, flight.Vessel);
        Pay(mission.Advance); Changed();
        Notice(new(NoticeKind.MissionAccepted, mission.Title, mission.Advance.Funds, id));
        Run(mission.Json.OnAccept);
        Trigger("missionAccepted", TriggerContext.About(mission));
        Settle();
    }

    /// <summary>Whether a mission can be handed back: its advance has to be returned in full, and what we paid for ourselves is ours to finish.</summary>
    public bool CanAbandon(string id) => State.Active.ContainsKey(id) && Find(id) is { Cost: <= 0 } mission && (mission.Kind == MissionKind.Contract || State.Funds >= mission.Advance.Funds);

    /// <summary>Hands a mission back: the advance is returned and contracts cost some goodwill.</summary>
    public void Abandon(string id)
    {
        if (!State.Active.ContainsKey(id) || Find(id) is not { } mission) throw new InvalidOperationException($"Mission \"{id}\" is not active.");
        if (mission.Cost > 0) throw new InvalidOperationException("The money for this one is already spent.");
        if (!CanAbandon(id)) throw new InvalidOperationException($"The advance of {Units.Count(mission.Advance.Funds)} {Content.Rules.Currency.Name} has to go back first.");
        State.Active.Remove(id);
        Take(mission.Advance.Funds);
        if (mission.Kind == MissionKind.Contract) { AddReputation(-Content.Rules.AbandonReputation); Drop(id); }
        Changed(); Trigger("missionAbandoned", TriggerContext.About(mission)); Settle();
    }

    /// <summary>Takes the pay for a mission whose main objectives are met, giving up any bonus still open.</summary>
    public void Claim(string id)
    {
        if (!State.Active.TryGetValue(id, out var active) || !active.Fulfilled || State.Flight is not { } flight || Find(id) is not { } mission) throw new InvalidOperationException($"Mission \"{id}\" has nothing to claim yet.");
        Complete(mission, AttemptFor(mission, flight.Vessel)); Settle();
    }

    /// <summary>Answers a decision and returns what came of it. Choices whose condition does not hold are refused.</summary>
    public string Choose(string missionId, string choiceId)
    {
        if (!State.Active.ContainsKey(missionId)) throw new InvalidOperationException($"Mission \"{missionId}\" is not active.");
        var mission = Find(missionId)!; var choice = mission.Choices.FirstOrDefault(c => c.Id == choiceId) ?? throw new ArgumentException($"Unknown choice \"{choiceId}\".", nameof(choiceId));
        if (!IsOpen(choice)) throw new InvalidOperationException($"\"{choice.Label}\" is not open to you.");
        Run(choice.Actions, what: mission.Title);
        Trigger("choiceMade", TriggerContext.About(choiceId));
        Complete(mission, null, choiceId); Settle();
        return choice.Result;
    }
    public bool IsOpen(ChoiceDefinition choice) => choice.When?.Holds(State, TriggerContext.About("")) ?? true;

    /// <summary>What a reward comes to under the policies and standing works in force, which only change what contracts pay.</summary>
    public Reward PayFor(Mission mission, Reward reward) => mission.Kind == MissionKind.Contract ? reward with { Funds = reward.Funds * Effect(s => s.Funds) } : reward;

    private void Complete(Mission mission, ObjectiveProgress[]? slots, string? choice = null)
    {
        State.Active.Remove(mission.Id);
        var paid = mission.Reward; int met = 0;
        foreach (var bonus in mission.Bonus) if (slots?[bonus.Objective.Slot].Done == true) { paid += bonus.Reward; met++; }
        paid = PayFor(mission, paid); if (mission.Kind == MissionKind.Contract) State.Count("contractsCompleted");
        var before = State.Completed.GetValueOrDefault(mission.TemplateId);
        State.Completed[mission.TemplateId] = new(State.TimeSeconds, mission.Title, paid, met, (before?.Times ?? 0) + 1, choice);
        State.Count("missionsCompleted"); if (met > 0) State.Count("bonusesMet", met);
        State.Flight?.Completed.Add(mission.Id);
        Pay(paid); Drop(mission.Id); Changed();
        Notice(new(NoticeKind.MissionCompleted, mission.Title, paid.Funds, mission.Id));
        foreach (var bonus in mission.Bonus) if (slots?[bonus.Objective.Slot].Done == true) Run(bonus.Actions, TriggerContext.About(mission, met), mission.Title);
        Run(mission.Json.OnComplete, TriggerContext.About(mission, met), mission.Title);
        Trigger("missionCompleted", TriggerContext.About(mission, met));
    }

    private void Fail(Mission mission)
    {
        State.Active.Remove(mission.Id); if (mission.Json.Clock is not null) State.Closed.Add(mission.Id);
        Take(mission.Penalty.Funds); if (mission.Penalty.Reputation != 0) AddReputation(-Math.Abs(mission.Penalty.Reputation));
        State.Count("missionsFailed"); Drop(mission.Id); Changed();
        Notice(new(NoticeKind.MissionFailed, mission.Title, -mission.Penalty.Funds, mission.Id));
        Run(mission.Json.OnFail, what: mission.Title);
        Trigger("missionFailed", TriggerContext.About(mission));
    }
    private void Drop(string id) { if (_contracts.Remove(id)) State.Contracts.Remove(id); }

    private void DealContracts()
    {
        var rules = Content.Rules;
        foreach (string id in State.Contracts.Values.Where(c => c.ExpiresAt <= State.TimeSeconds && !State.Active.ContainsKey(c.Id)).Select(c => c.Id).ToArray()) Drop(id);
        int open = State.Contracts.Keys.Count(id => !State.Active.ContainsKey(id));
        for (int attempt = 0; attempt < 24 && open < rules.MaxContracts; attempt++)
        {
            var on = State.Contracts.Values.Select(c => c.Template).ToHashSet(StringComparer.Ordinal);
            var pool = Content.Templates.Values.Where(t => !on.Contains(t.Id) && t.Act <= State.Act && (t.Requires?.Holds(State, TriggerContext.About("")) ?? true)).ToArray();
            if (pool.Length == 0) break;
            double pick = State.Roll() * pool.Sum(t => t.Weight); var template = pool[^1];
            foreach (var t in pool) { if ((pick -= t.Weight) < 0) { template = t; break; } }
            ContractOffer offer; Mission mission;
            try
            {
                offer = ContractTemplates.Deal(template, $"{template.Id}#{++State.ContractsDealt}", State, State.TimeSeconds); mission = Content.Expand(offer);
            }
            // Some of what a template can deal may be wrong even though the first try was right.
            catch (Exception ex) when (Content.Database.Packs.Count > 1)
            {
                Content.Database.ReportIssue(Content.Database.Find("missions", template.Id)!, ex.Message); continue;
            }
            if (!InReach(mission)) continue;
            State.Contracts[offer.Id] = offer; _contracts[offer.Id] = mission; open++;
        }
        State.NextContractsAt = State.TimeSeconds + rules.ContractRefreshDays * Units.DaySeconds; Changed();
    }

    // ---- story actions --------------------------------------------------

    private static readonly string[] ActionTypes = ["setFlag", "addFunds", "addScience", "addReputation", "advanceDays", "setAct", "startEvents", "startEventsNow", "unlockTech", "say", "joinCrew",
        "unlockMission", "completeMission", "cancelMission", "bringHome", "openFacility", "closeFacility", "markDate"];
    /// <summary>Checks an action's shape; null when it is well formed.</summary>
    internal static string? ProblemWith(CampaignAction a) => a.Type switch
    {
        "setFlag" => string.IsNullOrEmpty(a.Name) ? "action setFlag needs a \"name\"." : null,
        "addFunds" or "addScience" or "addReputation" or "advanceDays" or "setAct" => a.Amount == 0 ? $"action {a.Type} needs an \"amount\"." : null,
        "markDate" => string.IsNullOrEmpty(a.Id) || string.IsNullOrEmpty(a.Name) ? "action markDate needs an \"id\", a \"name\" and an \"amount\" of days from now." : null,
        "startEvents" or "startEventsNow" or "unlockTech" or "say" or "joinCrew" or "unlockMission" or "completeMission" or "cancelMission" or "bringHome" or "openFacility" or "closeFacility" => string.IsNullOrEmpty(a.Id) ? $"action {a.Type} needs an \"id\"." : null,
        _ => $"unknown action \"{a.Type}\"{Fields.Guess(a.Type ?? "", ActionTypes)}.",
    };

    /// <param name="what">Names money that changes hands in the accounts.</param>
    private void Run(IEnumerable<CampaignAction>? actions, TriggerContext? context = null, string what = "")
    {
        // Missions can complete each other in a chain; a very long one would run out of stack, which nothing survives.
        if (_consequences >= 100) return;
        _consequences++; try { CarryOut(actions, context, what); } finally { _consequences--; }
    }
    private void CarryOut(IEnumerable<CampaignAction>? actions, TriggerContext? context, string what)
    {
        foreach (var a in actions ?? [])
        {
            if (a.When is { } when && !when.Holds(State, context ?? TriggerContext.About(""))) continue;
            switch (a.Type)
            {
                case "setFlag":
                    // The world has to hear of it on the day it was said, not when somebody next looks up.
                    bool heeded = Content.HeededFlags.Contains(a.Name!); if (heeded) CatchUp();
                    State.Flags[a.Name!] = a.Value is { } v ? Condition.FlagText(v) : "true"; Changed(); if (heeded) CatchUp(true); break;
                case "addFunds": if (a.Amount > 0) Pay(new(a.Amount), what); else Take(-a.Amount, what); break;
                case "addScience": if (a.Amount > 0) Pay(new(0, a.Amount)); else UseScience(-a.Amount); break;
                case "addReputation": AddReputation(a.Amount); break;
                case "advanceDays": AdvanceTo(State.TimeSeconds + a.Amount * Units.DaySeconds); break;
                case "setAct": State.Act = Math.Max(State.Act, (int)a.Amount); Changed(); Notice(new(NoticeKind.Act, $"Act {State.Act}", State.Act)); Trigger("actBegan", TriggerContext.About(State.Act.ToString(), State.Act)); break;
                case "markDate": State.Dates[a.Id!] = new(a.Name!, State.TimeSeconds + a.Amount * Units.DaySeconds); break;
                case "openFacility": if (Content.Facilities.ContainsKey(a.Id!)) { State.Facilities[a.Id!] = true; Changed(); } break;
                case "closeFacility": if (State.Facilities.ContainsKey(a.Id!)) { State.Facilities[a.Id!] = false; Changed(); } break;
                case "startEvents" or "startEventsNow":
                    if (Content.Database.Find("events", a.Id!) is null || State.Events.Any(e => e.Id == a.Id)) break;
                    State.Events.Add(new(a.Id!, State.TimeSeconds, a.Type == "startEventsNow")); Notice(new(NoticeKind.Events, a.Id!, 0, a.Id!)); CatchUp(); break;
                case "unlockTech": if (Content.Tech.ContainsKey(a.Id!) && State.Tech.Add(a.Id!)) { Changed(); Notice(new(NoticeKind.Tech, Content.Tech[a.Id!].Name, 0, a.Id!)); } break;
                case "say": if (Content.Dialogue.FirstOrDefault(d => d.Id == a.Id) is { } line) Speak(line); break;
                case "joinCrew": if (Content.Crew.TryGetValue(a.Id!, out var person) && !State.Crew.ContainsKey(person.Id)) Join(person); break;
                case "unlockMission": State.Opened.Add(a.Id!); State.Closed.Remove(a.Id!); Changed(); break;
                case "completeMission": if (Content.Missions.TryGetValue(a.Id!, out var done) && !State.Completed.ContainsKey(done.Id)) Complete(done.For(State), null); break;
                case "bringHome": BringHome(a.Id!); break;
                case "cancelMission": State.Active.Remove(a.Id!); State.Closed.Add(a.Id!); Changed(); break;
            }
        }
    }

    /// <summary>A body is gone. Work that was about it goes with it, at nobody's expense.</summary>
    private void Lose(string body)
    {
        if (State.Flag("lost." + body) == "true") return;
        State.Flags["lost." + body] = "true"; Changed();
        foreach (var f in Content.Facilities.Values) if (string.Equals(f.Body, body, StringComparison.OrdinalIgnoreCase)) State.Facilities.Remove(f.Id);
        foreach (string id in State.Contracts.Keys.Where(id => _contracts.TryGetValue(id, out var c) && !InReach(c) && !State.Active.ContainsKey(id)).ToArray()) Drop(id);
        foreach (var mission in ActiveMissions.Where(m => m.Place is null && !InReach(m))) { State.Active.Remove(mission.Id); Drop(mission.Id); Notice(new(NoticeKind.MissionFailed, mission.Title, 0, mission.Id)); }
    }

    /// <summary>Returns everyone waiting at a body; their craft stays where it is, empty.</summary>
    private void BringHome(string body)
    {
        foreach (var v in State.Vessels.Values.Where(v => string.Equals(v.Body, body, StringComparison.OrdinalIgnoreCase) && v.Crew.Length > 0).ToArray())
        {
            foreach (string id in v.Crew) if (State.Crew.TryGetValue(id, out var c) && c.Status == CrewStatus.Away) { c.Status = CrewStatus.Ready; c.Vessel = null; }
            State.Vessels[v.Name] = v with { Crew = [], Flight = v.Flight with { Crew = [] } };
        }
    }

    /// <summary>Applies consequences until nothing new follows: fresh contracts, missions that start themselves.</summary>
    internal void Settle()
    {
        if (_settling++ > 0) { _settling--; return; }
        try
        {
            if (State.Contracts.Count == 0 && Content.Templates.Count > 0) DealContracts();
            for (int guard = 0; guard < 32; guard++)
                if (AvailableMissions.FirstOrDefault(m => m.Json.AutoAccept && State.Funds >= m.Cost) is { } next) Accept(next.Id);
                else if (Overtaken() is { } done) Complete(done, null);
                else break;
        }
        finally { _settling--; }
    }
    /// <summary>A mission the course of events has completed. In flight, its own objectives decide, bonuses and all.</summary>
    private Mission? Overtaken()
    {
        foreach (string id in State.Active.Keys)
            if (Find(id) is { Json.CompleteWhen: { } when } m && (State.Flight is null || m.Root is null) && when.Holds(State, TriggerContext.About(""))) return m;
        return null;
    }
    internal void Changed() => _available = null;
    private void Notice(CampaignNotice n) { TellScripts(n); Noticed?.Invoke(n); }

    // ---- time and money -------------------------------------------------

    /// <summary>Lets time pass at the office. Refused while a flight is in progress.</summary>
    public void AdvanceTime(double seconds)
    {
        if (State.Flight is not null) throw new InvalidOperationException("Time runs with the flight while one is in progress.");
        if (!(seconds >= 0) || !double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        AdvanceTo(State.TimeSeconds + seconds); Settle();
    }

    /// <summary>The next moment a dated mission opens, or closes without anybody having taken it.</summary>
    private double NextSeason()
    {
        double next = double.PositiveInfinity;
        foreach (var m in Content.Dated.Select(m => m.For(State)))
        {
            if (OpensAt(m) is { } opens && opens > State.TimeSeconds) next = Math.Min(next, opens);
            if (DueAt(m) is { } due && due > State.TimeSeconds) next = Math.Min(next, due);
        }
        return next;
    }

    private void AdvanceTo(double time)
    {
        var rules = Content.Rules;
        // Whatever falls due inside a long wait happens in order, not all at the end.
        while (true)
        {
            double season = NextSeason(), due = Math.Min(Math.Min(State.NextGrantAt, State.NextContractsAt), season);
            foreach (var m in State.Active.Values) if (m is { Fulfilled: false, DeadlineAt: { } d }) due = Math.Min(due, d);
            foreach (var c in State.Crew.Values) if (c.Status == CrewStatus.Injured) due = Math.Min(due, c.ReadyAt);
            if (due > time) break;
            // An offer nobody took by its date is an answer too. Looked up before the clock reaches it, while it is still open.
            var missed = due == season ? AvailableMissions.Where(m => DueAt(m) <= due).ToArray() : [];
            State.TimeSeconds = Math.Max(State.TimeSeconds, due);
            if (State.NextGrantAt <= State.TimeSeconds) { State.NextGrantAt += rules.MonthDays * Units.DaySeconds; PassMonth(); }
            if (State.NextContractsAt <= State.TimeSeconds) DealContracts();
            foreach (var c in State.Crew.Values) if (c.Status == CrewStatus.Injured && c.ReadyAt <= State.TimeSeconds) { c.Status = CrewStatus.Ready; Trigger("crewReturned", TriggerContext.About(c.Id)); }
            foreach (string id in State.Active.Values.Where(m => !m.Fulfilled && m.DeadlineAt <= State.TimeSeconds).Select(m => m.Id).ToArray())
                if (Find(id) is { } mission) Fail(mission); else State.Active.Remove(id);
            foreach (var mission in missed) Fail(mission);
            if (due == season) { Changed(); Settle(); }
        }
        State.TimeSeconds = Math.Max(State.TimeSeconds, time); CatchUp();
    }

    /// <summary>How busy the place is. After a long silence everybody goes part time: the grant, the bills and whatever they buy all shrink alike,
    /// so waiting is neither a business nor a ruin, whether at a desk or on the way to Sable.</summary>
    private double Pace => State.QuietMonths < Content.Rules.GrantMonths ? 1 : Content.Rules.QuietGrant;
    /// <summary>The next grant, before upkeep.</summary>
    public double MonthlyGrant => Math.Round((Content.Rules.GrantBase + Content.Rules.GrantPerReputation * State.Reputation) * Pace);

    /// <param name="what">For the ledger, when nothing else will say what the money was for.</param>
    private void Pay(Reward r, string what = "")
    {
        if (r.Funds != 0) { State.Funds += r.Funds; State.Count("fundsEarned", r.Funds); Notice(new(NoticeKind.Funds, what, r.Funds)); }
        if (r.Science != 0) AddScience(r.Science);
        if (r.Reputation != 0) AddReputation(r.Reputation * (r.Reputation > 0 ? Effect(s => s.Reputation) : 1));
        Changed();
    }
    private void AddScience(double amount)
    { amount *= Effect(s => s.Science); State.Science += amount; State.Count("scienceEarned", amount); Notice(new(NoticeKind.Science, "", amount)); Changed(); }
    /// <summary>What is given away is not multiplied by anything, and the shelf cannot be emptier than empty.</summary>
    private void UseScience(double amount) { amount = Math.Min(amount, State.Science); State.Science -= amount; Notice(new(NoticeKind.Science, "", -amount)); Changed(); }
    private void AddReputation(double amount)
    { double before = State.Reputation; State.Reputation = Math.Clamp(before + amount, 0, 1000); Notice(new(NoticeKind.Reputation, "", State.Reputation - before)); Changed(); }
    /// <summary>Penalties can empty the account but never leave it owing.</summary>
    private void Take(double funds, string what = "") { if (funds > 0) { double paid = Math.Min(funds, State.Funds); State.Funds -= paid; Notice(new(NoticeKind.Funds, what, -paid)); Changed(); } }

    private void Spend(double funds, string what = "") { if (funds > 0) { Take(funds, what); State.Count("fundsSpent", funds); } }

    /// <summary>Whether the comptroller can be asked to find money.</summary>
    public bool CanRequestRelief => State.Flight is null && State.Funds < Content.Rules.ReliefBelow * State.Act;
    /// <summary>Tops the account up to a flyable minimum, at some cost to our good name.</summary>
    public double RequestRelief()
    {
        if (!CanRequestRelief) throw new InvalidOperationException("There is still money in the account.");
        double amount = Content.Rules.ReliefTo * State.Act - State.Funds;
        State.Funds += amount; State.Count("reliefs"); AddReputation(-Content.Rules.ReliefReputation);
        Notice(new(NoticeKind.Funds, "", amount));
        Trigger("reliefGranted", TriggerContext.About("", State.Statistics["reliefs"])); Settle();
        return amount;
    }

    // ---- policy and tech ------------------------------------------------

    /// <summary>One multiplier from everything in force: the policy, and whatever is running.</summary>
    private double Effect(Func<IStandingEffects, double> of) => State.Strategies.Where(Content.Strategies.ContainsKey).Select(id => (IStandingEffects)Content.Strategies[id])
        .Concat(Running).Aggregate(1.0, (k, e) => Math.Min(k * of(e), 1e6));

    public IReadOnlyList<StrategyDefinition> AvailableStrategies => Content.Strategies.Values.Where(s => !State.Strategies.Contains(s.Id) && (s.When?.Holds(State, TriggerContext.About("")) ?? true)).ToArray();
    /// <summary>Adopts a policy, dropping a current one when the limit is reached.</summary>
    public void Adopt(string id)
    {
        var strategy = AvailableStrategies.FirstOrDefault(s => s.Id == id) ?? throw new InvalidOperationException($"Policy \"{id}\" is not available.");
        if (State.Reputation < strategy.ReputationCost) throw new InvalidOperationException("Not enough reputation.");
        while (State.Strategies.Count >= Content.Rules.MaxStrategies) State.Strategies.Remove(State.Strategies.Min!);
        AddReputation(-strategy.ReputationCost); State.Strategies.Add(id); Trigger("strategyAdopted", TriggerContext.About(id));
    }
    public void Repeal(string id) => State.Strategies.Remove(id);

    public TechStatus StatusOf(TechDefinition tech) => State.Tech.Contains(tech.Id) ? TechStatus.Unlocked : tech.Requires?.All(State.Tech.Contains) == false ? TechStatus.Locked
        : State.Science >= tech.Cost ? TechStatus.Affordable : TechStatus.TooExpensive;

    public void Unlock(string techId)
    {
        if (!Content.Tech.TryGetValue(techId, out var tech)) throw new ArgumentException($"Unknown tech \"{techId}\".", nameof(techId));
        if (StatusOf(tech) != TechStatus.Affordable) throw new InvalidOperationException($"\"{tech.Name}\" cannot be researched yet.");
        State.Science -= tech.Cost; State.Tech.Add(techId); Changed();
        Notice(new(NoticeKind.Tech, tech.Name, -tech.Cost, techId)); Trigger("techUnlocked", TriggerContext.About(techId)); Settle();
    }

    /// <summary>The drawing to work on next: the first step towards the cheapest ready-made craft for the first job that nothing we can build would do.</summary>
    /// <returns>Null when there is no such job, or no such craft.</returns>
    public DrawingAdvice? NextDrawing()
    {
        foreach (var mission in ActiveMissions.Concat(AvailableMissions).Where(m => m.Kind == MissionKind.Story && m.Choices.Count == 0))
        {
            var fit = Content.ReadyMade.Where(c => c.DeltaV >= mission.Estimate.DeltaV && c.Seats >= mission.Estimate.Crew).Select(c => (Craft: c, Steps: StepsTo(c))).ToArray();
            if (fit.Length == 0 || fit.Any(f => f.Steps.Count == 0)) continue;
            var (craft, steps) = fit.MinBy(f => f.Steps.Sum(t => t.Cost));
            return new(steps.Where(t => StatusOf(t) != TechStatus.Locked).MinBy(t => t.Cost)!, craft.Name, mission);
        }
        return null;
    }
    private List<TechDefinition> StepsTo(ReadyMade craft)
    {
        var steps = new List<TechDefinition>();
        void Want(TechDefinition tech)
        { if (State.Tech.Contains(tech.Id) || steps.Contains(tech)) return; steps.Add(tech); foreach (string r in tech.Requires ?? []) Want(Content.Tech[r]); }
        foreach (string part in craft.Parts.Where(p => !IsPartAvailable(p))) Want(Content.Parts.ProvidersOf(part).Select(t => Content.Tech[t]).MinBy(t => t.Cost)!);
        return steps;
    }

    /// <summary>Parts no tech node mentions are always available, so a part pack works without a tech tree.</summary>
    public bool IsPartAvailable(string partId) => Content.Parts.ProvidersOf(partId) is not { Count: > 0 } providers || providers.Any(State.Tech.Contains);
    public IEnumerable<PartDefinition> AvailableParts => Content.Parts.Catalog.Parts.Where(p => IsPartAvailable(p.Id));
}
