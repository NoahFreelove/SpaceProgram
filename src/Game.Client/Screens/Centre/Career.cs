using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Screens.Centre;

/// <summary>A career being played: the campaign, its folder on disk and what people are saying. No screen owns it; they pass it on.</summary>
/// <remarks>Rules live in <see cref="Campaign"/>. This adds what only a client needs: saving at the right moments,
/// the ledger behind the money, and going back to before a launch.</remarks>
internal sealed class Career
{
    private readonly CareerStore _store; private string _doing = ""; private bool _halfway; private Task? _soon;
    internal Career(CareerStore store, string folder, string title, Campaign campaign, CareerJournal journal)
    {
        _store = store; Folder = folder; Title = title; Journal = journal; Campaign = campaign;
        Calendar = Calendar.For(campaign.Content.World.Build(), campaign.Content.World);
        campaign.Noticed += OnNotice; Hear();
    }

    /// <summary>Starts a career and writes it down at once, so that it is there even if the power goes.</summary>
    internal static Career Begin(ContentDatabase content, CareerStore store, string title, ulong seed)
    {
        title = title.Trim() is { Length: > 0 } given ? given : content.All<CampaignRules>("campaign").FirstOrDefault()?.Name ?? "Career";
        var campaign = Campaign.New(content, seed);
        var career = new Career(store, store.Unused(title), title, campaign, new());
        career.Journal.Enter(new(0, "Opening balance", campaign.State.Funds, campaign.State.Funds)); career.Save();
        return career;
    }

    internal string Folder { get; }
    internal string Title { get; }
    internal Campaign Campaign { get; private set; }
    internal CampaignState State => Campaign.State;
    internal CareerJournal Journal { get; private set; }
    internal Calendar Calendar { get; }
    internal CareerStore Store => _store;
    /// <summary>Every mod that was ever in use with it, as it was the last time.</summary>
    internal IReadOnlyList<UsedMod> Mods { get; init; } = [];
    /// <summary>The flight in progress, set while there is one.</summary>
    internal FlightSession? Flight { get; set; }
    /// <summary>Lines waiting to be spoken, in order.</summary>
    internal Queue<DialogueLine> Waiting { get; } = new();
    /// <summary>Why the last attempt to save failed, or null.</summary>
    internal string? SaveProblem { get; private set; }
    /// <summary>Counts them, so that whoever talks to the player misses none.</summary>
    internal int FailedSaves { get; private set; }

    /// <summary>What the campaign announces, whichever campaign object is current.</summary>
    internal event Action<CampaignNotice>? Noticed;

    /// <summary>The day only, for things nobody needs the hour of.</summary>
    internal string Day(double seconds) { var t = Calendar.Split(seconds); return $"Year {t.Years + 1}, day {t.Days + 1}"; }
    internal string Money(double amount) => $"{(amount < 0 ? "−" : "")}{Units.Count(Math.Abs(Math.Floor(amount)))} {Campaign.Content.Rules.Currency.Symbol}";

    /// <summary>One line on where things stand, for the list of careers.</summary>
    internal string Situation =>
        State.Flight is { } flight ? $"{flight.Vessel} is flying"
        : Campaign.ActiveMissions.FirstOrDefault() is { } mission ? mission.Title
        : State.Flags.ContainsKey("epilogue") ? "The story is told" : "At the space centre";

    // ---- doing things ---------------------------------------------------

    /// <summary>Runs one decision of the player's, enters its cost in the ledger and saves. Returns why it was refused, or null.</summary>
    /// <param name="what">Shown in the ledger beside any money that moves.</param>
    /// <param name="refusable">Whether the rules can say no to it. Then they do so before anything has changed.</param>
    internal string? Do(string what, Action action, bool save = true, bool refusable = true)
    {
        _doing = what; string? refused = null; bool whole = false;
        try { action(); whole = true; }
        catch (Exception ex) when (refusable && ex is (InvalidOperationException or ArgumentException)) { refused = ex.Message; whole = true; }
        // Anything else is a mistake in the game, and a decision that stopped halfway must never reach the disk.
        finally { _doing = ""; _halfway |= !whole; }
        Hear(); if (save) Save(); return refused;
    }

    private void OnNotice(CampaignNotice notice)
    {
        var ledger = Journal.Ledger;
        void Name(string text)
        {
            int i = ledger.FindLastIndex(l => l.TimeSeconds == State.TimeSeconds && Math.Abs(l.Amount - notice.Amount) < .01);
            if (notice.Amount != 0 && i >= 0) ledger[i] = ledger[i] with { Text = text };
        }
        switch (notice.Kind)
        {
            case NoticeKind.Funds when notice.Amount != 0:
                Journal.Enter(new(State.TimeSeconds, notice.Text.Length > 0 ? notice.Text : _doing.Length > 0 ? _doing : notice.Amount > 0 ? "Income" : "Expenses", notice.Amount,
                    State.Funds));
                break;
            // Money moves before the campaign says what it was for.
            case NoticeKind.MissionAccepted: Name($"Advance: {notice.Text}"); break;
            case NoticeKind.MissionCompleted: Name(notice.Text); break;
            case NoticeKind.MissionFailed: Name($"Penalty: {notice.Text}"); break;
        }
        Noticed?.Invoke(notice);
    }

    /// <summary>Collects what people have said since last time.</summary>
    internal void Hear()
    {
        foreach (var line in Campaign.TakeLines()) { Waiting.Enqueue(line); Journal.Say(new(State.TimeSeconds, line.Speaker, line.Text)); }
    }

    /// <param name="proven">See <see cref="CareerStore.Write"/>.</param>
    internal bool Save(string file = CareerStore.Current, bool proven = false)
    {
        // An older state must not arrive after this one.
        _soon?.Wait(); _soon = null; SaveProblem = _halfway ? "Not saved, because the last decision failed halfway"
            : Attempt(() => _store.Write(this, file, proven));
        if (SaveProblem is not null) FailedSaves++; return SaveProblem is null;
    }
    /// <summary>Not being able to save is bad enough without losing the game over it.</summary>
    private static string? Attempt(Action save)
    {
        try { save(); return null; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string why = $"Could not save, because {SafeFile.Say(ex)}"; Console.Error.WriteLine($"{why}: {ex}");
            if (!SafeFile.IsFileError(ex)) Watchman.Report(ex);
            return why;
        }
    }
    /// <summary>Saves without waiting for the disk, which in the middle of a flight would show.</summary>
    internal Task<Kept> SaveSoon()
    {
        if (_soon is { IsCompleted: false } || _halfway) return Task.FromResult<Kept>(default); string text = "";
        if (Attempt(() => text = _store.Compose(this)) is { } problem) return Task.FromResult(new Kept(true, problem));
        var saving = Task.Run(() => new Kept(true, Attempt(() => _store.Put(Folder, CareerStore.Current, text)))); _soon = saving; return saving;
    }

    /// <summary>See <see cref="IScreen.Keep"/>.</summary>
    internal Kept Keep(bool proven) => new(true, Save(proven: proven) ? null : SaveProblem);

    /// <summary>Lets time pass at the centre.</summary>
    internal void Wait(double seconds) { Campaign.AdvanceTime(seconds); Hear(); }

    // ---- flying ---------------------------------------------------------

    /// <summary>Puts a craft on the pad. The state before it is kept for <see cref="Unlaunch"/>.</summary>
    /// <returns>Why it could not be done, or null; then <see cref="Flight"/> is set.</returns>
    internal string? Launch(FlightRequest request, CraftDesign? design = null)
    {
        if (design is not null) { Journal.LastCraft = design; Journal.LastCrew = [.. request.Crew ?? []]; }
        if (!Save(CareerStore.Launch)) return SaveProblem;
        _store.Remove(Folder, CareerStore.Quick);
        return Do($"Launch of {request.Name}", () => Flight = Campaign.BeginFlight(request));
    }

    internal string? Resume(string vessel)
    {
        _store.Remove(Folder, CareerStore.Launch); _store.Remove(Folder, CareerStore.Quick);
        return Do("", () => Flight = Campaign.ResumeFlight(vessel));
    }

    /// <summary>Whether the state before the current launch is still on file.</summary>
    internal bool CanUnlaunch => Flight is not null && _store.Has(Folder, CareerStore.Launch);

    /// <summary>Undoes the current flight entirely: money, crew, objectives and time are as they were before the launch.</summary>
    internal string? Unlaunch() => Restore(CareerStore.Launch);

    /// <summary>Back to the pad with the same craft, name and crew, as if the flight had never happened.</summary>
    /// <returns>Why it could not be done, or null. When the craft cannot be built again, <see cref="Flight"/> is null and the career stands before the launch.</returns>
    internal string? Relaunch(PartCatalog parts)
    {
        string name = State.Flight?.Vessel ?? ""; string[] crew = [.. State.Flight?.Crew ?? []];
        if (Unlaunch() is { } problem) return problem;
        if (Journal.LastCraft is not { } design) return "The drawings of this craft are gone.";
        try { return Launch(new(parts.Build(design), name, crew), design); }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    /// <summary>Replaces everything with a file of this career. Returns why that failed, or null.</summary>
    internal string? Restore(string file)
    {
        Career other;
        try { other = _store.Read(Campaign.Content.Database, Folder, file); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return ex.Message; }
        Campaign.Noticed -= OnNotice; other.Campaign.Noticed -= other.OnNotice; Campaign = other.Campaign; _halfway = false;
        Journal = other.Journal; Flight = other.Flight; Waiting.Clear(); Campaign.Noticed += OnNotice; Hear(); Save();
        return null;
    }

    internal FlightReport EndFlight() => End(Campaign.EndFlight);
    /// <summary>Lets the craft go to another star. Ask <see cref="Game.Core.Campaigns.Campaign.DepartureProblem"/> first.</summary>
    internal FlightReport Depart() => End(Campaign.Depart);
    private FlightReport End(Func<Game.Core.Flight.FlightSession, FlightReport> how)
    {
        FlightReport? report = null; string name = State.Flight?.Vessel ?? "";
        Do($"Recovery of {name}", () => report = how(Flight!), save: false, refusable: false);
        // The way back is only taken down once there is nothing to go back from.
        Flight = null; if (Save()) { _store.Remove(Folder, CareerStore.Launch); _store.Remove(Folder, CareerStore.Quick); } return report!;
    }

    // ---- small questions the screens share ------------------------------

    /// <summary>True the first time something is looked at.</summary>
    internal bool IsNew(string what) => !Journal.Seen.Contains(what);
    internal void MarkSeen(string what) => Journal.Seen.Add(what);
}
