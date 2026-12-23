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
/// glance flies the craft. Time is top left, systems and objectives top right, staging bottom left and the orbit
/// bottom right. The middle of the screen stays empty. What has to be said is said by <see cref="OneVoice"/>: a short line at the
/// top, and one longer text on the left above the stages. HudLayoutTests looks for panels that cover each other.</remarks>
internal sealed partial class FlightHud(GameServices services)
{
    private const float Margin = 14;
    private double _clock;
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

    internal Calendar CalendarOf(FlightSession session)
    { if (_calendar is null || _calendarOf != session) { _calendar = Calendar.For(session.System, session.World); _calendarOf = session; } return _calendar; }
    internal string KeyOf(GameAction action) => services.Keys.NameOf(action);

    /// <summary>Drops whatever belonged to another flight: a different session means a revert or a loaded save.
    /// Has to happen before anything is said about the new one, or it would be dropped as well.</summary>
    internal void Meet(FlightSession session)
    {
        if (_drawn == session) return;
        if (_drawn is not null) { Hush(); ClosePart(); }
        _advisor.Reset(); _drawn = session; _lost = 0;
    }

    internal void Draw(FlightSession session, bool map, double frameSeconds)
    {
        Meet(session); _clock += frameSeconds; _screen = ImGui.GetIO().DisplaySize; Speak(frameSeconds);
        _advisor.Update(session, session.Paused ? 0 : frameSeconds);
        if (!Visible) return;
        Teach(frameSeconds); _voice.Update(frameSeconds, Standing(), Covered || GiveWay.Held);
        var t = session.Telemetry; var target = session.TargetInfo; if (!map) DrawWorld(session, t, target);
        float below = SideTop = DrawTime(session), side = Side(map), talk = MeasureTalk(); if (talk > 0) talk += 10;
        // The column on the left: the clock, a drawer if one is open, whoever is talking, and the stages.
        float stack = DrawStages(session, t, below + talk + (_drawer == Drawer.None ? 0 : DrawerNeeds), side > 0 ? 0 : 1);
        float floor = DrawTalk(new(Margin, stack - 10), side > 0 ? new(side + Margin, 134) : null);
        DrawDrawer(session, t, new(Margin, below), floor); if (map) MapSideBottom = floor; float right;
        if (map) { right = DrawOrbit(session, t); MapPanelsBottom = right; if (MapStackTop is { } top) right = top; }
        else right = DrawDocking(session, t) ?? DrawTarget(session, target, DrawOrbit(session, t) - 10);
        var (ball, limit, landing) = DrawCluster(session, t, target, map); float centre = _screen.X / 2;
        // On a narrow screen the landing panel reaches over to where the goals are.
        float goals = landing is { } l ? Math.Clamp(_screen.X - Margin - l.Max.X - 8, SystemsWidth, GoalsWidth) : GoalsWidth;
        DrawObjectives(new(_screen.X - Margin, map ? Margin : DrawSystems(session, t) + 10), right - 10, goals);
        DrawBurn(session, new(centre, ball - 12)); DrawLamps(map ? new(centre - 126, _screen.Y - Margin) : new(centre - 146, _screen.Y - Margin - 172 - 6)); if (!map) DrawPartCard(session, t);
        DrawLine(new(centre, (map ? 56 : 16) + TopInset));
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
