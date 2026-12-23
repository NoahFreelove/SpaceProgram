using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens;

/// <summary>What the buttons under a flight summary do. A null choice is not offered.</summary>
/// <param name="Revert">Back to the pad, as if nothing had happened.</param>
/// <param name="Leave">Ends the flight; the label says how ("Recover craft") or where to ("Space centre").</param>
/// <param name="Continue">Back to flying. Also what closing the panel means.</param>
internal sealed record SummaryChoices(Action? Revert, Action Leave, string LeaveLabel = "Space centre", Action? Continue = null,
    string ContinueLabel = "Keep flying", string RevertLabel = "Revert to launch");

/// <summary>A page a campaign adds beside the flight log: what the flight means to it.</summary>
/// <param name="Height">Room it would like; the panel grows for it where the window allows.</param>
internal sealed record SummaryPage(string Title, float Height, Action<Canvas, Vector2, Vector2> Draw);

/// <summary>The end of a flight, or a pause for breath: what happened, why, and the figures.</summary>
internal sealed class FlightSummaryOverlay(FlightSummary summary, SummaryChoices choices, Calendar calendar,
    IReadOnlyCollection<FlightRecordKind> records, SummaryPage? page = null) : Overlay
{
    private float LogWidth => page is null ? 330 : 392;
    private bool _log = page is null;
    private bool _continued;
    internal override string Title => summary.Title;
    internal override Vector2 Size => new(page is null ? 900 : 1010, Math.Max(summary.Cause is null ? 450 : 520, page is null ? 0 : page.Height + 196));
    internal override bool CloseButton => HasBack;
    internal override bool HasBack => choices.Continue is not null;
    internal override void Closed() { if (!_continued) { _continued = true; choices.Continue?.Invoke(); } }
    internal override bool KeyDown(OverlayStack stack, Key key)
    {
        if (stack.Services.Keys.ActionFor(key) == GameAction.FlightLog && choices.Continue is not null) { stack.Pop(); return true; }
        return key == Key.Escape && choices.Continue is null;
    }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float left = size.X - LogWidth - 28, foot = 52, y = min.Y;
        // With a pad its buttons are on the right.
        bool beside = Focus.Shown; canvas.Text(Fonts.Small, new(beside ? min.X + Fonts.Number.Width(Title) + 18 : min.X + size.X - 36, y - 43), summary.Where, Theme.Color(Theme.Dim), new(beside ? 0 : 1, .5f));
        y = DrawCause(canvas, new(min.X, y), left); y = DrawFigures(canvas, new(min.X, y), left); DrawTravels(canvas, new(min.X, y + 6), left);
        DrawLog(canvas, new(min.X + left + 28, min.Y), new(LogWidth, size.Y - foot)); DrawChoices(stack, new(min.X, min.Y + size.Y - 34), size.X);
    }

    private float DrawCause(Canvas canvas, Vector2 at, float width)
    {
        if (summary.Cause is null) return at.Y;
        var color = summary.Ending == FlightEnding.Lost ? Theme.Danger : Theme.Warning;
        var cause = Fonts.Body.Wrap(summary.Cause, width - 34); var advice = summary.Advice is { }
        a ? Fonts.Small.Wrap(a, width - 34) : [];
        float height = 40 + cause.Count * 19 + (advice.Count > 0 ? 8 + advice.Count * 17 : 0);
        canvas.Fill(at, at + new Vector2(width, height), Theme.Color(color, .08f), 5);
        canvas.Fill(at + new Vector2(0, 6), at + new Vector2(3, height - 6), Theme.Color(color), 1.5f);
        canvas.Label(at + new Vector2(18, 13), summary.Ending == FlightEnding.Lost ? "Most likely cause" : "What broke, and why", Theme.Color(color)); float y = at.Y + 30;
        foreach (string line in cause) { canvas.Text(Fonts.Body, new(at.X + 18, y), line, Theme.Color(Theme.Text)); y += 19; }
        y += 6; foreach (string line in advice) { canvas.Text(Fonts.Small, new(at.X + 18, y), line, Theme.Color(Theme.Dim)); y += 17; }
        return at.Y + height + 18;
    }

    private float DrawFigures(Canvas canvas, Vector2 at, float width)
    {
        var s = summary.Stats; var figures = new List<(string Label, string Value, string Note, FlightRecordKind? Record)>
        {
            ("Flight time", calendar.Duration(summary.MissionSeconds), "", FlightRecordKind.Duration),
                ("Highest", Format.Distance(s.MaxAltitude), s.MaxAltitudeBody, FlightRecordKind.Altitude),
            ("Fastest", $"{s.MaxSpeed:N0} m/s", "over the ground", FlightRecordKind.Speed),
            ("Hardest pull", $"{s.MaxGForce:0.0} g", "", FlightRecordKind.GForce),
        };
        // Only what adds something: on a short hop the distance is the height again, and warm is not worth a word.
        if (s.MaxDistanceHome > 1.05 * s.MaxAltitude) figures.Add((summary.From is { } from ? $"Farthest from {from}" : "Farthest from home", Format.Distance(s.MaxDistanceHome), "", FlightRecordKind.Distance));
        if (s.MaxHeatLoad > .4) figures.Add(("Peak heat", $"{Math.Min(1, s.MaxHeatLoad) * 100:0}% of limit", Fonts.Small.Fit(s.HottestPart, 140), null));
        if (summary.Ending is FlightEnding.Landed or FlightEnding.Splashed or FlightEnding.Recovered)
            figures.Add(("Touched down at", $"{s.LastTouchdownSpeed:0.0} m/s", "", null));
        if (s.PartsLost > 0) figures.Add(("Parts lost", s.PartsLost.ToString(), "", null));
        float cell = width / 3; for (int i = 0; i < figures.Count; i++)
        {
            var (label, value, note, record) = figures[i]; var p = at + new Vector2(i % 3 * cell, i / 3 * 66);
            bool best = record is { } kind && records.Contains(kind);
            float end = canvas.Label(p, label, Theme.Color(best ? Theme.Accent : Theme.Dim));
            if (best) canvas.Label(new(end + 8, p.Y), "Record", Theme.Color(Theme.Good));
            end = canvas.Text(Fonts.Number, p + new Vector2(0, 18), value, Theme.Color(Theme.Text));
            canvas.Text(Fonts.Small, p + new Vector2(0, 40), note, Theme.Color(Theme.Faint));
        }
        return at.Y + (figures.Count + 2) / 3 * 66;
    }

    private void DrawTravels(Canvas canvas, Vector2 at, float width)
    {
        var s = summary.Stats; var parts = new List<string>(); if (s.Visited.Count > 1) parts.Add("Visited " + string.Join(", ", s.Visited));
        if (s.Orbited.Count > 0) parts.Add("Orbited " + string.Join(", ", s.Orbited));
        if (s.Landed.Count > 0) parts.Add("Touched down on " + string.Join(", ", s.Landed));
        if (s.Readings > 0) parts.Add($"{s.Readings} readings taken");
        if (parts.Count == 0) return; canvas.Rule(at, width, Theme.Color(Theme.Line)); var lines = Fonts.Small.Wrap(string.Join(" · ", parts), width);
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Small, at + new Vector2(0, 14 + i * 17), lines[i], Theme.Color(Theme.Dim));
    }

    private void DrawLog(Canvas canvas, Vector2 at, Vector2 size)
    {
        canvas.Fill(at, at + size, Theme.Color(new Vector4(.02f, .032f, .055f, .7f)), 5);
        if (page is null) Kit.Caption(canvas, at + new Vector2(12, 12), size.X - 24, "Flight log");
        else
        {
            ImGui.SetCursorScreenPos(at + new Vector2(10, 10)); _log = Kit.Segmented("page", [page.Title, "Flight log"], _log ? 1 : 0, size.X - 20, 28, true) == 1;
            at.Y += 18; size.Y -= 18; if (!_log) { page.Draw(canvas, at + new Vector2(14, 32), size - new Vector2(28, 40)); return; }
        }
        ImGui.SetCursorScreenPos(at + new Vector2(6, 32)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero); ImGui.BeginChild("log", size - new Vector2(10, 38)); Focus.Region();
        var list = Canvas.Window;
        if (summary.Log.Count == 0)
            list.Text(Fonts.Small, ImGui.GetCursorScreenPos() + new Vector2(6, 8), "Nothing has happened yet.", Theme.Color(Theme.Dim), new(0, .5f));
        for (int i = summary.Log.Count - 1; i >= 0; i--) FlightHud.LogLine(list, calendar, summary.Log[i], size.X - 20);
        ImGui.EndChild(); ImGui.PopStyleVar(2);
    }

    private void DrawChoices(OverlayStack stack, Vector2 at, float width)
    {
        void Choose(Action act) { _continued = true; stack.Clear(); act(); }
        bool stay = choices.Continue is not null, over = summary.Ending is FlightEnding.Lost or FlightEnding.Recovered || choices.LeaveLabel == "Recover craft";
        ImGui.SetCursorScreenPos(at);
        if (Kit.Button(choices.RevertLabel, new(168, 36), enabled: choices.Revert is not null, tip: choices.Revert is null
            ? "The moment before liftoff was not kept." : choices.RevertLabel == "Revert to launch" ? "The flight goes back to the moment before liftoff." : "The flight goes back to how it began.")) Choose(choices.Revert!);
        float x = at.X + width - 170; ImGui.SetCursorScreenPos(new(x, at.Y));
        if (Kit.Button(choices.LeaveLabel, new(170, 36), over || !stay ? ButtonKind.Primary : ButtonKind.Normal)) Choose(choices.Leave);
        if (!stay) return; ImGui.SetCursorScreenPos(new(x - 180, at.Y));
        if (Kit.Button(choices.ContinueLabel, new(170, 36), over ? ButtonKind.Normal : ButtonKind.Primary)) stack.Pop();
    }
}

/// <summary>Personal bests kept between sessions. Captures and tests keep them in memory.</summary>
internal static class FlightRecordBook
{
    private static string Path => System.IO.Path.Combine(UserPaths.Data, "records.json");

    internal static IReadOnlyList<FlightRecordKind> Enter(GameServices services, FlightSummary flight)
    {
        if (services.IsCapture) return []; var records = new FlightRecords();
        try { if (File.Exists(Path)) records = JsonSerializer.Deserialize<FlightRecords>(File.ReadAllText(Path), GameJson.Options) ?? new(); }
        catch (JsonException) { SafeFile.SetAside(Path, "unreadable"); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { Console.Error.WriteLine($"{Path}: {ex.Message}"); }
        var broken = records.Enter(flight);
        try { UserPaths.WriteAtomically(Path, JsonSerializer.Serialize(records, GameJson.Indented)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"{Path}: {ex.Message}"); }
        return broken;
    }
}
