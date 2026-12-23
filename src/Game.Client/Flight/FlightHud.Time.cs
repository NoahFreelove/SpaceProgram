using System;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

// Mission time and warp, top left; the strip that guides the next burn.
internal sealed partial class FlightHud
{
    private double _explained = 10;
    /// <summary>Returns where the next panel below may start.</summary>
    private float DrawTime(FlightSession session, double frameSeconds)
    {
        var size = new Vector2(272, 66); var canvas = Kit.BeginPanel("time", new(Margin, Margin), size); var at = new Vector2(Margin + 14, Margin + 13);
        canvas.Text(Fonts.Number, at, CalendarOf(session).Elapsed(session.MissionSeconds), Theme.Color(session.Paused ? Theme.Dim : Theme.Text));
        float right = Margin + size.X;
        if (Kit.Hit("pause", new(right - 38, Margin + 7), new(28, 24), out _, out float glow, session.Paused ? "Resume time" : "Pause time"))
            session.Paused = !session.Paused;
        var ink = Theme.Color(session.Paused ? Theme.Accent : Theme.Mix(Theme.Dim, Theme.Text, glow));
        Icons.Draw(canvas, session.Paused ? Icon.Play : Icon.Pause, new(right - 24, Margin + 20), 7, ink);

        long actual = session.Paused ? 0 : session.AppliedWarp; float y = at.Y + 30; DrawWarpSteps(canvas, session, new(at.X - 3, y), actual);
        canvas.Text(Fonts.Strong, new(right - 14, y + 1), WarpState(session, actual),
            Theme.Color(session.Paused || actual > 1 ? Theme.Accent : Theme.Dim), new(1, .5f));
        Kit.EndPanel();
        // Room for the explanation stays a moment longer than it does, so that what is below does not jump about.
        _explained = ExplainWarp(session, actual, new(Margin, Margin + size.Y + 4)) ? 0 : _explained + frameSeconds; return Margin + size.Y + (_explained < 2 ? 36 : 12);
    }

    private static void DrawWarpSteps(Canvas canvas, FlightSession session, Vector2 at, long actual)
    {
        const float step = 15; float x = at.X, y = at.Y; var (limit, reason) = session.WarpLimit; long wanted = session.RequestedWarp;
        for (int i = 0; i < FlightSession.WarpSteps.Count; i++, x += step)
        {
            long factor = FlightSession.WarpSteps[i]; bool allowed = factor <= limit, on = factor <= wanted && !session.Paused;
            if (Kit.Hit("warp" + i, new(x, y - 8), new(step, 18), out bool hot, out float glow)) { session.CancelWarp(); session.RequestedWarp = factor; }
            if (hot)
                Kit.Tooltip(allowed ? $"Warp {Format.Warp(factor)}"
                    : $"Warp {Format.Warp(factor)}: limited to {Format.Warp(limit)} while {Because(reason)}");
            var color = on ? factor <= Math.Max(1, actual) ? Theme.Accent : Theme.Warning : allowed ? Theme.Faint : Theme.Faint with { W = .35f };
            uint ink = Theme.Color(Theme.Mix(color, Theme.Text, glow * .6f)); Vector2 a = new(x + 3, y - 5), b = new(x + 12, y + 1), c = new(x + 3, y + 7);
            if (on) canvas.Triangle(a, b, c, ink); else canvas.TriangleOutline(a, b, c, ink, 1.1f);
        }
    }

    private string WarpState(FlightSession session, long actual)
    {
        if (session.Paused) return "Paused"; string factor = Format.Warp(Math.Max(1, actual));
        return session.WarpTarget is { }
        end ? $"{factor} · {CalendarOf(session).Duration(session.Clock.ToSeconds(new(end)) - session.Clock.CurrentSeconds)}" : factor;
    }

    private static bool ExplainWarp(FlightSession session, long actual, Vector2 min)
    {
        long wanted = session.RequestedWarp; var (limit, reason) = session.WarpLimit; if (wanted <= 1) return false;
        if (!(reason is not null && wanted >= limit) && !(actual > 0 && actual < wanted)) return false;
        string why = $"Warp limited to {Format.Warp(Math.Min(limit, Math.Max(1, actual)))} while {Because(reason)}"; var background = Canvas.Background;
        Kit.Glass(background, min, min + new Vector2(Fonts.Small.Width(why) + 24, 24), 1, 4, "warp");
        background.Text(Fonts.Small, min + new Vector2(12, 12), why, Theme.Color(Theme.Warning), new(0, .5f)); return true;
    }
    private static string Because(string? reason) => reason ?? "the simulation catches up";

    /// <summary>Guidance for the next planned burn. Returns the top edge, or the bottom one when there is none.</summary>
    private float DrawBurn(FlightSession session, Vector2 bottom)
    {
        if (Planning || session.Maneuver is not { } m) return bottom.Y;
        var size = new Vector2(452, 50); var min = Canvas.Snap(bottom - new Vector2(size.X / 2, size.Y));
        var canvas = Kit.BeginPanel("burn", min, size); var calendar = CalendarOf(session);
        bool late = m.TimeToIgnition < 0, burning = session.Active.Engines.Count > 0, possible = double.IsFinite(m.BurnSeconds) && !session.EnginesOff;
        uint dim = Theme.Color(Theme.Dim);
        Icons.Draw(canvas, Icon.Maneuver, min + new Vector2(26, 25), 11, Theme.Color(Theme.Plan)); float x = min.X + 48, top = min.Y + 10;
        canvas.Label(new(x, top), "Burn remaining", dim);
        canvas.Text(Fonts.Number, new(x, min.Y + 25), Format.DeltaV(m.RemainingDeltaV), Theme.Color(Theme.Text));
        Kit.SegmentedBar(canvas, new(x + 118, min.Y + 28), new(112, 7), m.RemainingDeltaV / Math.Max(m.TotalDeltaV, 1e-6), Theme.Accent, 8);
        if (possible)
        {
            canvas.Label(new(x + 118, top), "Burn time", dim);
            canvas.Text(Fonts.Strong, new(x + 230, top), calendar.Duration(Math.Ceiling(m.BurnSeconds)), Theme.Color(Theme.Text), new(1, 0));
        }
        else canvas.Text(Fonts.Strong, new(x + 118, top), session.EnginesOff ? "Engine shut down" : session.Telemetry.TotalDeltaV > 0 ? "Not enough fuel" : "No fuel", Theme.Color(Theme.Danger));
        canvas.Label(new(x + 252, top), m.Started ? "Node" : late ? "Late by" : "Ignition in", dim);
        var color = late && !burning && !m.Started ? Theme.Warning : Theme.Accent;
        canvas.Text(Fonts.Number, new(x + 252, min.Y + 25), calendar.Duration(Math.Abs(m.Started ? m.TimeToNode : m.TimeToIgnition)), Theme.Color(color));
        ImGui.SetCursorScreenPos(min + new Vector2(size.X - 74, 11));
        if (session.WarpTarget is not null) { if (Kit.Button("Stop", new(62, 28))) session.CancelWarp(); }
        else if (Kit.Button("Warp", new(62, 28), enabled: m.TimeToIgnition > 25, tip: "Warp to 20 seconds before ignition"))
            session.WarpTo(session.Clock.CurrentSeconds + m.TimeToIgnition - 20);
        Kit.EndPanel(); return min.Y - 8;
    }
}
