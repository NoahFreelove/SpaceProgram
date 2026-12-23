using System;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

// Mission time and warp, top left; the strip that guides the next burn.
internal sealed partial class FlightHud
{
    /// <summary>The clock, and the arrows for faster time wherever waiting is part of the flight. Returns where the next panel below may start.</summary>
    private float DrawTime(FlightSession session)
    {
        var corner = new Vector2(Margin, Margin); float shown = Panels.Shown(Instrument.Time); if (shown < 1) Mark(Instrument.Time, corner, Icon.Clock, 1 - shown); if (shown <= 0) return Margin + 34;
        bool full = Panels.Of(Instrument.Time) == Extent.Full, arrows = full || Waits(Panels.Now); long actual = session.Paused ? 0 : session.AppliedWarp; string clock = CalendarOf(session).Running(session.MissionSeconds), state = WarpState(session, actual);
        // In steps, so that a figure that counts does not make the glass breathe.
        float width = MathF.Ceiling(Math.Max(46 + Fonts.Number.Width(clock), arrows ? 172 + Fonts.Strong.Width(state) : 0) / 12) * 12 + (full ? 30 : 12); var size = new Vector2(width, Panels.Tall(Instrument.Time, arrows ? 62 : 36));
        var canvas = Open(Instrument.Time, "time", corner, size);
        if (Kit.Hit("pause", corner + new Vector2(6, 5), new(30, 26), out _, out float glow, session.Paused ? "Resume time" : "Pause time")) session.Paused = !session.Paused;
        Icons.Draw(canvas, session.Paused ? Icon.Play : Icon.Pause, corner + new Vector2(21, 18), 7, Theme.Color(session.Paused ? Theme.Accent : Theme.Mix(Theme.Dim, Theme.Text, glow)));
        canvas.Text(Fonts.Number, corner + new Vector2(40, 18), clock, Theme.Color(session.Paused ? Theme.Dim : Theme.Text), new(0, .5f));
        if (arrows)
        {
            DrawWarpSteps(canvas, session, corner + new Vector2(12, 45), actual);
            canvas.Text(Fonts.Strong, corner + new Vector2(168, 46), state, Theme.Color(actual > 0 && actual < session.RequestedWarp ? Theme.Warning : session.Paused || actual > 1 ? Theme.Accent : Theme.Dim), new(0, .5f));
        }
        Shut(Instrument.Time); return Margin + size.Y + 10;
    }
    /// <summary>Whether this is a moment in which people make time go faster.</summary>
    private static bool Waits(in Moment m) => m.Map || m.Hurried || m.Lesson == "warp" || m.Phase is FlightPhase.Coast or FlightPhase.Orbit or FlightPhase.Landed;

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

    private static string Because(string? reason) => reason ?? "the simulation catches up";

    /// <summary>Close enough to get ready for, or not possible as it is planned. Whoever has to do something about it wants to know now.</summary>
    private static bool Soon(FlightSession session, ManeuverReadout m) => m.Started || m.TimeToIgnition < 180 || !double.IsFinite(m.BurnSeconds) || session.EnginesOff;
    /// <summary>Guidance for the next planned burn: all of it when it is close, and until then only how long there is.</summary>
    private void DrawBurn(FlightSession session, Vector2 bottom)
    {
        if (Planning || session.Maneuver is not { } m) return; bool full = Panels.Of(Instrument.Burn) == Extent.Full; var size = new Vector2(full ? 452 : 250, full ? 50 : 38);
        var min = Canvas.Snap(bottom - new Vector2(size.X / 2, size.Y)); Panels.Shown(Instrument.Burn); var canvas = Open(Instrument.Burn, "burn", min, size); var calendar = CalendarOf(session);
        bool late = m.TimeToIgnition < 0, burning = session.Active.Engines.Count > 0, possible = double.IsFinite(m.BurnSeconds) && !session.EnginesOff;
        uint dim = Theme.Color(Theme.Dim); float middle = min.Y + size.Y / 2; string left = calendar.Duration(Math.Abs(m.Started ? m.TimeToNode : m.TimeToIgnition));
        Icons.Draw(canvas, Icon.Maneuver, new(min.X + (full ? 26 : 20), middle), full ? 11 : 9, Theme.Color(Theme.Plan)); float x = min.X + 48, top = min.Y + 10;
        if (full)
        {
            canvas.Text(Fonts.Small, new(x, top), "Burn remaining", dim); canvas.Text(Fonts.Number, new(x, min.Y + 25), Format.DeltaV(m.RemainingDeltaV), Theme.Color(Theme.Text));
            Kit.SegmentedBar(canvas, new(x + 118, min.Y + 28), new(112, 7), m.RemainingDeltaV / Math.Max(m.TotalDeltaV, 1e-6), Theme.Accent, 8);
            if (possible)
            {
                canvas.Text(Fonts.Small, new(x + 118, top), "Burn time", dim);
                canvas.Text(Fonts.Strong, new(x + 230, top), calendar.Duration(Math.Ceiling(m.BurnSeconds)), Theme.Color(Theme.Text), new(1, 0));
            }
            else canvas.Text(Fonts.Strong, new(x + 118, top), session.EnginesOff ? "Engine shut down" : session.Telemetry.TotalDeltaV > 0 ? "Not enough fuel" : "No fuel", Theme.Color(Theme.Danger));
            canvas.Text(Fonts.Small, new(x + 252, top), m.Started ? "Node" : late ? "Late by" : "Ignition in", dim);
            canvas.Text(Fonts.Number, new(x + 252, min.Y + 25), left, Theme.Color(late && !burning && !m.Started ? Theme.Warning : Theme.Accent));
        }
        else canvas.Text(Fonts.Strong, new(min.X + 38, middle), $"Burn in {left}", Theme.Color(Theme.Text), new(0, .5f));
        ImGui.SetCursorScreenPos(new(min.X + size.X - 68, middle - 13));
        if (session.WarpTarget is not null) { if (Kit.Button("Stop", new(60, 26))) session.CancelWarp(); }
        else if (Kit.Button("Warp", new(60, 26), enabled: m.TimeToIgnition > 25, tip: "Warp to 20 seconds before ignition"))
            session.WarpTo(session.Clock.CurrentSeconds + m.TimeToIgnition - 20);
        Shut(Instrument.Burn, false);
    }
}
