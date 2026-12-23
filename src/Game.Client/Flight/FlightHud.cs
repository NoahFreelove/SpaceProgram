using System;
using System.Collections.Generic;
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
}

/// <summary>What the HUD asks of the screen that hosts it: anything that leaves the flight or needs a question first.</summary>
internal sealed record HudCommands(Action ShowSummary, Action Recover, Action<string> Remove);

/// <summary>In-flight instruments. Reads telemetry only; commands go back through the session.</summary>
/// <remarks>Layout: attitude, speed and altitude sit together at the bottom centre so that one
/// glance flies the craft, with warnings just above them. Time is top left, systems and objectives
/// top right, staging bottom left and the orbit bottom right. The middle of the screen stays empty.
/// In a small window the passing things give way: a message steps aside for somebody talking or waits its turn,
/// a lesson waits, lamps and goals that do not fit are left out. HudLayoutTests looks for panels that cover each other.</remarks>
internal sealed partial class FlightHud(GameServices services)
{
    private const float Margin = 14;
    private readonly Toasts _toasts = new(); private readonly Queue<CommsMessage> _comms = new();
    private CommsMessage? _speaking; private double _spoken, _clock;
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

    /// <summary>Queues dialogue. Lines play one after another and never cover the instruments.</summary>
    internal void Say(CommsMessage message) => _comms.Enqueue(message);
    internal void Notify(string text, Vector4? color = null, double seconds = 4) => _toasts.Add(text, color, seconds);

    internal Calendar CalendarOf(FlightSession session)
    { if (_calendar is null || _calendarOf != session) { _calendar = Calendar.For(session.System, session.World); _calendarOf = session; } return _calendar; }
    internal string KeyOf(GameAction action) => services.Keys.NameOf(action);

    /// <summary>Drops whatever belonged to another flight: a different session means a revert or a loaded save.
    /// Has to happen before anything is said about the new one, or it would be dropped as well.</summary>
    internal void Meet(FlightSession session)
    {
        if (_drawn == session) return;
        if (_drawn is not null) { _toasts.Clear(); _comms.Clear(); _speaking = null; _spoken = 0; ClosePart(); }
        _advisor.Reset(); _drawn = session; _lost = 0;
    }

    internal void Draw(FlightSession session, bool map, double frameSeconds)
    {
        Meet(session); _clock += frameSeconds; _screen = ImGui.GetIO().DisplaySize; Speak(frameSeconds);
        _advisor.Update(session, session.Paused ? 0 : frameSeconds);
        if (!Visible) return;
        var t = session.Telemetry; var target = session.TargetInfo; if (!map) DrawWorld(session, t, target);
        float below = SideTop = DrawTime(session, frameSeconds);
        float stack = DrawStages(session, t, below + (_drawer == Drawer.None ? 0 : DrawerNeeds), Side(map) > 0 ? 0 : 1);
        float side = Math.Max(DrawDrawer(session, t, new(Margin, below), stack - 10), Side(map) + Margin); if (map) MapSideBottom = stack - 10;
        DrawComms(new(side, map && side <= Margin ? below + 24 + MapButtons : below)); float right;
        if (map) { right = DrawOrbit(session, t); MapPanelsBottom = right; if (MapStackTop is { } top) right = top; }
        else right = DrawDocking(session, t) ?? DrawTarget(session, target, DrawOrbit(session, t) - 10);
        var (ball, limit, landing) = DrawCluster(session, t, target, map); float centre = _screen.X / 2;
        // On a narrow screen the landing panel reaches over to where the goals are.
        float goals = landing is { } l ? Math.Clamp(_screen.X - Margin - l.Max.X - 8, SystemsWidth, GoalsWidth) : GoalsWidth;
        DrawObjectives(new(_screen.X - Margin, map ? Margin : DrawSystems(session, t) + 10), right - 10, goals);
        float y = DrawBurn(session, new(centre, ball - 12)); y = DrawAdvice(new(centre, y), side, limit); y = DrawHint(new(centre, y), limit);
        if (!map) DrawPartCard(session, t);
        _toasts.Draw(Covered ? Canvas.Background : Canvas.Foreground, new(centre, (map ? 56 : 16) + TopInset), frameSeconds,
            y - 4, _screen.X - Margin - GoalsWidth - 8, _speech);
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

    // ---- dialogue, left -------------------------------------------------

    private void Speak(double frameSeconds)
    {
        _spoken += frameSeconds; if (_speaking is not null && _spoken > Duration(_speaking)) _speaking = null;
        if (_speaking is not null || !_comms.TryDequeue(out var next)) return;
        _speaking = next; _spoken = 0;
        if (next.Character is null) { services.Audio.PlayUi(UiSound.Notify); return; }
        // The caption outlasts the voice, so a slow reader is not chased off by a fast talker.
        double voice = services.Audio.PlayComms(next.Character, next.Text);
        _speaking = next with { Seconds = Math.Max(Duration(next), voice + 1.2) };
    }
    /// <summary>Where somebody's words are on the screen, while there are any.</summary>
    private (Vector2 Min, Vector2 Max)? _speech;
    private bool CoversSpeech(Vector2 min, Vector2 max) => _speech is { } s && min.X < s.Max.X + 8 && max.X > s.Min.X - 8 && min.Y < s.Max.Y + 8 && max.Y > s.Min.Y - 8;
    private static double Duration(CommsMessage m) => m.Seconds > 0 ? m.Seconds : Math.Clamp(2.5 + m.Text.Length * .06, 4, 14);

    private void DrawComms(Vector2 min)
    {
        _speech = null; if (_speaking is not { } m) return;
        const float width = 388; var lines = Fonts.Body.Wrap(m.Text, width - 98); float height = Math.Max(84, 42 + lines.Count * 19);
        float opacity = (float)Math.Min(Math.Clamp(_spoken / .25, 0, 1), Math.Clamp((Duration(m) - _spoken) / .4, 0, 1));
        min.Y += 18; _speech = (min, min + new Vector2(width, height)); min.X -= (1 - opacity) * 14;
        var canvas = Kit.BeginPanel("comms", min, new(width, height), opacity: opacity); Vector2 face = min + new Vector2(12, 12), box = new(60, 60);
        if ((m.Portrait ?? m.Character) is { } who && Portrait.Known(who))
            Portrait.Draw(canvas, face, box.X, who, new(m.Mood, _clock, _spoken < m.Text.Length / 34.0 ? Portrait.Talking(_spoken) : 0), opacity);
        else
        {
            canvas.Gradient(face, face + box, new(.19f, .26f, .35f, opacity), new(.09f, .125f, .18f, opacity), 4);
            canvas.Text(Fonts.Number, face + box / 2, Initials(m.Speaker), Theme.Color(Theme.Accent, opacity), new(.5f, .5f));
        }
        canvas.Outline(face, face + box, Theme.Color(Theme.Line, opacity), 4);
        float x = min.X + 86, end = canvas.Text(Fonts.Strong, new(x, min.Y + 15), m.Speaker, Theme.Color(Theme.Accent, opacity));
        if (m.Role.Length > 0) canvas.Text(Fonts.Small, new(end + 8, min.Y + 15 + Fonts.Strong.CapHeight), m.Role, Theme.Color(Theme.Dim, opacity), new(0, 1));
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Body, new(x, min.Y + 36 + i * 19), lines[i], Theme.Color(Theme.Text, opacity));
        if (Kit.Hit("skip", min, new(width, height), out _, out _, "I have heard it")) { _spoken = Math.Max(_spoken, Duration(m) - .4); services.Audio.StopComms(); }
        Kit.EndPanel();
    }
    internal static string Initials(string name)
    {
        string letters = "";
        foreach (string w in name.Split(' ', '-')) if (letters.Length < 2 && w.Length > 1 && !w.EndsWith('.')) letters += char.ToUpperInvariant(w[0]);
        return letters;
    }
}
