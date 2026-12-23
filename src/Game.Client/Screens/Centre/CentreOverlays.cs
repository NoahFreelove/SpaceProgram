using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>Escape in the yard.</summary>
internal sealed class CentreMenu(SpaceCentreScreen centre) : Overlay
{
    internal override string Title => centre.Career.Title;
    internal override Vector2 Size => new(420, 450);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var career = centre.Career; float y = min.Y + 40;
        canvas.Text(Fonts.Small, min, $"{career.Day(career.State.TimeSeconds)} · {career.Money(career.State.Funds)}",
            Theme.Color(Theme.Dim));
        canvas.Text(Fonts.Small, min + new Vector2(0, 18), career.SaveProblem ?? "Everything you decide is saved as you go.",
            Theme.Color(career.SaveProblem is null ? Theme.Faint : Theme.Danger));
        bool Item(string label) { ImGui.SetCursorScreenPos(new(min.X - 10, y)); y += 46; return Kit.MenuItem(label, size.X + 20); }
        if (Item("Back to work")) stack.Pop();
        if (Item("What was said")) stack.Push(new LogOverlay(career));
        if (Item("Settings")) stack.Push(new SettingsOverlay(stack.Services));
        if (Item("Other careers")) stack.Push(new LoadOverlay(career.Store, GameFlow.Saves, career.Folder));
        if (Item("Save and quit to title"))
        {
            if (career.Save()) GameFlow.QuitToMenu(stack.Services);
            else stack.Push(new ConfirmOverlay("Quit without saving?", $"{career.SaveProblem}. If you quit now, everything since the last save is lost.", "Quit", () => GameFlow.QuitToMenu(stack.Services)));
        }
    }
}

/// <summary>How long to put one's feet up for.</summary>
internal sealed class WaitOverlay(SpaceCentreScreen centre) : Overlay
{
    private readonly List<(string Label, string Detail, double Until)> _choices = Choices(centre);
    internal override string Title => "Let time pass";
    internal override Vector2 Size => new(460, 150 + _choices.Count * 56);

    private static List<(string, string, double)> Choices(SpaceCentreScreen centre)
    {
        var career = centre.Career; var state = career.State;
        double now = state.TimeSeconds, day = career.Calendar.DaySeconds;
        string When(double t) => career.Day(t);
        var list = new List<(string, string, double)> { ("Until morning", When(centre.NextMorning), centre.NextMorning),
            ("Three days", When(now + 3 * day), now + 3 * day) };
        if (state.NextContractsAt > now)
            list.Add(("Until the next post", $"New work may come in · {When(state.NextContractsAt)}", state.NextContractsAt + 1));
        if (career.Campaign.Roster.Where(c => c.ReadyAt > now && c.Status == CrewStatus.Injured)
            .MinBy(c => c.ReadyAt) is { } patient)
            list.Add(($"Until {patient.Name.Split(' ')[0]} is on their feet", When(patient.ReadyAt), patient.ReadyAt + 1));
        double brings = career.Campaign.MonthlyGrant - career.Campaign.MonthlyUpkeep;
        list.Add(("Until the next grant", $"{(brings < 0 ? "−" : "")}{career.Money(Math.Abs(brings))} · {When(state.NextGrantAt)}", state.NextGrantAt + 1));
        foreach (var e in career.Campaign.Agenda.Where(e => e.Kind is AgendaKind.Story or AgendaKind.Opening).Take(3))
            list.Add((e.Kind == AgendaKind.Story ? $"Until the day: {e.Text}" : $"Until {e.Text} can begin", When(e.AtSeconds), e.AtSeconds + 1));
        list.Sort((a, b) => a.Item3.CompareTo(b.Item3)); return list;
    }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        canvas.Text(Fonts.Small, min, "You will be fetched if anything happens.", Theme.Color(Theme.Dim)); float y = min.Y + 30;
        foreach (var (label, detail, until) in _choices)
        {
            ImGui.SetCursorScreenPos(new(min.X - 10, y)); y += 56; if (!Kit.MenuItem(label, size.X + 20, detail, true, 52)) continue;
            stack.Clear(); centre.WaitUntil(until); return;
        }
    }
}

/// <summary>Everything anybody has said, newest at the bottom.</summary>
internal sealed class LogOverlay(Career career) : Overlay
{
    private bool _placed;
    internal override string Title => "What was said";
    internal override Vector2 Size => new(760, 640);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var spoken = career.Journal.Spoken;
        if (spoken.Count == 0)
        {
            canvas.Text(Fonts.Body, min + size / 2, "Nobody has said anything yet.", Theme.Color(Theme.Dim), new(.5f, .5f)); return;
        }
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("said", size + new Vector2(10, 0)); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float y = origin.Y, view = ImGui.GetWindowPos().Y; string day = "";
        foreach (var line in spoken)
        {
            string date = career.Day(line.TimeSeconds); 
            if (date != day)
            {
                day = date; list.Label(new(origin.X, y + 8), day, Theme.Color(Theme.Faint));
                list.Rule(new(origin.X + 110, y + 13), size.X - 120, Theme.Color(Theme.Line)); y += 30;
            }
            var lines = Fonts.Body.Wrap(line.Text, size.X - 80); float height = Math.Max(48, 22 + lines.Count * 19);
            if (y + height > view && y < view + size.Y)
            {
                var who = career.Campaign.Content.Characters.GetValueOrDefault(line.Speaker); Portrait.Draw(list, new(origin.X, y), 44, line.Speaker);
                list.Text(Fonts.Small, new(origin.X + 58, y + 2), who?.Name ?? line.Speaker, Theme.Color(Ink.Hex(who?.Color ?? "#C8D0D8")));
                for (int i = 0; i < lines.Count; i++) list.Text(Fonts.Body, new(origin.X + 58, y + 20 + i * 19), lines[i], Theme.Color(Theme.Text));
            }
            y += height + 10;
        }
        ImGui.SetCursorScreenPos(new(origin.X, y)); ImGui.Dummy(new(1, 1));
        if (!_placed) { _placed = true; ImGui.SetScrollHereY(1); }
        ImGui.EndChild();
    }
}
