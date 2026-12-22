using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// Everything that wants the pilot's attention: one place for warnings, one for lessons, and toasts for passing news.
internal sealed partial class FlightHud
{
    private readonly FlightAdvisor _advisor = new(); private double _lostAt = -10; private int _lost;

    /// <summary>Lets a still picture show warnings that need a moment to appear.</summary>
    internal void SettleAdvice(FlightSession session) { Meet(session); _advisor.Update(session, 1); }

    internal void On(FlightEvent e, FlightSession session)
    {
        Coach?.On(e); if (session.Announcement(e) is not { } text) return;
        if (e.Kind == FlightEventKind.PartFailed) { PartLost(text); return; }
        if (e.Kind is FlightEventKind.WorldEvent or FlightEventKind.BodyImpact)
        {
            _toasts.Add(text, Theme.Accent, Math.Max(7, 3 + text.Length * .065), caption: "News"); return;
        }
        if (e.Kind is FlightEventKind.Touchdown or FlightEventKind.Splashdown && e.Magnitude > 12) { _toasts.Add(text, Theme.Danger, 5); return; }
        // One of a docked group is gone and the rest flies on; when nothing does, the summary says so.
        if (e.Kind == FlightEventKind.Destroyed && session.Active.Condition != HullCondition.Destroyed) { _toasts.Add(text, Theme.Danger, 6); return; }
        if (Shown(e.Kind) is { } color) _toasts.Add(text, color, color == Theme.Dim ? 3 : 5);
    }

    /// <summary>Colour of the toast, or null for events that another instrument already shows.</summary>
    private static Vector4? Shown(FlightEventKind kind) => kind switch
    {
        FlightEventKind.WarpChanged or FlightEventKind.WarpLimited or FlightEventKind.Ignition or FlightEventKind.Shutdown
            or FlightEventKind.StageActivated => null,
        FlightEventKind.Overheating or FlightEventKind.Overstressed or FlightEventKind.Flameout or FlightEventKind.PowerLost or FlightEventKind.PropellantLow
            or FlightEventKind.TippedOver or FlightEventKind.Damaged or FlightEventKind.Destroyed or FlightEventKind.DebrisRemoved => null,
        FlightEventKind.StructuralFailure or FlightEventKind.ChuteTorn => Theme.Danger,
        FlightEventKind.OrbitReached or FlightEventKind.ManeuverComplete or FlightEventKind.ScienceCollected or FlightEventKind.PowerRestored
            or FlightEventKind.Touchdown or FlightEventKind.Splashdown => Theme.Good,
        _ => Theme.Dim,
    };

    /// <summary>A crash breaks many parts within a moment; they share one line.</summary>
    private void PartLost(string text)
    {
        _lost = _clock - _lostAt < 2 ? _lost + 1 : 1; _lostAt = _clock;
        _toasts.Add(_lost == 1 ? text : $"{_lost} parts lost", Theme.Danger, 5, "parts");
    }

    /// <summary>The most urgent warning in full, the rest as lamps under it. Returns the top edge.</summary>
    /// <param name="limit">Nothing may reach further right than this.</param>
    private float DrawAdvice(Vector2 bottom, float limit)
    {
        string? lesson = Coach?.Current?.Id;
        // The coach says the same with more patience.
        var all = _advisor.Current.Where(a => lesson is null || a.Level == AdvisoryLevel.Alert
            || a.Kind is not (AdvisoryKind.StageEmpty or AdvisoryKind.Flameout or AdvisoryKind.ParachutesPacked)).ToArray();
        if (all.Length == 0) return bottom.Y;
        float y = all.Length > 1 ? DrawAdviceLamps(all.AsSpan(1, Math.Min(4, all.Length - 1)), bottom, limit) : bottom.Y;
        return DrawAdviceCard(all[0], new(bottom.X, y), limit);
    }

    private static LampState StateOf(AdvisoryLevel level) =>
        level switch { AdvisoryLevel.Alert => LampState.Alert, AdvisoryLevel.Caution => LampState.Caution, _ => LampState.Off };
    private bool Blink(AdvisoryLevel level) => level == AdvisoryLevel.Alert && _clock % .8 > .5;

    private float DrawAdviceLamps(ReadOnlySpan<Advisory> list, Vector2 bottom, float limit)
    {
        float total = -8; foreach (var a in list) total += Canvas.LabelWidth(a.Title) + 34;
        float x = Math.Min(bottom.X - total / 2, limit - total), y = bottom.Y - 24; var canvas = Canvas.Background;
        foreach (var a in list)
        {
            Vector2 min = new(x, y), size = new(Canvas.LabelWidth(a.Title) + 26, 24); Kit.Glass(canvas, min, min + size, 1, 3); bool blink = Blink(a.Level);
            Kit.Lamp(canvas, min, size, a.Title, blink ? LampState.Off : StateOf(a.Level), blink || a.Level == AdvisoryLevel.Note ? .6f : 0); x += size.X + 8;
        }
        return y - 6;
    }

    private float DrawAdviceCard(Advisory a, Vector2 bottom, float limit)
    {
        var lines = Fonts.Small.Wrap(services.Keys.Expand(a.Detail), 330); float width = Fonts.Strong.Width(a.Title);
        foreach (string line in lines) width = Math.Max(width, Fonts.Small.Width(line));
        var size = new Vector2(width + 60, 34 + lines.Count * 16);
        var min = new Vector2(Math.Min(bottom.X - size.X / 2, limit - size.X), bottom.Y - size.Y); min = Canvas.Snap(min);
        var color = a.Level switch { AdvisoryLevel.Alert => Theme.Danger, AdvisoryLevel.Caution => Theme.Warning, _ => Theme.Dim };
        var canvas = Canvas.Background; bool blink = Blink(a.Level);
        Kit.Glass(canvas, min, min + size, 1, 4); if (a.Level == AdvisoryLevel.Alert) canvas.Fill(min, min + size, Theme.Color(color, blink ? .06f : .16f), 4);
        canvas.Outline(min, min + size, Theme.Color(color, blink ? .35f : .7f), 4);
        Icons.Draw(canvas, Icon.Warning, min + new Vector2(21, size.Y / 2 + 1), 9, Theme.Color(color), 1.7f);
        canvas.Text(Fonts.Strong, min + new Vector2(42, 11), a.Title, Theme.Color(Theme.Mix(color, Vector4.One, .25f)));
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Small, min + new Vector2(42, 30 + i * 16), lines[i], Theme.Color(Theme.Text));
        return min.Y - 8;
    }

    private void DrawHint(Vector2 bottom, float limit)
    {
        // One thing at a time: a lesson can wait while something is on fire.
        if (Coach?.Current is not { } hint || _advisor.Current.Any(a => a.Level == AdvisoryLevel.Alert)) return;
        var lines = Fonts.Body.Wrap(services.Keys.Expand(hint.Text), 400); float width = Fonts.Strong.Width(hint.Title);
        foreach (string line in lines) width = Math.Max(width, Fonts.Body.Width(line));
        var size = new Vector2(width + 62, 36 + lines.Count * 19);
        var min = Canvas.Snap(new(Math.Min(bottom.X - size.X / 2, limit - size.X), bottom.Y - size.Y));
        var canvas = Kit.BeginPanel("hint", min, size);
        canvas.Fill(min + new Vector2(1, 6), min + new Vector2(4, size.Y - 6), Theme.Color(Theme.Accent), 1.5f);
        canvas.Text(Fonts.Strong, min + new Vector2(18, 12), hint.Title, Theme.Color(Theme.Accent));
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Body, min + new Vector2(18, 33 + i * 19), lines[i], Theme.Color(Theme.Text));
        if (Kit.Hit("dismiss", min + new Vector2(size.X - 28, 6), new(22, 22), out _, out float glow, "Got it")) Coach.Dismiss();
        Icons.Draw(canvas, Icon.Close, min + new Vector2(size.X - 17, 17), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow))); Kit.EndPanel();
    }
}
