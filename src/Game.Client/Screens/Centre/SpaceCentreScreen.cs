using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens.Centre;

/// <summary>Home: the cape outside the window, and the rooms where a career is run.</summary>
/// <remarks>Files: this one is life cycle, time and input; SpaceCentreScreen.Yard draws the outdoors and the bars around everything.
/// Rooms draw themselves between the bars. Decisions go through <see cref="Centre.Career.Do"/>, which also saves.</remarks>
internal sealed partial class SpaceCentreScreen : IScreen
{
    private const float TopHeight = 48, BarHeight = 62, Margin = 12, WidestRoom = 1560;
    private readonly CentreScene _scene; private readonly Toasts _toasts = new(); private readonly Dictionary<Place, Room> _rooms =
        []; private Room? _room; private float _shade, _entered; private double _idleSeconds;
    private readonly Queue<Page> _pages = new(); private Page? _chapter; private bool _opening; private float _cinema;

    internal GameServices Services { get; }
    internal Career Career { get; }
    internal Speech Speech { get; }
    internal OverlayStack Overlays { get; }
    internal CentreScene Scene => _scene;
    internal double Clock { get; private set; }
    internal Place? Inside => _room?.Place;
    internal Page? Chapter => _chapter;
    internal bool Opening => _opening || _chapter is not null;
    /// <summary>Seconds at the career's clock while time is being skipped, otherwise null.</summary>
    internal bool Waiting => _wait is not null;

    internal SpaceCentreScreen(GameServices services, Career career, FlightReport? report = null)
    {
        Services = services; Career = career; Overlays = new(services); Speech = new(services, career);
        _scene = new(services, career); career.Noticed += OnNotice; _funds = new(career.State.Funds);
        _science = new(career.State.Science); _reputation = new(career.State.Reputation);
        Speech.Began += line => { if (_opening && StageOf(line.Speaker) is { } place) _scene.Visit(place); };
        if (career.IsNew("opening")) Begin();
        else { if (report is not null) Arrive(report); Tell(); }
    }

    public string Called => "you were at the space centre";
    public string Details => $"career, act {Career.State.Act}, {Career.Day(Career.State.TimeSeconds)}, {(_room is { } room ? $"in {room.Place}" : "outside")}{(Overlays.Top is { } top ? $", {top.GetType().Name}" : "")}";
    public Kept Keep(bool proven) => Career.Keep(proven);
    public IEnumerable<WayOn> WaysOn() => CareerFlow.WaysOn(Services, Career);

    private int _failedSaves;

    // ---- telling the story ----------------------------------------------

    private void Begin()
    {
        _opening = true; _cinema = 1; _scene.Settle();
        // Somebody who walked out of the welcome speech gets it again.
        if (Career.Waiting.Count == 0) foreach (var l in Career.Journal.Spoken.Take(8))
            if (Career.Campaign.Content.Characters.GetValueOrDefault(l.Speaker) is { } who)
                Career.Waiting.Enqueue(new("welcome", who.Id, who.Name, who.Color, l.Text, 0, 3, false));
        Open(new Chapter(Career.Campaign.Compose("act-1"), "Meridian Space Programme", () =>
        {
            Career.MarkSeen("opening"); Career.MarkSeen("act-1");
        }));
    }

    private void Open(Page page) { Speech.Held = true; if (_chapter is null) _chapter = page; else _pages.Enqueue(page); }

    /// <summary>Shows whatever part of the story has come up and has not been told yet.</summary>
    private void Tell()
    {
        string act = $"act-{Career.State.Act}"; var texts = Career.Campaign.Content.Texts;
        if (Career.State.Flags.ContainsKey("epilogue") && Career.IsNew("epilogue") && texts.ContainsKey("epilogue"))
        {
            Career.MarkSeen("epilogue"); Career.Save(); _scene.Settle();
            Open(new Epilogue(Services, Career, _scene, Career.Campaign.Compose("epilogue"), () => { _scene.Return(); _cinema = 1; }));
        }
        else if (Career.IsNew(act) && texts.ContainsKey(act)) Show(act, Career.Day(Career.State.TimeSeconds));
        void Show(string id, string kicker) { Career.MarkSeen(id); Career.Save(); Open(new Chapter(Career.Campaign.Compose(id), kicker, () => { })); }
    }

    /// <summary>What a flight left behind. Its figures were on the summary already, so only people are heard from here.</summary>
    private void Arrive(FlightReport report)
    {
        if (report.Farewell is { } gone) Open(new FarewellPage(gone, Career.Day(Career.State.TimeSeconds), () => GoTo(gone.Vessel)));
        foreach (var c in report.Crew)
        {
            if (c.Status == CrewStatus.Lost && Career.State.Crew.TryGetValue(c.Id, out var person))
                Open(new Memoriam(person, Career.Day(person.LostAt ?? 0), () => { }));
            if (c.Promoted) _toasts.Add($"{c.Name} has earned a star", Marks.Funds, 6);
        }
        if (report.Lessons > 0) _toasts.Add($"Something was learnt from the wreckage: +{Units.Count(Math.Round(report.Lessons, 1))} science", Marks.Science, 7);
        // Whoever asked for the work speaks first; the others were only waiting for them to finish.
        var chatter = Career.Waiting.ToArray(); Career.Waiting.Clear();
        foreach (var m in report.Entry.Missions.Select(id => Career.Campaign.Find(id) ?? report.Missions.FirstOrDefault(m => m.Id == id))
            .OfType<Mission>())
        {
            var who = Career.Campaign.Content.Characters.GetValueOrDefault(m.Giver); _toasts.Add($"Done: {m.Title}", Theme.Good, 7);
            foreach (string text in m.Debrief)
            {
                Career.Waiting.Enqueue(new("debrief." + m.Id, m.Giver, who?.Name ?? m.Giver, who?.Color ?? "#C8D0D8", text, 0, 3, false));
                Career.Journal.Say(new(Career.State.TimeSeconds, m.Giver, text));
            }
        }
        foreach (var line in chatter) Career.Waiting.Enqueue(line);
    }
    private static Place? StageOf(string speaker) =>
        speaker switch { "okafor" => Place.Office, "varga" => Place.Hangar, "pemberton-ash" => Place.Office, "halloran" => Place.Observatory,
        "rendell" => Place.Crew, _ => null };

    private void OnNotice(CampaignNotice n)
    {
        switch (n.Kind)
        {
            case NoticeKind.MissionCompleted: _toasts.Add($"Done: {n.Text}", Theme.Good, 6); Services.Audio.Play("sting.triumph"); break;
            case NoticeKind.MissionFailed: _toasts.Add($"Out of time: {n.Text}", Theme.Warning, 7); Interrupt($"{n.Text} has run out of time"); break;
            case NoticeKind.Tech: _toasts.Add($"New drawings: {n.Text}", Theme.Good, 5); break;
            case NoticeKind.Crew when n.Amount < 0: Interrupt(null); break;
            case NoticeKind.Crew: _toasts.Add($"{n.Text} has joined the programme", Theme.Good, 5); break;
            // A set that has only just begun has no headline yet, only its id.
            case NoticeKind.Events when n.Text != n.Subject: _toasts.Add(n.Text, Theme.Warning, 9); Interrupt(n.Text); break;
            case NoticeKind.Events: Interrupt("Something is happening. The observatory has the details"); break;
            case NoticeKind.Funds when n.Amount == 0: _toasts.Add(n.Text, Theme.Warning, 8); Interrupt(n.Text); break;
            case NoticeKind.Funds when Waiting:
                _toasts.Add($"{(n.Text.Length > 0 ? n.Text : n.Amount > 0 ? "Received" : "Paid")}: {(n.Amount < 0 ? "−" : "+")}{Career.Money(Math.Abs(n.Amount))}", Marks.Funds, 5);
                break;
        }
    }
    internal void Toast(string text, Vector4? color = null, double seconds = 5) => _toasts.Add(text, color, seconds);
    /// <summary>Runs a decision; a refusal becomes a notice. Returns true when it went through.</summary>
    internal bool Do(string what, Action action)
    {
        if (Career.Do(what, action) is { } refused) { Services.Audio.PlayUi(UiSound.Error); _toasts.Add(refused, Theme.Warning, 6); return false; }
        Tell(); return true;
    }

    // ---- going places ---------------------------------------------------

    internal Room? Here => _room;
    internal void Open(Place place, string? mission = null)
    {
        if (_opening) return;
        if (_room?.Place != place)
        {
            _room?.Left(); _room = _rooms.TryGetValue(place, out var known) ? known : _rooms[place] = Make(place); _entered = 0; (_room as CrewRoom)?.Greet(); _scene.Visit(place); Focus.Opened(); if (_room.First is { } first) Focus.Want(first);
        }
        if (mission is not null) (_room as MissionRoom)?.Select(mission);
    }
    private Room Make(Place place) => place switch
    {
        Place.Missions => new MissionRoom(this), Place.Hangar => new DrawingOffice(this), Place.Research => new ResearchRoom(this),
        Place.Crew => new CrewRoom(this), Place.Observatory => new ObservatoryRoom(this), _ => new OfficeRoom(this),
    };
    internal T? RoomOf<T>() where T : Room => _room as T;
    internal void GoOutside() { if (_room is null) return; _room.Left(); _room = null; _scene.Visit(null); Services.Audio.PlayUi(UiSound.Back); }

    /// <summary>Takes the controls of a craft that is out there.</summary>
    internal void GoTo(string vessel) { if (Career.Resume(vessel) is { } problem) Toast(problem, Theme.Warning); else Fly(); }
    /// <summary>Leaves for a flight that <see cref="Centre.Career.Flight"/> already holds.</summary>
    internal void Fly() { Speech.Clear(); Services.App.Show(CareerFlow.FlightScreenFor(Services, Career)); }

    // ---- time -----------------------------------------------------------

    private sealed record Wait(double From, double To, double RealSeconds,
        bool Sweep, string? Reached) { internal double Age; internal bool Stopped; internal string? Why; }
    private Wait? _wait;

    /// <summary>Lets time run to a moment, quickly, stopping early when something happens.</summary>
    internal void WaitUntil(double time)
    {
        if (_wait is not null || !(time > Career.State.TimeSeconds)) return;
        // Nobody sleeps through a date in the diary.
        var stop = Career.Campaign.Agenda.FirstOrDefault(e => e.Kind is AgendaKind.Story or AgendaKind.Opening); string? reached = null;
        if (stop is not null && stop.AtSeconds < time)
        { time = stop.AtSeconds + 1; reached = stop.Kind == AgendaKind.Story ? $"This is the day: {stop.Text}" : $"{stop.Text} can begin"; }
        double span = time - Career.State.TimeSeconds, day = Career.Calendar.DaySeconds;
        _wait = new(Career.State.TimeSeconds, time, span < day * 1.3 ? 1.6 + span / day * 1.6 : 2.6, span < day * 1.3, reached);
        Services.Audio.PlayUi(UiSound.Confirm);
    }
    private void Interrupt(string? why) { if (_wait is { } w) { w.Stopped = true; w.Why ??= why; } }

    private void PassTime(double seconds)
    {
        if (_wait is { } w)
        {
            w.Age += seconds;
            double t = Math.Clamp(w.Age / w.RealSeconds, 0, 1), eased = t * t * (3 - 2 * t),
                target = t >= 1 ? w.To : w.From + (w.To - w.From) * eased;
            Career.Wait(Math.Max(0, target - Career.State.TimeSeconds));
            if (w.Sweep) _scene.ShowTime(Career.State.TimeSeconds);
            if (t < 1 && !w.Stopped) return;
            _wait = null; _scene.ShowTime(Career.State.TimeSeconds, settled: true); Career.Save();
            string? why = w.Why ?? (w.Stopped ? null : w.Reached);
            _toasts.Add(why ?? Career.Day(Career.State.TimeSeconds), why is null ? Theme.Dim : Theme.Accent, why is null ? 3 : 8);
            Tell(); return;
        }
        // The clock on the wall runs while nobody is deep in anything; otherwise the day waits.
        if (Services.IsCapture || _room is not null || Overlays.Any || Opening) return;
        _idleSeconds += seconds; if (_idleSeconds < 10) return; Career.Wait(_idleSeconds); _idleSeconds = 0; _scene.ShowTime(Career.State.TimeSeconds);
    }
    internal double NextMorning => _scene.NextMorning(Career.State.TimeSeconds, Career.Calendar.DaySeconds);

    // ---- each frame -----------------------------------------------------

    public void Update(double seconds)
    {
        if (Career.FailedSaves != _failedSaves && Career.SaveProblem is { } problem) _toasts.Add(problem, Theme.Danger, 10); _failedSaves = Career.FailedSaves;
        Clock += seconds; PassTime(seconds); _scene.Update(seconds); _chapter?.Update(seconds, Services);
        Speech.Update(seconds); _room?.Update(seconds);
        if (_chapter is { Finished: true })
        {
            _chapter.Finish(); _chapter = _pages.Count > 0 ? _pages.Dequeue() : null; if (_chapter is null) Speech.Held = false;
        }
        if (_opening && _chapter is null && !Speech.Held && !Speech.Busy) { _opening = false; _scene.Visit(null); Career.Save(); }
        float step = (float)seconds; _cinema = Approach(_cinema, _opening ? 1 : 0, step * 1.8f);
        _shade = Approach(_shade, _room is not null ? 1 : 0, step * 2.4f);
        _entered = Math.Min(1, _entered + step * 3);
        Services.Audio.SetMood(_chapter is not null ? "meridian" : _room?.Mood ?? "meridian", _chapter?.HasScene == true ? .55 : _room is null ? .35 : .25);
        _funds.Update(Career.State.Funds, seconds); _science.Update(Career.State.Science, seconds);
        _reputation.Update(Career.State.Reputation, seconds);
    }
    private static float Approach(float value, float target, float step) =>
        value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);

    public void Render(double alpha)
    {
        if (_chapter is { HasScene: true }) _chapter.DrawScene(); else if (_room is { HasScene: true } own && _shade > .5f) own.DrawScene(0); else _scene.Draw();
    }

    public void KeyDown(Key key)
    {
        if (Overlays.KeyDown(key)) return;
        if (_chapter is not null) { if (key is Key.Escape) _chapter.Skip(); else if (key is Key.Space or Key.Enter or Key.KeypadEnter) _chapter.Next(); return; }
        if (key is Key.Space && Speech.Current is not null) { Speech.Next(); return; }
        if (_opening) { if (key is Key.Escape or Key.Enter) Speech.SkipAll(); return; }
        if (_wait is not null) { if (key is Key.Escape or Key.Space) Interrupt(null); return; }
        if (_room?.KeyDown(key) == true) return;
        if (key is >= Key.Number1 and <= Key.Number6) { Open((Place)(key - Key.Number1)); Services.Audio.PlayUi(UiSound.Click); return; }
        switch (key)
        {
            case Key.Escape: if (_room is not null) GoOutside(); else Overlays.Push(new CentreMenu(this)); break;
            case Key.M when _room is null: WaitUntil(NextMorning); break;
            case Key.T when _room is null: Overlays.Push(new WaitOverlay(this)); break;
            case Key.L: Overlays.Push(new LogOverlay(Career)); break;
        }
    }

    public void Dispose()
    {
        Career.Noticed -= OnNotice; _room?.Left();
        foreach (var room in _rooms.Values) (room as IDisposable)?.Dispose();
        Overlays.Clear(); Services.Audio.StopComms(); Kit.KeyboardNavigation(false); _scene.Dispose();
    }
}
