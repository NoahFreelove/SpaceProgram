using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>What a career looked like before: a few of the last hour, then one for each day of playing.</summary>
internal sealed class EarlierSavesOverlay(CareerStore store, CareerEntry career) : Overlay
{
    private readonly IReadOnlyList<CareerEntry> _entries = store.Earlier(career.Folder); private string? _problem;
    internal override string Title => $"Earlier saves of {career.Title}";
    internal override Vector2 Size => new(640, 540);

    internal static string When(CareerEntry entry) => SaveStore.When(entry.Written, DateTime.Now) is var when && when.StartsWith("Today", StringComparison.Ordinal) ? when["Today, ".Length..]
        : char.ToLowerInvariant(when[0]) + when[1..];
    /// <summary>A clock face, for going back in time.</summary>
    internal static void Clock(Canvas canvas, Vector2 middle, uint color)
    {
        canvas.Ring(middle, 7, color, 1.4f); canvas.Line(middle, middle - new Vector2(0, 4.5f), color, 1.4f); canvas.Line(middle, middle + new Vector2(3.2f, 1.5f), color, 1.4f);
    }

    private string Before(GameServices services, CareerEntry entry, (string Why, string[] Mods, int More) made)
    {
        // A mod that is gone is still known by name to what was saved with it.
        var noted = new[] { entry.Mods, entry.Past, career.Mods, career.Past }.SelectMany(m => m ?? []).ToArray();
        string names = string.Join(", ", made.Mods.Select(id => services.Content.Found.Packs.FirstOrDefault(p => p.Manifest.Id == id)?.Manifest.Name ?? noted.FirstOrDefault(m => m.Id == id)?.Title ?? id)) + (made.More > 0 ? $" and {made.More} more" : "");
        return made.Why switch { CareerStore.Without => $"Before going on without {names}", CareerStore.Changed => $"Before {names} changed", _ => $"Before {names}" };
    }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float y = min.Y;
        void Say(string text, Vector4 color)
        {
            foreach (string line in Fonts.Small.Wrap(text, size.X)) { canvas.Text(Fonts.Small, new(min.X, y), line, Theme.Color(color)); y += 18; }
        }
        if (_problem is not null) Say(_problem, Theme.Danger);
        Say(_entries.Count == 0 ? "There are none yet. The game keeps one every ten minutes or so while a career is played."
            : "Opening one puts the career back to that moment. How it stands now is kept in this list as well.", Theme.Dim);
        y += 10; ImGui.SetCursorScreenPos(new(min.X, y)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("earlier", new(size.X + 8, min.Y + size.Y - y)); ImGui.PopStyleVar(); Focus.Region(); var list = Canvas.Window; var at = ImGui.GetCursorScreenPos();
        foreach (var e in _entries)
        {
            ImGui.PushID(e.File); var row = new Vector2(size.X - 4, 50); bool chosen = Kit.Hit("row", at, row, out _, out float glow);
            list.Fill(at, at + row, Theme.Color(Theme.Mix(new(.075f, .108f, .158f, .8f), new(.13f, .18f, .25f, 1), glow)), 5);
            list.Outline(at, at + row, Theme.Color(Theme.Mix(Theme.Line, Theme.Accent, glow * .7f)), 5);
            list.Text(Fonts.Strong, at + new Vector2(16, 17), SaveStore.When(e.Written, DateTime.Now), Theme.Color(Theme.Text), new(0, .5f));
            list.Text(Fonts.Small, at + new Vector2(16, 35), Fonts.Small.Fit(e.Situation, row.X - 220), Theme.Color(Theme.Accent), new(0, .5f));
            list.Text(Fonts.Small, at + new Vector2(row.X - 16, 17), $"Act {MissionRoom.Roman(e.Act)} · {e.Date}", Theme.Color(Theme.Dim), new(1, .5f));
            string kind = e.File switch { CareerStore.Quick => "Quicksave", CareerStore.Launch => "Before the last launch", _ => CareerStore.BeforeMods(e.File) is { } mods ? Before(stack.Services, e, mods) : CareerStore.NameOf(e.File) ?? "" };
            float room = row.X - 48 - Fonts.Small.Width(Fonts.Small.Fit(e.Situation, row.X - 220));
            list.Text(Fonts.Small, at + new Vector2(row.X - 16, 35), Fonts.Small.Fit(kind, room), Theme.Color(Theme.Dim), new(1, .5f));
            ImGui.PopID(); at.Y += 56; if (!chosen) continue;
            _problem = CareerFlow.Open(stack.Services, store, e.Folder, e.File, stack); break;
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
    }
}
