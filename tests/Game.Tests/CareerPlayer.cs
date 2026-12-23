using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;

namespace Game.Tests;

/// <summary>Somebody who sits down at the desk on the first day and gets up after the epilogue. Nothing is given: craft are bought with what
/// is in the account from parts that have been researched, flights are flown tick by tick, and the career is saved and read back between them.</summary>
/// <remarks>Files: this one is the desk; CareerPlayer.Flights knows how to fly.</remarks>
internal sealed partial class CareerPlayer
{
    private const double Day = Units.DaySeconds;
    private readonly ContentDatabase _content; private readonly Random _dice; private readonly double _clumsiness; private readonly string[] _answers;
    /// <summary>How often each line was heard. A real player stops reading at the third time.</summary>
    internal readonly Dictionary<string, int> Heard = new(StringComparer.Ordinal);
    internal Campaign C { get; private set; }
    /// <summary>Everything that happened, in order, as it would be told afterwards.</summary>
    internal readonly List<string> Log = [];
    internal readonly List<Flown> Flights = [];
    internal int Waits, Reliefs, Reloads; internal double Waited, Poorest = double.MaxValue;
    internal Action<string>? Tell;

    /// <param name="Hours">Time at the controls, whatever the warp.</param>
    internal sealed record Flown(int Number, double Day, int Act, string Sortie, string Craft, double Cost, double Days, double Hours, FlightOutcome Outcome, bool Went,
        string Blunder, string[] Missions, double Funds, double Science, int Crew, int Lost);

    /// <param name="answer">Which of the three pages is signed in the last act, and after it whatever else this player has a mind to, by the ids of the choices.</param>
    /// <param name="clumsiness">Share of flights on which something goes wrong at the controls. Whoever makes mistakes does not try to dock, either.</param>
    internal CareerPlayer(ContentDatabase content, string answer = "push-luna", ulong seed = 7, double clumsiness = 0, string? saved = null)
    {
        _content = content; _answers = answer.Split(' '); _clumsiness = clumsiness; _dice = new((int)seed * 31 + 5); C = saved is null ? Campaign.New(content, seed) : Campaign.Load(content, saved, out _); C.Noticed += OnNotice; C.Strays.AtOnce = true; Listen();
    }

    internal double Today => C.State.TimeSeconds / Day;
    internal bool Told => C.State.Flag("epilogue") == "true";
    private void Write(string line) { Log.Add(line); Tell?.Invoke(line); }
    private void OnNotice(CampaignNotice n)
    {
        if (n.Kind is NoticeKind.MissionAccepted or NoticeKind.MissionCompleted or NoticeKind.MissionFailed or NoticeKind.Act or NoticeKind.Tech or NoticeKind.Crew)
            Write($"        [{n.Kind}] {n.Text}{(n.Amount != 0 ? $" {n.Amount:+#,0;-#,0}" : "")}");
        else if (n.Kind == NoticeKind.Science && n.Text.Length > 0) Write($"        [Science] {n.Text}");
        else if (n.Kind is NoticeKind.StrayFound or NoticeKind.StrayPassed) Meets(n);
    }
    private void Listen()
    {
        foreach (var l in C.TakeLines()) if (Heard.TryAdd(l.Text, 1)) Write($"        {l.SpeakerName}: {l.Text}"); else Heard[l.Text]++;
    }

    /// <summary>Puts the career away and takes it out again, as closing the game does.</summary>
    private void Reload()
    {
        Listen(); string saved = C.Save(F); C.Noticed -= OnNotice; C = Campaign.Load(_content, saved, out var flight); C.Noticed += OnNotice; C.Strays.AtOnce = true; Reloads++;
        if (F is not null) { F = flight!; P = Pilot(F); }
        string again = C.Save(F); if (again != saved) throw new InvalidOperationException("The career changed when it was saved and read back.");
    }

    // ---- the desk ---------------------------------------------------------

    /// <summary>Plays until something is true, or until so many decisions have been made that the player would have stopped.</summary>
    internal bool Play(Func<Campaign, bool> until, int turns = 400)
    {
        for (int turn = 0; turn < turns; turn++)
        {
            Listen(); if (until(C)) return true;
            Decide(); TakeWork(); Research(); Build(); if (until(C)) return true;
            if (Next() is { } next) Fly(next.Sortie, next.Design); else if (!Wait()) { Write("  STUCK: nothing to fly, nothing to wait for"); return false; }
            Poorest = Math.Min(Poorest, C.State.Funds);
        }
        Write("  GAVE UP: too many turns"); return false;
    }

    private void Decide()
    {
        foreach (var m in C.ActiveMissions.Where(m => m.Choices.Count > 0).ToArray())
        {
            var open = m.Choices.Where(C.IsOpen).ToArray(); var wish = m.Choices.FirstOrDefault(c => _answers.Contains(c.Id)); bool keeps = C.DueDate(m) is null;
            if (m.Id == "the-roof" && wish is null) wish = m.Choices.First(c => c.Id == (C.State.Funds < 150000 ? "sell-it" : "keep-it"));
            // What has no date on it is left until it can be had without going short of the next rocket. The rest is settled with what there is.
            if (wish is null || !open.Contains(wish) || keeps && !Spare(wish)) { if (keeps && m.Choices.Any(c => c.When is not null)) continue; wish = open.LastOrDefault(Spare) ?? open[^1]; }
            if (wish.Id is "ask-luna" or "ask-path" && m.Choices.First(c => c.Id == "ask-both") is var both && C.IsOpen(both) && Spare(both)) wish = both;
            Write($"  DECIDES {m.Title}: {wish.Label}"); C.Choose(m.Id, wish.Id); Listen();
        }
    }
    private bool Spare(ChoiceDefinition choice)
    {
        double Takes(string what) => -(choice.Actions ?? []).Where(a => a.Type == what && a.Amount < 0).Sum(a => a.Amount);
        return C.State.Funds - Takes("addFunds") >= (C.State.Act < 4 ? 50000 : 12000) && (Takes("addScience") is var science && science <= 0 || C.State.Science - science >= Wanted().Sum(w => C.Content.Tech[w].Cost));
    }

    /// <summary>Takes the story as it comes, and paid work only when there is a craft for it.</summary>
    private void TakeWork()
    {
        for (bool more = true; more;)
        {
            more = false;
            foreach (var m in C.AvailableMissions.Where(m => m.Kind != MissionKind.Contract && C.CanAccept(m.Id)).ToArray())
                if (C.AvailableMissions.Any(a => a.Id == m.Id) && Ready(m)) { Write($"  ACCEPTS {m.Title}"); C.Accept(m.Id); Listen(); more = true; }
        }
    }
    /// <summary>What starts something that will not wait is left until it can be answered.</summary>
    private bool Ready(Mission m) => m.Id switch
    {
        "lost-property" => !StraightOn,
        "first-light" or "weather-station" or "weather-at-goliath" => Sorties.Any(s => s.Missions.Contains(m.Id) && s.Draw(this) is { } d && Buildable(d) && Affordable(d)),
        _ => true,
    };

    private CraftDesign Stock(string id) => _content.Get<CraftDesign>("crafts", id);
    private string[] MissingFor(CraftDesign d) => d.Parts.Select(p => p.Part).Distinct().Where(p => !C.IsPartAvailable(p)).ToArray();
    private bool Buildable(CraftDesign d) => MissingFor(d).Length == 0;
    private double PriceOf(CraftDesign d) => C.CostOf(C.Content.Parts.Catalog.Build(d));
    private bool Affordable(CraftDesign d) => PriceOf(d) <= C.State.Funds;

    /// <summary>Does what the research room suggests, or saves up for it. With no suggestion, buys the parts of the craft it would like, or whatever is cheapest.</summary>
    private void Research()
    {
        while (true)
        {
            if (C.NextDrawing() is { } next)
            {
                if (C.StatusOf(next.Tech) != TechStatus.Affordable) return;
                Write($"  STARTS {next.Tech.Name}, a step to the {next.Craft} for {next.Mission.Title}"); C.Unlock(next.Tech.Id); Listen(); continue;
            }
            var wanted = Wanted(); var open = C.Content.Tech.Values.Where(t => C.StatusOf(t) == TechStatus.Affordable && (wanted.Count == 0 || wanted.Contains(t.Id))).OrderBy(t => t.Cost).ThenBy(t => t.Id, StringComparer.Ordinal).FirstOrDefault();
            if (open is null) return;
            C.Unlock(open.Id); Listen();
        }
    }
    private HashSet<string> Wanted()
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        void Want(string tech) { if (!C.State.Tech.Contains(tech) && wanted.Add(tech)) foreach (string r in C.Content.Tech[tech].Requires ?? []) Want(r); }
        foreach (var s in Sorties.Where(s => s.Wants(this)))
        {
            var design = s.Draw(this); if (design is null) continue;
            foreach (string part in MissingFor(design)) Want(C.Content.Parts.ProvidersOf(part).MinBy(t => C.Content.Tech[t].Cost)!);
            if (wanted.Count > 0) return wanted;
        }
        return wanted;
    }

    /// <summary>The first job on the board that there is a craft, a crew and the money for.</summary>
    private (Sortie Sortie, CraftDesign Design)? Next()
    {
        bool saving = false;
        foreach (var s in Sorties)
        {
            if (!s.Wants(this) || s.From(this) > C.State.TimeSeconds || s.Draw(this) is not { } design) continue;
            if (Ready(s) is not null) return (s, design);
            if (Buildable(design) && !Affordable(design)) saving = true;
            if (!Buildable(design) || !Affordable(design) || !Staffed(s) || !Affordable(design)) continue;
            return (s, design);
        }
        // Nothing of the story can be flown yet. Contracts bring money and a little science, and are left alone while neither is short.
        if (C.State.Funds > 60000 && !saving && Wanted().Count == 0) return null;
        foreach (var s in Contracts)
        {
            var offer = C.ActiveMissions.Concat(C.AvailableMissions).FirstOrDefault(m => m.TemplateId == s.Id && s.Suits(m)); if (offer is null || s.Draw(this) is not { } design || !Buildable(design) || !Staffed(s)) continue;
            if (C.State.Contracts.TryGetValue(offer.Id, out var terms) && terms.Values.TryGetValue("cost", out var most) && PriceOf(design) > most.GetDouble()) continue;
            if (!Affordable(design) || offer.Advance.Funds + C.PayFor(offer, offer.Reward).Funds < PriceOf(design)) continue;
            if (!C.State.Active.ContainsKey(offer.Id)) { Write($"  ACCEPTS {offer.Title} ({C.PayFor(offer, offer.Reward).Funds + offer.Advance.Funds:N0} cr)"); C.Accept(offer.Id); Listen(); }
            _offer = offer; return (s, design);
        }
        return null;
    }
    private Mission? _offer;
    /// <summary>Craft that have nothing left to fly with.</summary>
    private readonly HashSet<string> _spent = new(StringComparer.Ordinal);
    private VesselRecord? Ready(Sortie s) => C.State.Vessels.Values.FirstOrDefault(v => s.Waiting(v) && !_spent.Contains(v.Name));

    private bool Staffed(Sortie s)
    {
        if (s.Crew == 0) return true;
        while (C.Roster.Count(c => c.Status == CrewStatus.Ready) < s.Crew || s.Engineer && C.Roster.All(c => c.Role != CrewRole.Engineer || c.Status != CrewStatus.Ready))
        {
            bool engineer = s.Engineer && C.Roster.All(c => c.Role != CrewRole.Engineer || c.Status != CrewStatus.Ready);
            var next = C.Candidates.Where(c => !engineer || c.Role == CrewRole.Engineer).OrderByDescending(c => c.Role == CrewRole.Pilot).ThenBy(c => c.HireCost).FirstOrDefault();
            if (next is null || next.HireCost > C.State.Funds) return false;
            C.Hire(next.Id); Write($"  HIRES {next.Name}, {next.Role}, {next.HireCost:N0} cr");
        }
        return true;
    }

    /// <summary>Lets time pass until something changes: a date, a grant or a new set of contracts.</summary>
    private bool Wait()
    {
        if (C.CanRequestRelief && Next() is null) { Reliefs++; Write($"  BROKE: asks Pemberton-Ash for money, gets {C.RequestRelief():N0}"); Listen(); return true; }
        var story = C.Agenda.Where(a => a.Kind is AgendaKind.Story or AgendaKind.Opening).Select(a => a.AtSeconds)
            .Concat(Sorties.Where(s => s.Wants(this)).Select(s => s.From(this))).Where(a => a > C.State.TimeSeconds).DefaultIfEmpty(double.MaxValue).Min();
        // Whoever is short of nothing waits for the day in one piece, as the wait list offers it.
        bool short_ = C.State.Funds < 60000 || Wanted().Count > 0; double until = short_ ? Math.Min(story, Math.Min(C.State.NextGrantAt, C.State.NextContractsAt)) : Math.Min(story, C.State.TimeSeconds + 36 * Day), by = Math.Max(60, until - C.State.TimeSeconds + 60);
        var wanted = Wanted(); string why = wanted.Count > 0 ? $"needs {string.Join(", ", wanted.OrderBy(w => C.Content.Tech[w].Cost))} ({wanted.Sum(w => C.Content.Tech[w].Cost):0} science, has {C.State.Science:0})" : "needs money or a date";
        C.AdvanceTime(by); Waits++; Waited += by / Day; Write($"  WAITS {by / Day:0.#} days, {why}; {C.State.Funds:N0} cr"); return Waited < 6000;
    }
}
