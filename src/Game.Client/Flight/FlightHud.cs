using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>One line of dialogue or radio traffic.</summary>
/// <param name="Role">Shown beside the name, e.g. "Flight Director".</param>
/// <param name="Portrait">Whose face to show when it is not <paramref name="Character"/>'s; strangers get their initials.</param>
/// <param name="Seconds">How long it stays; 0 picks a comfortable reading time.</param>
internal sealed record CommsMessage(string Speaker, string Text, string Role = "", string? Portrait = null, double Seconds = 0, string? Character = null)
{
    internal Expression Mood { get; init; }
    /// <summary>It waits behind what the game's own people have to say.</summary>
    internal bool IsFromScript { get; init; }
}

/// <summary>What the HUD asks of the screen that hosts it: anything that leaves the flight or needs a question first.</summary>
internal sealed record HudCommands(Action ShowSummary, Action Recover, Action<string> Remove);

/// <summary>In-flight instruments. Reads telemetry only; commands go back through the session.</summary>
/// <remarks>Layout: attitude, speed and altitude sit together at the bottom centre so that one
/// glance flies the craft. Time is top left, systems and objectives top right, staging bottom left and the orbit
/// bottom right. The middle of the screen stays empty. What has to be said is said by <see cref="OneVoice"/>: a short line at the
/// top, and one longer text on the left above the stages. HudLayoutTests looks for panels that cover each other.</remarks>
internal sealed partial class FlightHud(GameServices services)
{
    private const float Margin = 14;
    private double _clock; private float _seconds; private readonly FlightPhases _phases = new(); private double _goalsNew; private (string, int, int)? _goalsSeen;
    /// <summary>How much of each instrument is on the screen.</summary>
    internal Instruments Panels { get; } = new(services.Settings);
    /// <summary>The part of the flight the instruments are set for.</summary>
    internal FlightPhase Phase => _phases.Current;
    private bool? _radar; private Calendar? _calendar; private FlightSession? _calendarOf, _drawn; private Vector2 _screen;

    internal bool Visible { get; set; } = true;
    /// <summary>Tracker lines supplied by the mission or campaign; hidden while empty.</summary>
    internal IReadOnlyList<(string Text, bool Done)> Objectives { get; set; } = [];
    internal string ObjectivesTitle { get; set; } = "Objectives";
    internal FlightCoach? Coach { get; set; }
    internal HudCommands? Commands { get; set; }
    /// <summary>The camera looking at the craft, for marks in the scene; null while the map is open.</summary>
    internal MapProjection? World { get; set; }
    /// <summary>The moment that picture shows, as a fraction of a tick, so that marks sit on what they point at.</summary>
    internal double Alpha { get; set; } = 1;
    /// <summary>Set while the map's burn editor is open; it shows the same numbers as the burn strip.</summary>
    internal bool Planning { get; set; }
    /// <summary>Set while the map's trip panel is open; it names the burn, its size and its time, and has the same button.</summary>
    internal bool BurnTold { get; set; }
    /// <summary>Room something else needs at the top centre; toasts move down by it.</summary>
    internal float TopInset { get; set; }
    /// <summary>Width the map's own panel takes on the left below the clock; staging folds up to make room for it.</summary>
    internal float MapSide { get; set; }
    /// <summary>Height of what the map has under its first button while the panel is closed.</summary>
    internal float MapButtons { get; set; }
    /// <summary>Gentle controls for docking and landing: the screen scales stick input by this.</summary>
    internal bool FineControl { get; set; }

    /// <summary>Set while a menu or summary lies over the instruments; notices then stay underneath it.</summary>
    internal bool Covered { get; set; }

    internal Calendar CalendarOf(FlightSession session)
    { if (_calendar is null || _calendarOf != session) { _calendar = Calendar.For(session.System, session.World); _calendarOf = session; } return _calendar; }
    internal string KeyOf(GameAction action) => services.Keys.NameOf(action);

    /// <summary>Drops whatever belonged to another flight: a different session means a revert or a loaded save.
    /// Has to happen before anything is said about the new one, or it would be dropped as well.</summary>
    internal void Meet(FlightSession session)
    {
        if (_drawn == session) return;
        if (_drawn is not null) { Hush(); ClosePart(); }
        _advisor.Reset(); _drawn = session; _lost = 0; _phases.Reset(); Panels.Reset(); _goalsSeen = null; _goalsNew = 0; _goalsTop = null;
    }

    internal void Draw(FlightSession session, bool map, double frameSeconds)
    {
        Meet(session); _clock += frameSeconds; _screen = ImGui.GetIO().DisplaySize; Speak(frameSeconds);
        _advisor.Update(session, session.Paused ? 0 : frameSeconds);
        if (!Visible) return;
        Teach(frameSeconds); _voice.Update(frameSeconds, Standing(), Covered || GiveWay.Held); _seconds = (float)frameSeconds;
        var t = session.Telemetry; Observe(session, t, map, frameSeconds); var target = session.TargetInfo; if (!map) DrawWorld(session, t, target);
        float below = SideTop = DrawTime(session), side = Side(map), talk = MeasureTalk(); if (talk > 0) talk += 10;
        // The column on the left: the clock, a drawer if one is open, whoever is talking, and the stages.
        float stack = DrawStages(session, t, below + talk + (_drawer == Drawer.None ? 0 : DrawerNeeds), side > 0 ? 0 : 1);
        // In a small window the wings of the ball reach under it.
        float low = Margin + TalkWidth + 8 > _screen.X / 2 - 138 - WingWidth && !map ? _screen.Y - Margin - 172 - 8 : stack - 10, floor = DrawTalk(new(Margin, Math.Min(stack - 10, low)), side > 0 ? new(side + Margin, 134) : null);
        DrawDrawer(session, t, new(Margin, below), floor); if (map) MapSideBottom = floor; float right;
        if (map) { right = DrawOrbit(session, t); MapPanelsBottom = right; if (MapStackTop is { } top) right = top; }
        else right = DrawDocking(session, t) ?? DrawTarget(session, target, DrawOrbit(session, t) - 10);
        var landing = DrawCluster(session, t, target, map); float centre = _screen.X / 2;
        // On a narrow screen the landing panel reaches over to where the goals are.
        float goals = landing is { } l ? Math.Clamp(_screen.X - Margin - l.Max.X - 8, SystemsWidth, GoalsWidth) : GoalsWidth;
        DrawObjectives(new(_screen.X - Margin, map ? Margin : DrawSystems(t) + 8), right - 10, goals);
        // Beside the ball, where it covers neither the craft nor the lines of the map.
        DrawBurn(session, map ? new(centre + 126, _screen.Y - Margin) : new(centre + 138, landing is { } pad ? pad.Min.Y - 8 : (Panels.Shown(Instrument.Altitude) > 0 ? _wingTop : _screen.Y - Margin - 32) - 8)); DrawLamps(map ? new(centre - 126, _screen.Y - Margin) : new(centre - 146, _speedTop - 6)); if (!map) DrawPartCard(session, t);
        DrawLine(new(centre, (map ? 56 : 16) + TopInset)); Panels.End();
    }

    /// <summary>Finds out what this moment asks of the instruments.</summary>
    private void Observe(FlightSession session, FlightTelemetry t, bool map, double seconds)
    {
        _phases.Update(session, session.Paused ? 0 : seconds); var phase = _phases.Current; ReadStageButton(session, t); Stores(session, t, phase); Lamps(session, t); var goals = (ObjectivesTitle, Objectives.Count, Objectives.Count(o => o.Done));
        if (_goalsSeen is { } seen && seen != goals && Objectives.Count > 0) _goalsNew = 7; else if (!Covered) _goalsNew -= seconds; _goalsSeen = goals;
        if (Coach is { } coach) coach.OpensInstruments |= services.Settings.Instruments == HowMuch.Full || Panels.Everything || Panels.Hands || Enum.GetValues<Instrument>().Any(i => i != Instrument.Ball && Panels.Asked(i));
        bool soon = session.Maneuver is { } m && (Soon(session, m) || session.Active.Engines.Count > 0 && t.ThrustNewtons > 0);
        Panels.Begin(new(phase, map, Planning, map && (t.ThrustNewtons > 0 || soon || phase is FlightPhase.Ascent or FlightPhase.Descent or FlightPhase.Landing), _stageDue || session.EnginesOff && t.Throttle > 0, session.Active.Engines.Count > 0 || session.Stages.Count > 1,
            _stores.Any(s => s.Matters) || _lamps.Any(l => l.Matters), _goalsNew > 0, Readings > 0, soon, session.Paused || session.RequestedWarp > 1, Lesson?.Id), seconds, !Covered && !GiveWay.Held && !GiveWay.Aiming(ImGui.GetIO().MousePos));
    }

    // ---- the frame of an instrument ----------------------------------------

    private float _wingTop, _speedTop;
    /// <summary>Opens the glass an instrument stands on: thin while it shows only what matters, and with a name and a pin when all of it is there.</summary>
    private Canvas Open(Instrument what, string id, Vector2 min, Vector2 size, string? title = null)
    {
        if (what == Instrument.Altitude) _wingTop = min.Y; else if (what == Instrument.Speed) _speedTop = min.Y;
        bool full = Panels.Of(what) == Extent.Full; Panels.At(what, min, size); Kit.Faded = Panels.Shown(what); Kit.Inert = Panels.Under(what); return Kit.BeginPanel(id, min, size, full ? title : null, opacity: full ? 1 : .84f);
    }
    /// <summary>Closes it. Whatever was only opened for a look can be kept open with the pin in its corner.</summary>
    private void Shut(Instrument what, bool pin = true)
    {
        if (pin && Panels.Under(what) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Keep(what, true);
        if (pin && Panels.Asked(what) && Panels.Of(what) == Extent.Full)
        {
            var at = ImGui.GetWindowPos() + new Vector2(ImGui.GetWindowWidth() - 27, 5); bool on = Panels.Pinned(what);
            if (Kit.Hit("pin" + what, at, new(22, 22), out _, out float glow, on ? "Let it step back again" : "Keep it open", minor: true)) Keep(what, !on);
            Icons.Draw(Canvas.Window, Icon.Pin, at + new Vector2(11, 11), 6, Theme.Color(on ? Theme.Accent : Theme.Mix(Theme.Faint, Theme.Text, glow)), 1.3f);
        }
        Kit.EndPanel(); Kit.Faded = 1; Kit.Inert = false;
    }
    private void Keep(Instrument what, bool on) { if (Panels.Pinned(what) == on) return; Panels.Pin(what, on); if (!services.IsCapture) services.Settings.Save(); }
    /// <summary>What is left of an instrument that has stepped back: a small sign at its place. The pointer opens it.</summary>
    private void Mark(Instrument what, Vector2 min, Icon icon, float shown)
    {
        min = Canvas.Snap(min); var size = new Vector2(24); if (Panels.Gone(what)) Panels.At(what, min, size); Theme.Strength = shown * GiveWay.Strength("mark" + what, min, size); if (what == Instrument.Speed) _speedTop = min.Y;
        var canvas = Canvas.Background; Kit.Lay("mark", min, min + size); canvas.Disc(min + size / 2, 12, Theme.Color(new Vector4(.03f, .047f, .078f, .4f))); Icons.Draw(canvas, icon, min + size / 2, 6.5f, Theme.Color(Theme.Text, .6f), 1.3f); Theme.Strength = 1;
    }
    /// <summary>Where the column on the left may begin, under the clock and whatever it has to explain.</summary>
    internal float SideTop { get; private set; } = 92;
    /// <summary>Top edge of what the map has put above the orbit panel, if anything.</summary>
    internal float? MapStackTop { get; set; }
    /// <summary>Top edge of the orbit panel; the map stacks its own panels above it.</summary>
    internal float? MapPanelsBottom { get; private set; }
    /// <summary>How far down the map's panel on the left may reach.</summary>
    internal float MapSideBottom { get; private set; } = 480;
    private float Side(bool map) => map ? MapSide : 0;

    internal static string Initials(string name)
    {
        string letters = "";
        foreach (string w in name.Split(' ', '-')) if (letters.Length < 2 && w.Length > 1 && !w.EndsWith('.')) letters += char.ToUpperInvariant(w[0]);
        return letters;
    }
}
