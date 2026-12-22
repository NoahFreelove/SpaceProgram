using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Sim;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>One line of dialogue or radio traffic.</summary>
/// <param name="Role">Shown beside the name, e.g. "Flight Director".</param>
/// <param name="Portrait">Reserved for a portrait asset; initials are drawn until there is one.</param>
/// <param name="Seconds">How long it stays; 0 picks a comfortable reading time.</param>
internal sealed record CommsMessage(string Speaker, string Text, string Role = "", string? Portrait = null, double Seconds = 0, string? Character = null);

/// <summary>In-flight instruments. Reads telemetry only; commands go back through the session.</summary>
/// <remarks>Layout: attitude, speed and altitude sit together at the bottom centre so that one
/// glance flies the craft. Time is top left, resources and objectives top right, staging bottom
/// left and the orbit bottom right. The middle of the screen stays empty.</remarks>
internal sealed partial class FlightHud(GameServices services)
{
    private const float Margin = 14;
    private readonly Toasts _toasts = new(); private readonly Queue<CommsMessage> _comms = new(); private CommsMessage? _speaking; private double _spoken, _clock;
    private bool _radar; private Calendar? _calendar; private FlightSession? _calendarOf; private Vector2 _screen;

    internal bool Visible { get; set; } = true;
    /// <summary>Tracker lines supplied by the mission or campaign; hidden while empty.</summary>
    internal IReadOnlyList<(string Text, bool Done)> Objectives { get; set; } = [];
    internal string ObjectivesTitle { get; set; } = "Objectives";
    internal FlightCoach? Coach { get; set; }

    /// <summary>Set while the map's burn editor is open; it shows the same numbers as the burn strip.</summary>
    internal bool Planning { get; set; }
    /// <summary>Room something else needs at the top centre; toasts move down by it.</summary>
    internal float TopInset { get; set; }

    /// <summary>Queues dialogue. Lines play one after another and never cover the instruments.</summary>
    internal void Say(CommsMessage message) => _comms.Enqueue(message);
    internal void Notify(string text, Vector4? color = null, double seconds = 4) => _toasts.Add(text, color, seconds);

    internal void On(FlightEvent e)
    {
        Coach?.On(e);
        Vector4? color = e.Kind switch
        {
            FlightEventKind.Destroyed or FlightEventKind.Overheating or FlightEventKind.PartFailed => Theme.Danger, FlightEventKind.Damaged or FlightEventKind.Flameout => Theme.Warning,
            FlightEventKind.OrbitReached or FlightEventKind.ManeuverComplete or FlightEventKind.ScienceCollected => Theme.Good, FlightEventKind.WorldEvent or FlightEventKind.BodyImpact => Theme.Accent, _ => Theme.Dim,
        };
        // The warp control and engine gauges already show these.
        if (e.Kind is FlightEventKind.WarpChanged or FlightEventKind.Ignition or FlightEventKind.Shutdown || string.IsNullOrEmpty(e.Message)) return;
        _toasts.Add(e.Message, color, color == Theme.Dim ? 3 : 5);
    }

    internal Calendar CalendarOf(FlightSession session)
    { if (_calendar is null || _calendarOf != session) { _calendar = Calendar.For(session.System, session.World); _calendarOf = session; } return _calendar; }

    internal void Draw(FlightSession session, bool map, double frameSeconds)
    {
        _clock += frameSeconds; _screen = ImGui.GetIO().DisplaySize; Speak(frameSeconds);
        if (!Visible) return;
        var t = session.Telemetry; var target = session.TargetInfo;
        DrawTime(session); const float left = Margin + 66 + 12; DrawComms(new(Margin, left));
        DrawObjectives(new(_screen.X - Margin, map ? Margin : DrawResources(session, t) + 10));
        DrawStages(session, t); float top = DrawOrbit(session, t); if (map) MapPanelsBottom = top;
        float ball = DrawCluster(session, t, target, map); float y = DrawBurn(session, new(_screen.X / 2, ball - 12)); y = DrawAlerts(session, t, new(_screen.X / 2, y)); DrawHint(session, new(_screen.X / 2, y));
        _toasts.Draw(Canvas.Foreground, new(_screen.X / 2, (map ? 56 : 16) + TopInset), frameSeconds);
    }
    /// <summary>Top edge of the orbit panel; the map stacks its own panels above it.</summary>
    internal float MapPanelsBottom { get; private set; } = 700;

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
    private static double Duration(CommsMessage m) => m.Seconds > 0 ? m.Seconds : Math.Clamp(2.5 + m.Text.Length * .06, 4, 14);

    // ---- time and warp --------------------------------------------------

    private void DrawTime(FlightSession session)
    {
        var size = new Vector2(272, 66); var canvas = Kit.BeginPanel("time", new(Margin, Margin), size); var at = new Vector2(Margin + 14, Margin + 13); var calendar = CalendarOf(session);
        canvas.Text(Fonts.Number, at, calendar.Elapsed(session.MissionSeconds), Theme.Color(session.Paused ? Theme.Dim : Theme.Text));
        if (Kit.Hit("pause", new(Margin + size.X - 38, Margin + 7), new(28, 24), out _, out float glow, session.Paused ? "Resume time" : "Pause time")) session.Paused = !session.Paused;
        Icons.Draw(canvas, session.Paused ? Icon.Play : Icon.Pause, new(Margin + size.X - 24, Margin + 20), 7, Theme.Color(session.Paused ? Theme.Accent : Theme.Mix(Theme.Dim, Theme.Text, glow)));

        long wanted = session.RequestedWarp, actual = session.Paused ? 0 : session.AppliedWarp; var (limit, reason) = session.WarpLimit; float x = at.X - 3, y = at.Y + 30; const float step = 15;
        for (int i = 0; i < FlightSession.WarpSteps.Count; i++, x += step)
        {
            long factor = FlightSession.WarpSteps[i]; bool allowed = factor <= limit;
            if (Kit.Hit("warp" + i, new(x, y - 8), new(step, 18), out bool hot, out glow)) { session.CancelWarp(); session.RequestedWarp = factor; }
            if (hot) Kit.Tooltip(allowed ? $"Warp {Format.Warp(factor)}" : $"Warp {Format.Warp(factor)}: limited to {Format.Warp(limit)} while {Because(reason)}");
            bool on = factor <= wanted && !session.Paused; var color = on ? factor <= Math.Max(1, actual) ? Theme.Accent : Theme.Warning : allowed ? Theme.Faint : Theme.Faint with { W = .35f }; uint ink = Theme.Color(Theme.Mix(color, Theme.Text, glow * .6f));
            Vector2 a = new(x + 3, y - 5), b = new(x + 12, y + 1), c = new(x + 3, y + 7); if (on) canvas.Triangle(a, b, c, ink); else canvas.TriangleOutline(a, b, c, ink, 1.1f);
        }
        string state = session.Paused ? "Paused" : session.WarpTarget is { } target ? $"{Format.Warp(Math.Max(1, actual))} · {calendar.Duration(session.Clock.ToSeconds(new(target)) - session.Clock.CurrentSeconds)}" : Format.Warp(Math.Max(1, actual));
        canvas.Text(Fonts.Strong, new(Margin + size.X - 14, y + 1), state, Theme.Color(session.Paused || actual > 1 ? Theme.Accent : Theme.Dim), new(1, .5f)); Kit.EndPanel();

        if (wanted > 1 && reason is not null && wanted >= limit || wanted > 1 && actual > 0 && actual < wanted)
        {
            string why = $"Warp limited to {Format.Warp(Math.Min(limit, Math.Max(1, actual)))} while {Because(reason)}"; var background = Canvas.Background; var min = new Vector2(Margin, Margin + size.Y + 4);
            Kit.Glass(background, min, min + new Vector2(Fonts.Small.Width(why) + 24, 24), 1, 4); background.Text(Fonts.Small, min + new Vector2(12, 12), why, Theme.Color(Theme.Warning), new(0, .5f));
        }
    }
    private static string Because(string? reason) => reason ?? "the simulation catches up";

    // ---- alerts, burn guidance, hints -----------------------------------

    private float DrawBurn(FlightSession session, Vector2 bottom)
    {
        if (Planning || session.Maneuver is not { } m) return bottom.Y;
        var size = new Vector2(452, 50); var min = Canvas.Snap(bottom - new Vector2(size.X / 2, size.Y)); var canvas = Kit.BeginPanel("burn", min, size); var calendar = CalendarOf(session);
        bool late = m.TimeToIgnition < 0, burning = session.Active.Engines.Count > 0; double total = Math.Max(m.TotalDeltaV, 1e-6), left = m.RemainingDeltaV; var color = late && !burning && !m.Started ? Theme.Warning : Theme.Accent;
        Icons.Draw(canvas, Icon.Maneuver, min + new Vector2(26, 25), 11, Theme.Color(Theme.Plan)); float x = min.X + 48;
        canvas.Label(new(x, min.Y + 10), "Burn remaining", Theme.Color(Theme.Dim)); canvas.Text(Fonts.Number, new(x, min.Y + 25), Format.DeltaV(left), Theme.Color(Theme.Text));
        Kit.SegmentedBar(canvas, new(x + 118, min.Y + 28), new(112, 7), left / total, Theme.Accent, 8);
        canvas.Label(new(x + 118, min.Y + 10), "Burn time", Theme.Color(Theme.Dim)); canvas.Text(Fonts.Strong, new(x + 230, min.Y + 10), double.IsFinite(m.BurnSeconds) ? calendar.Duration(Math.Ceiling(m.BurnSeconds)) : "No fuel", Theme.Color(double.IsFinite(m.BurnSeconds) ? Theme.Text : Theme.Danger), new(1, 0));
        canvas.Label(new(x + 252, min.Y + 10), m.Started ? "Node" : late ? "Late by" : "Ignition in", Theme.Color(Theme.Dim)); canvas.Text(Fonts.Number, new(x + 252, min.Y + 25), calendar.Duration(Math.Abs(m.Started ? m.TimeToNode : m.TimeToIgnition)), Theme.Color(color));
        ImGui.SetCursorScreenPos(min + new Vector2(size.X - 74, 11));
        if (session.WarpTarget is not null) { if (Kit.Button("Stop", new(62, 28))) session.CancelWarp(); }
        else if (Kit.Button("Warp", new(62, 28), enabled: m.TimeToIgnition > 25, tip: "Warp to 20 seconds before ignition")) session.WarpTo(session.Clock.CurrentSeconds + m.TimeToIgnition - 20);
        Kit.EndPanel(); return min.Y - 8;
    }

    private float DrawAlerts(FlightSession session, FlightTelemetry t, Vector2 bottom)
    {
        Span<(string Text, LampState State)> alerts = new (string, LampState)[5]; int n = 0; double heat = HeatFraction(t);
        if (t.Condition == HullCondition.Destroyed) alerts[n++] = ("Craft lost", LampState.Alert); else if (t.Condition == HullCondition.Damaged) alerts[n++] = ("Hull damaged", LampState.Caution);
        if (heat > .55) alerts[n++] = (heat > .85 ? "Overheating" : "Heating", heat > .85 ? LampState.Alert : LampState.Caution);
        bool flying = t.Mode != VesselMode.Landed && t.Condition != HullCondition.Destroyed; double impact = flying && t.VerticalSpeed < -4 ? t.AltitudeTerrain / -t.VerticalSpeed : double.PositiveInfinity;
        if (impact < 12 && t.VerticalSpeed < -12) alerts[n++] = ($"Ground in {impact:0} s", impact < 6 ? LampState.Alert : LampState.Caution);
        if (flying && t.FuelKg < 1e-3) alerts[n++] = ("No propellant", LampState.Caution); else if (flying && t.StageFuelCapacityKg > 0 && t.StageFuelKg < 1e-3) alerts[n++] = ("Stage empty", LampState.Caution);
        if (n == 0) return bottom.Y;
        float total = -8; for (int i = 0; i < n; i++) total += Canvas.LabelWidth(alerts[i].Text) + 34; float x = bottom.X - total / 2, y = bottom.Y - 24; var canvas = Canvas.Background;
        for (int i = 0; i < n; i++)
        {
            var (text, state) = alerts[i]; float width = Canvas.LabelWidth(text) + 26; Vector2 min = new(x, y), size = new(width, 24); Kit.Glass(canvas, min, min + size, 1, 3);
            bool blink = state == LampState.Alert && _clock % .8 > .5; Kit.Lamp(canvas, min, size, text, blink ? LampState.Off : state, blink ? .6f : 0); x += width + 8;
        }
        return y - 8;
    }

    private void DrawHint(FlightSession session, Vector2 bottom)
    {
        if (Coach?.Current is not { } hint) return;
        string text = services.Keys.Expand(hint.Text); var lines = Fonts.Body.Wrap(text, 420); float width = Fonts.Strong.Width(hint.Title); foreach (string line in lines) width = Math.Max(width, Fonts.Body.Width(line));
        var size = new Vector2(width + 62, 36 + lines.Count * 19); var min = Canvas.Snap(bottom - new Vector2(size.X / 2, size.Y)); var canvas = Kit.BeginPanel("hint", min, size);
        canvas.Fill(min + new Vector2(1, 6), min + new Vector2(4, size.Y - 6), Theme.Color(Theme.Accent), 1.5f);
        canvas.Text(Fonts.Strong, min + new Vector2(18, 12), hint.Title, Theme.Color(Theme.Accent)); for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Body, min + new Vector2(18, 33 + i * 19), lines[i], Theme.Color(Theme.Text));
        if (Kit.Hit("dismiss", min + new Vector2(size.X - 28, 6), new(22, 22), out _, out float glow, "Got it")) Coach.Dismiss();
        Icons.Draw(canvas, Icon.Close, min + new Vector2(size.X - 17, 17), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow))); Kit.EndPanel();
    }

    // Hull heating at which parts start to suffer: a steep return from low orbit peaks near this.
    internal static double HeatFraction(FlightTelemetry t) => Math.Clamp(t.HeatFlux / 1.6e9, 0, 1);
}
