using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

internal sealed partial class CareerFlight
{
    private FlightRecord Record => Campaign.State.Flight!;
    private float _drawerUsed = 420;
    private float DrawerHeight() => _drawerUsed;

    /// <summary>Experiments that make sense here, readings in the hold, and which mission the instruments follow.</summary>
    private void DrawDrawer(Canvas canvas, float width)
    {
        var top = ImGui.GetCursorScreenPos();
        if (Campaign.State.Flight is null) return;
        float y = top.Y + 4, x = top.X + 6; width -= 12; var options = Campaign.Experiments(_screen.Session);
        string here = options.FirstOrDefault()?.Situation ?? "";
        canvas.Label(new(x, y), here.Length > 0 ? Situations.Phrase(here, _screen.Session.Vessel.Parent.Name) : "Science", Theme.Color(Theme.Dim));
        y += 20;
        // Instruments nobody brought are no use to a pilot, so they are only counted.
        bool Aboard(ExperimentOption o) =>
            !o.Blocked.StartsWith("Needs", StringComparison.Ordinal)
            || o.Experiment.NeedsCrew && Record.Crew.Length == 0 && o.Blocked.Contains("somebody", StringComparison.Ordinal);
        var useful = options.Where(Aboard).OrderBy(o => o.Blocked.Length > 0).ThenBy(o => o.Job is null).ThenByDescending(o => o.Value).ToArray();
        foreach (var o in useful)
        {
            bool ready = o.Blocked.Length == 0;
            canvas.Text(Fonts.Strong, new(x, y + 9), Fonts.Strong.Fit(o.Experiment.Name, width - 92), Theme.Color(ready ? Theme.Text : Theme.Dim),
                new(0, .5f));
            string line = o.Job is { } job ? $"For {job}" : ready ? o.Value < .05 ? "Nothing new here"
                : $"Worth {Units.Count(Math.Round(o.Value, 1))}{(o.Experiment.PerBiome ? $" · {o.Biome}" : "")}" : o.Blocked;
            canvas.Text(Fonts.Small, new(x, y + 26), Fonts.Small.Fit(line, width - (ready ? 92 : 0)),
                Theme.Color(ready ? Marks.Science : Theme.Faint), new(0, .5f));
            if (ready)
            {
                ImGui.SetCursorScreenPos(new(x + width - 84, y + 5));
                if (Kit.Button($"Measure##{o.Experiment.Id}", new(84, 25), o.Value < .05 && o.Job is null ? ButtonKind.Normal : ButtonKind.Primary,
                    tip: o.Experiment.Description))
                    Measure(o);
            }
            y += 40;
        }
        if (useful.Length == 0)
        {
            canvas.Text(Fonts.Small, new(x, y + 8), "There is nothing aboard to measure with.", Theme.Color(Theme.Dim), new(0, .5f)); y += 24;
        }
        if (Record.Data.Count > 0)
        {
            y += 6; canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 12;
            canvas.Label(new(x, y), "In the hold", Theme.Color(Theme.Dim)); y += 20;
            foreach (var d in Record.Data.ToArray())
            {
                double share = Campaign.Content.Experiments.GetValueOrDefault(d.Experiment)?.Transmit ?? 0;
                string name = Campaign.Content.Experiments.GetValueOrDefault(d.Experiment)?.Name ?? d.Experiment;
                canvas.Text(Fonts.Body, new(x, y + 9), Fonts.Body.Fit(name, width - 92), Theme.Color(Theme.Text), new(0, .5f));
                if (Kit.Hit("data" + d.Id, new(x, y), new(width - 90, 32), out _, out _, d.Text)) _screen.Hud.Notify(d.Text, Marks.Science, 9);
                canvas.Text(Fonts.Small, new(x, y + 25), share > 0
                    ? $"{Units.Count(Math.Round(d.Value, 1))} at home, {Units.Count(Math.Round(d.Value * share, 1))} by radio"
                    : $"{Units.Count(Math.Round(d.Value, 1))}, if it is carried home", Theme.Color(Theme.Dim), new(0, .5f));
                if (share > 0)
                {
                    ImGui.SetCursorScreenPos(new(x + width - 84, y + 4));
                    if (Kit.Button($"Radio##{d.Id}", new(84, 25), tip: "Send it now for part of its worth")) Try(() => Campaign.Transmit(d.Id));
                }
                y += 38;
            }
        }
        var work = Work(); if (work.Count > 0)
        {
            y += 6; canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 12;
            canvas.Label(new(x, y), work.Count > 1 ? "Missions · pick one to follow" : "Mission", Theme.Color(Theme.Dim));
            y += 18;
            foreach (var m in work.OrderBy(m => m.Title, StringComparer.Ordinal))
            {
                bool followed = m == work[0], ready = Campaign.State.Active.GetValueOrDefault(m.Id)?.Fulfilled == true;
                if (Kit.Hit("work" + m.Id, new(x - 4, y), new(width - (ready ? 90 : 0) + 8, 26), out _, out float glow))
                {
                    _followed = m.Id; _sinceRefresh = 1;
                }
                if (glow > 0) canvas.Fill(new(x - 4, y), new(x + width + 4, y + 26), Theme.Color(Theme.Raised, glow * .7f), 4);
                canvas.Ring(new(x + 6, y + 13), 5, Theme.Color(followed ? Theme.Accent : Theme.Faint), 1.4f);
                if (followed) canvas.Disc(new(x + 6, y + 13), 2.6f, Theme.Color(Theme.Accent));
                canvas.Text(Fonts.Body, new(x + 20, y + 13), Fonts.Body.Fit(m.Title, width - (ready ? 112 : 24)),
                    Theme.Color(followed ? Theme.Text : Theme.Dim), new(0, .5f));
                if (ready)
                {
                    ImGui.SetCursorScreenPos(new(x + width - 84, y + 1));
                    if (Kit.Button($"Hand in##{m.Id}", new(84, 24), ButtonKind.Primary,
                        tip: "The main goals are met. Handing it in now gives up the extras"))
                        Try(() => Campaign.Claim(m.Id));
                }
                y += 28;
            }
        }
        _drawerUsed = y - top.Y + 8; ImGui.SetCursorScreenPos(new(top.X, y)); ImGui.Dummy(new(1, 1));
    }
    private void Measure(ExperimentOption o) => Try(() =>
    {
        var data = Campaign.PerformScience(_screen.Session, o.Experiment.Id); _screen.Hud.Coach?.Took(); _screen.Hud.Notify(data.Text, Marks.Science, 9, Urgency.News, "reading", o.Experiment.Name);
    });
    private void Try(Action action)
    {
        if (_career.Do("", action, save: false) is { } refused) _screen.Hud.Notify(refused, Theme.Warning); Speak(); _sinceRefresh = 1;
    }

    // ---- the programme's side of the summary ----------------------------

    public SummaryPage? Page(FlightSession session)
    {
        if (Campaign.State.Flight is not { } record) return null;
        var end = Campaign.PreviewEnd(session); var work = Work();
        float height = 190 + work.Sum(m => 26 + Math.Min(3, m.Objectives.Count) * 18) + (record.Crew.Length > 0 ? 84 : 0) + (end.Warning.Length > 0
            ? 40 : 0);
        return new("Programme", Math.Min(height, 470), (canvas, min, size) => DrawPage(canvas, min, size, record, end, work));
    }

    private void DrawPage(Canvas canvas, Vector2 min, Vector2 size, FlightRecord record, EndPreview end, IReadOnlyList<Mission> work)
    {
        float x = min.X, y = min.Y + 4, width = size.X, bottom = min.Y + size.Y;
        void Row(Mark mark, string label, string value, Vector4 color)
        {
            Marks.Draw(canvas, mark, new(x + 8, y + 9), 7, Theme.Color(Marks.ColorOf(mark)), 1.2f);
            canvas.Text(Fonts.Body, new(x + 24, y + 9), label, Theme.Color(Theme.Dim), new(0, .5f));
            canvas.Text(Fonts.Strong, new(x + width, y + 9), value, Theme.Color(color), new(1, .5f)); y += 24;
        }
        string fate = end.Outcome switch { FlightOutcome.Recovered => $"The trucks bring it home. {Math.Round(end.Fraction
            * 100)}% of its worth comes back.", FlightOutcome.LeftInOrbit when Campaign.IsAway => "It stays where it is, and so does the time there.", FlightOutcome.LeftInOrbit => "It stays up there. The observatory keeps an eye on it.",
            FlightOutcome.LeftOnSurface when Campaign.IsAway => $"It stays on {_screen.Session.Vessel.Parent.Name}. That is what it was sent for.",
            FlightOutcome.LeftOnSurface => $"It stays on {_screen.Session.Vessel.Parent.Name}. The observatory keeps an eye on it.",
            FlightOutcome.Scrubbed => "It never left the pad. Nothing is lost but the morning.",
            _ => _screen.Session.Active.Condition == HullCondition.Destroyed ? "There is nothing to bring home." : "It is still falling." };
        y = Paper.Write(canvas, Fonts.Body, new(x, y), width, fate, Theme.Text, 20) + 4;
        if (end.Warning.Length > 0) y = Paper.Write(canvas, Fonts.Small, new(x, y), width, end.Warning, Theme.Warning, 17) + 6;
        Row(Mark.Funds, "Cost of the flight", $"−{Units.Count(Math.Round(record.Cost))}", Theme.Text);
        if (end.Refund > 0) Row(Mark.Funds, "Comes back", $"+{Units.Count(Math.Round(end.Refund))}", Theme.Good);
        if (record.ScienceSent > 0) Row(Mark.Science, "Sent by radio", $"+{Units.Count(Math.Round(record.ScienceSent, 1))}", Marks.Science);
        if (end.ScienceAboard > 0)
            Row(Mark.Science, end.Outcome == FlightOutcome.Recovered ? "Carried home"
                : end.Outcome == FlightOutcome.Destroyed ? "Lost with it" : "Still aboard", Units.Count(Math.Round(end.ScienceAboard, 1)),
                end.Outcome == FlightOutcome.Recovered ? Marks.Science : Theme.Warning);
        foreach (string id in record.Completed.Distinct()) if (Campaign.Find(id) is { } done)
        {
            float left = Campaign.State.Completed.TryGetValue(id, out var settled) ? Pay(canvas, x + width, y + 9, settled.Paid) : x + width;
            Tick(canvas, new(x + 8, y + 9), ObjectiveState.Done);
            canvas.Text(Fonts.Strong, new(x + 24, y + 9), Fonts.Strong.Fit(done.Title, left - x - 24), Theme.Color(Theme.Good), new(0, .5f));
            y += 24;
        }
        if (work.Count > 0) { y += 6; canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 12; } float crew = record.Crew.Length > 0 ? 80 : 0;
        foreach (var m in work)
        {
            if (y + 24 > bottom - crew) break;
            var list = Campaign.Checklist(m.Id).Where(o => o.Depth == 0).ToArray();
            float right = x + width;
            bool met = end.Outcome != FlightOutcome.Scrubbed && Campaign.State.Active.GetValueOrDefault(m.Id)?.Fulfilled == true;
            if (met)
            {
                // Paid when the flight is closed, so the player should see it coming before pressing the button.
                var pay = Campaign.PayFor(m, list.Where(o => o.Bonus).Zip(m.Bonus).Where(b => b.First.State == ObjectiveState.Done)
                    .Aggregate(m.Reward, (sum, b) => sum + b.Second.Reward));
                right = Pay(canvas, right, y + 8, pay);
            }
            canvas.Text(Fonts.Strong, new(x, y + 8), Fonts.Strong.Fit(m.Title, right - x), Theme.Color(met ? Theme.Good : Theme.Accent), new(0, .5f));
            y += 22;
            foreach (var o in list.Take(4))
            {
                if (y + 18 > bottom - crew) break;
                Tick(canvas, new(x + 8, y + 7), o.State);
                canvas.Text(Fonts.Small, new(x + 24, y + 7), Fonts.Small.Fit(o.Bonus ? $"{o.Text} (extra)" : o.Text, width - 24),
                    Theme.Color(o.State == ObjectiveState.Done ? Theme.Text : Theme.Dim), new(0, .5f));
                y += 18;
            }
            y += 6;
        }
        if (crew == 0) return;
        y = bottom - crew + 8;
        canvas.Label(new(x, y),
            end.Outcome switch { FlightOutcome.Recovered or FlightOutcome.Scrubbed => "Home for supper", FlightOutcome.Destroyed => "Was aboard",
            _ => "Stays aboard" }, Theme.Color(Theme.Dim));
        y += 18;
        foreach (string id in record.Crew.Take(6)) if (Campaign.State.Crew.TryGetValue(id, out var c))
        {
            Portrait.Draw(canvas, new(x, y), 52, c.Character ?? c.Id,
                new(end.Outcome == FlightOutcome.Recovered ? Expression.Pleased : Expression.Calm, 0), 1, c.Role);
            Kit.Hit("aboard" + id, new(x, y), new(52, 52), out _, out _, $"{c.Name}, {CrewRoom.TradeOf(c.Role).ToLowerInvariant()}", true);
            x += 60;
        }
    }
    /// <summary>Writes what a job paid, from the right. Returns where the room for its title ends.</summary>
    private static float Pay(Canvas canvas, float right, float y, Reward pay)
    {
        foreach (var (mark, amount) in new[] { (Mark.Reputation, pay.Reputation), (Mark.Science, pay.Science), (Mark.Funds, pay.Funds) })
        {
            if (amount <= 0) continue; string text = Units.Count(Math.Round(amount)); right -= Fonts.Strong.Width(text);
            canvas.Text(Fonts.Strong, new(right, y), text, Theme.Color(Theme.Good), new(0, .5f)); right -= 13;
            Marks.Draw(canvas, mark, new(right, y), 6, Theme.Color(Marks.ColorOf(mark)), 1.2f); right -= 17;
        }
        return right;
    }
    private static void Tick(Canvas canvas, Vector2 c, ObjectiveState state)
    {
        var color = state switch { ObjectiveState.Done => Theme.Good, ObjectiveState.Failed => Theme.Danger, _ => Theme.Faint };
        if (state == ObjectiveState.Done)
        {
            canvas.Disc(c, 7, Theme.Color(color, .22f)); Icons.Draw(canvas, Icon.Check, c, 5.5f, Theme.Color(color), 1.6f);
        }
        else if (state == ObjectiveState.Failed) Icons.Draw(canvas, Icon.Close, c, 5, Theme.Color(color), 1.6f);
        else canvas.Ring(c, 5.5f, Theme.Color(color), 1.3f);
    }
}
