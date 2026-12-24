using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>Ties a flight to a career: the campaign watches every tick, people talk over the radio, and the
/// drawer gains a page for science and the work in hand.</summary>
/// <remarks>Files: this one is the wiring; CareerFlight.Pages draws.</remarks>
internal sealed partial class CareerFlight : IFlightCompanion
{
    private const double RefreshSeconds = .2;
    private readonly GameServices _services; private readonly Career _career; private readonly FlightScreen _screen; private double _sinceRefresh =
        1; private string? _followed; private bool _closing; private int _failedSaves;
    private Campaign Campaign => _career.Campaign;

    internal CareerFlight(GameServices services, Career career, FlightScreen screen)
    {
        _services = services; _career = career; _screen = screen; screen.Companion = this;
        screen.ReturnToCentre = _ => Leave(); career.Noticed += OnNotice;
        screen.Hud.Programme = new("Science", DrawerHeight, DrawDrawer);
        screen.Hud.Commands = screen.Hud.Commands! with { Remove =
            name => screen.Hud.Notify($"Take the controls of {name} first. Then it can be brought home", Theme.Warning) };
        screen.Hud.Hatch = new(() => Campaign.Berths(screen.Session), (id, to) => Campaign.CrewMoveProblem(screen.Session, id, to), (id, to) => Campaign.MoveCrew(screen.Session, id, to));
        if (Campaign.IsAway) screen.FaceTheSuns(); career.Hear(); Speak(); Refresh();
    }
    public void Dispose() => _career.Noticed -= OnNotice;

    // ---- watching -------------------------------------------------------

    public void Ticked(FlightSession session) { if (_closing) return; Campaign.Observe(session); _screen.Passing = Campaign.Beside; _career.Hear(); Speak(); }
    public void Update(double seconds)
    {
        if (_career.FailedSaves != _failedSaves && _career.SaveProblem is { } problem) _screen.Hud.Notify(problem, Theme.Danger, 10);
        _failedSaves = _career.FailedSaves; _sinceRefresh += seconds; if (_sinceRefresh < RefreshSeconds) return; _sinceRefresh = 0; Refresh();
    }

    private void Speak()
    {
        while (_career.Waiting.TryDequeue(out var line))
            _screen.Hud.Say(new(line.SpeakerName, line.Text, Campaign.Content.Characters.GetValueOrDefault(line.Speaker)?.Role ?? "",
                Character: line.Speaker) { Mood = Speech.MoodOf(Campaign.Content, line.DialogueId), IsFromScript = line.IsFromScript });
    }

    private void OnNotice(CampaignNotice n)
    {
        var hud = _screen.Hud;
        switch (n.Kind)
        {
            case NoticeKind.ObjectiveMet: hud.Notify(n.Text, Theme.Good, 5, Urgency.News); break;
            case NoticeKind.MissionCompleted: hud.Notify($"Done: {n.Text}", Theme.Good, 7, Urgency.News); _services.Audio.Play("sting.triumph"); break;
            case NoticeKind.MissionFailed: hud.Notify($"Not this time: {n.Text}", Theme.Warning, 7, Urgency.News); break;
            case NoticeKind.StrayFound: hud.Notify($"{n.Text} can be passed for {Format.DeltaV(Math.Ceiling(n.Amount))}. " + (_screen.MapOpen ? "It is on the list" : $"The map has it ({hud.KeyOf(GameAction.ToggleMap)})"), Theme.Accent, 9, Urgency.News, "stray"); _screen.Map.ShowStrays(_screen.Session); break;
            case NoticeKind.StrayPassed: hud.Notify($"Passed {n.Text}, {Format.Distance(n.Amount)} away", Theme.Good, 7, Urgency.News, "stray"); break;
            case NoticeKind.ComesPast: hud.Notify($"{n.Text} comes past in {Math.Max(1, Math.Round(n.Amount / 60)):0} minutes. {hud.KeyOf(GameAction.NextCraft)} takes you there", Theme.Accent, 12, Urgency.News, "ship"); break;
            case NoticeKind.Science when n.Text.Length > 0: hud.Notify(n.Text, Theme.Warning, 5, topic: "reading"); break;
            case NoticeKind.Science when n.Amount > 0: hud.Notify($"+{Units.Count(Math.Round(n.Amount, 1))} science", Marks.Science, 4, Urgency.News, "reading"); break;
        }
        _sinceRefresh = 1;
    }

    /// <summary>Missions that can be worked on in flight, the one shown on the instruments first.</summary>
    private IReadOnlyList<Mission> Work()
    {
        var work = Campaign.ActiveMissions.Where(m => m.Objectives.Count > 0).ToArray();
        int Reached(Mission m) => Campaign.Checklist(m.Id).Count(o => !o.Bonus && o.State == ObjectiveState.Done);
        return work.OrderBy(m => m.Id != _followed).ThenBy(m => m.Kind == MissionKind.Contract).ThenByDescending(Reached).ToArray();
    }

    private string? _asked; private StrayWatch? _lookout;
    private void Refresh()
    {
        _screen.Map.Career = Campaign; _screen.Map.LetGo = Campaign.Onward is null ? null : LetGo; if (_lookout != Campaign.Strays) { _lookout = Campaign.Strays; _lookout.Failed += Watchman.Report; }
        var hud = _screen.Hud; var open = Campaign.State.Flight is null ? [] : Campaign.Experiments(_screen.Session).Where(o => o.Blocked.Length == 0 && (o.Value >= .05 || o.Job is not null)).ToArray();
        hud.Readings = open.Length; var wanted = open.FirstOrDefault(o => o.Job is not null); string? asked = wanted is null ? null : wanted.Job + wanted.Experiment.Id;
        // The right place for a reading can be behind the craft in a minute or two, so this does not wait to be noticed.
        if (asked is not null && asked != _asked && hud.Lesson?.Id != "measure")
            hud.Notify($"{wanted!.Job}: the {wanted.Experiment.Name.ToLowerInvariant()} can be taken here. Press {hud.KeyOf(GameAction.Programme)}", Marks.Science, 9, Urgency.News, "measure");
        _asked = asked; hud.Wanted = wanted?.Experiment.Name;
        if (hud.Coach is { } coach) coach.Measurable = hud.Readings > 0;
        if (Work().FirstOrDefault() is not { } mission) { hud.Objectives = []; _screen.Map.Wanted = []; return; }
        hud.ObjectivesTitle = mission.Title; _screen.Map.Wanted = Work().SelectMany(m => m.Bodies.Select(b => (Body: b, Mission: m.Title, Due: Due(m)))).DistinctBy(w => w.Body).ToArray();
        // Parts of a combined goal are listed below it only while they are what matters.
        hud.Objectives = Campaign.Checklist(mission.Id).Where(o => o.Depth <= 1).Select(o =>
        {
            string text = o.Bonus ? $"Extra: {char.ToLowerInvariant(o.Text[0])}{o.Text[1..]}" : o.Text;
            if (o.State == ObjectiveState.Failed) text += " (missed)";
            else if (o is { State: ObjectiveState.Active, Reading.Length: > 0 }) text += $" · {o.Reading}";
            return (text, o.State == ObjectiveState.Done);
        }).ToArray();
    }

    /// <summary>When a mission has to be done, by the flight's own clock. Whole seconds, so that it stays put while time goes by.</summary>
    private double? Due(Mission m) => Campaign.DueDate(m) is { } due ? Math.Floor(_screen.Session.Clock.CurrentSeconds + due - Campaign.State.TimeSeconds + 1e-3) : null;

    // ---- saving and starting over ---------------------------------------

    public void QuickSave()
    {
        if (_screen.Session.Active.Condition == HullCondition.Destroyed)
        {
            _screen.Hud.Notify("There is nothing left to save", Theme.Warning); return;
        }
        if (_career.Save(CareerStore.Quick)) _screen.Hud.Notify("Quicksaved", Theme.Good);
    }
    public void QuickLoad()
    {
        if (!_career.Store.Has(_career.Folder, CareerStore.Quick))
        {
            _screen.Hud.Notify("There is no quicksave of this flight yet", Theme.Warning); return;
        }
        if (_career.Restore(CareerStore.Quick) is { } problem) { _screen.Hud.Notify(problem, Theme.Danger); return; }
        Follow("Quicksave loaded");
    }
    /// <summary>Carries on with whatever flight the career holds after going back in time.</summary>
    private void Follow(string notice)
    {
        if (_career.Flight is not { } session) { CareerFlow.Home(_services, _career); return; }
        _career.Waiting.Clear(); _screen.Resume(session); _screen.Hud.Notify(notice, Theme.Good); Refresh();
    }

    public bool CanRevert => _career.CanUnlaunch;

    /// <summary>Launches once more from the state before the launch, so the campaign goes back together with the craft.</summary>
    public void Revert()
    {
        if (_career.Relaunch(_services.Parts) is { } problem)
        {
            if (_career.Flight is null) CareerFlow.Home(_services, _career); else _screen.Hud.Notify(problem, Theme.Danger); return;
        }
        Follow("Back on the pad");
    }
    public void Abandon()
    {
        if (_career.Unlaunch() is { } problem) { _screen.Hud.Notify(problem, Theme.Danger); return; }
        _career.Waiting.Clear(); CareerFlow.Hangar(_services, _career, _career.Journal.LastCraft);
    }
    public void SaveAndQuit()
    {
        if (_career.Save()) GameFlow.QuitToMenu(_services); else _screen.Overlays.Clear();
    }

    public Kept Keep(bool proven) => _closing ? default : _career.Keep(proven);
    public Task<Kept> KeepSoon() => _closing ? Task.FromResult<Kept>(default) : _career.SaveSoon();
    public IEnumerable<WayOn> WaysOn() => CareerFlow.WaysOn(_services, _career);

    // ---- going home -----------------------------------------------------

    private void Leave()
    {
        var preview = Campaign.PreviewEnd(_screen.Session);
        bool thrownAway = preview.Outcome == FlightOutcome.Destroyed && _screen.Session.Active.Condition != HullCondition.Destroyed;
        if (thrownAway) _screen.Overlays.Push(new ConfirmOverlay("Leave it falling?", preview.Warning, "Leave it", End)); else End();
    }
    private void End()
    {
        _closing = true; CareerFlow.Home(_services, _career, _career.EndFlight());
    }
    /// <summary>To another star, and nobody steers any more.</summary>
    private void LetGo()
    {
        if (Campaign.DepartureProblem(_screen.Session) is { } why) { _screen.Hud.Notify(why, Theme.Warning, 9); return; }
        _closing = true; CareerFlow.Home(_services, _career, _career.Depart());
    }
}
