using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>The one form there is to fill in.</summary>
internal sealed class NewCareerOverlay(CareerStore store) : Overlay
{
    private string _name = "Meridian", _seed = ""; private string? _problem;
    internal override string Title => "New career";
    internal override Vector2 Size => new(620, 420);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float y = min.Y;
        canvas.Text(Fonts.Body, new(min.X, y), "A cape, a fence, a kettle, and a rocket. It needs somebody in charge.", Theme.Color(Theme.Dim));
        y += 42;
        bool enter = Field("What the programme is called", "name", ref _name, 40, null);
        enter |= Field("Luck (optional)", "seed", ref _seed, 24, "Any word or number. The same one deals the same contracts and recruits.");
        if (_problem is not null) canvas.Text(Fonts.Small, new(min.X, min.Y + size.Y - 20), _problem, Theme.Color(Theme.Danger), new(0, .5f));
        ImGui.SetCursorScreenPos(new(min.X + size.X - 200, min.Y + size.Y - 40));
        if (!Kit.Button("Take the job", new(200, 40), ButtonKind.Primary) && !enter) return;
        try
        {
            CareerFlow.Begin(stack.Services, store, _name, _seed);
        }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { _problem = ex.Message; }

        bool Field(string label, string id, ref string text, uint most, string? note)
        {
            canvas.Label(new(min.X, y), label, Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(new(min.X, y + 18));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, (38 - ImGui.GetFontSize()) / 2));
            bool done = Kit.Field("##" + id, ref text, most, size.X, label, flags: ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.PopStyleVar();
            if (note is not null) canvas.Text(Fonts.Small, new(min.X, y + 64), note, Theme.Color(Theme.Faint));
            y += 78; return done;
        }
    }
}

/// <summary>Careers and sandbox flights that were put away.</summary>
/// <param name="open">Folder of the career being played, which is not offered.</param>
/// <param name="problem">Why the last attempt to open one failed, when the player comes from there.</param>
internal sealed class LoadOverlay(CareerStore careers, SaveStore flights, string? open = null, string? problem = null) : Overlay
{
    private static readonly string[] Names = ["Careers",
        "Sandbox flights"]; private IReadOnlyList<CareerEntry> _entries = careers.List(); private readonly SavesOverlay _flights =
        new(flights); private string? _problem = problem; private int _tab;
    internal override string Title => "Load game";
    internal override Vector2 Size => new(760, 640);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min); _tab = Kit.Segmented("kind", Names, _tab, 380, 32, true); min.Y += 48; size.Y -= 48;
        if (_tab == 1) { _flights.Draw(stack, canvas, min, size); return; }
        if (_problem is not null)
        {
            foreach (string l in Fonts.Small.Wrap(_problem, size.X))
            {
                canvas.Text(Fonts.Small, min + new Vector2(0, 4), l, Theme.Color(Theme.Danger)); min.Y += 18; size.Y -= 18;
            }
            min.Y += 8; size.Y -= 8;
        }
        var shown = _entries.Where(e => e.Folder != open).ToArray();
        if (shown.Length == 0)
        {
            canvas.Text(Fonts.Body, min + size / 2, open is null ? "No careers yet. Somebody has to be the first." : "There are no others.",
                Theme.Color(Theme.Dim), new(.5f, .5f));
            return;
        }
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("careers", size + new Vector2(8, 0)); ImGui.PopStyleVar(); Focus.Region(); var list = Canvas.Window;
        var origin = ImGui.GetCursorScreenPos(); const float row = 84;
        for (int i = 0; i < shown.Length; i++) if (Row(stack, list, shown[i], origin + new Vector2(0, i * (row + 8)), new(size.X - 4, row))) break;
        ImGui.EndChild();
    }

    private bool Row(OverlayStack stack, Canvas canvas, CareerEntry e, Vector2 min, Vector2 size)
    {
        ImGui.PushID(e.Folder); bool broken = e.Problem is not null; ImGui.SetNextItemAllowOverlap();
        bool clicked = Kit.Hit("row", min, size, out _, out float glow) && !broken;
        if (broken) glow = 0;
        var max = min + size; float x = min.X + 20, right = max.X - 56;
        canvas.Fill(min, max, Theme.Color(Theme.Mix(new(.075f, .108f, .158f, .8f), new(.13f, .18f, .25f, 1), glow)), 5);
        canvas.Outline(min, max, Theme.Color(Theme.Mix(Theme.Line, Theme.Accent, glow * .7f)), 5);
        canvas.Fill(min + new Vector2(0, 8), new(min.X + 3, max.Y - 8), Theme.Color(broken ? Theme.Danger : Theme.Accent), 1.5f);
        canvas.Text(Fonts.Number, new(x, min.Y + 25), Fonts.Number.Fit(e.Title, size.X - 280), Theme.Color(broken ? Theme.Dim : Theme.Text),
            new(0, .5f));
        if (e.Written > DateTime.UnixEpoch)
            canvas.Text(Fonts.Small, new(right, min.Y + 25), SaveStore.When(e.Written, DateTime.Now), Theme.Color(Theme.Dim), new(1, .5f));
        bool changed = false; float past = 0;
        if (broken)
        {
            canvas.Text(Fonts.Small, new(x, min.Y + 47), $"{e.Problem}.", Theme.Color(Theme.Warning), new(0, .5f));
            canvas.Text(Fonts.Small, new(x, min.Y + 65), e.Earlier is null ? "There is no earlier one to go back to. The file has been left as it is."
                : Fonts.Small.Fit($"The one from {EarlierSavesOverlay.When(e.Earlier)} is fine · {e.Earlier.Situation}", size.X - 250), Theme.Color(Theme.Dim), new(0, .5f));
            ImGui.SetCursorScreenPos(new(right - 140, min.Y + 41));
            if (e.Earlier is { } fine && Kit.Button("Open that one", new(140, 30), ButtonKind.Primary))
            {
                _problem = CareerFlow.Open(stack.Services, careers, e.Folder, fine.File, stack); _entries = careers.List(); changed = true;
            }
        }
        else
        {
            canvas.Text(Fonts.Small, new(x, min.Y + 47), $"Act {MissionRoom.Roman(e.Act)} · {e.Date}", Theme.Color(Theme.Dim), new(0, .5f));
            canvas.Text(Fonts.Small, new(x, min.Y + 65), Fonts.Small.Fit(e.Situation, size.X - 280), Theme.Color(Theme.Accent), new(0, .5f));
            canvas.Text(Fonts.Strong, new(right, min.Y + 58), $"{Game.Core.Campaigns.Units.Count(Math.Floor(e.Funds))}", Theme.Color(Theme.Text),
                new(1, .5f));
            Marks.Draw(canvas, Mark.Funds, new(right - Fonts.Strong.Width(Game.Core.Campaigns.Units.Count(Math.Floor(e.Funds))) - 13, min.Y + 58),
                6.5f, Theme.Color(Marks.Funds), 1.2f);
        }
        if (Kit.Hit("delete", new(max.X - 44, min.Y + 9), new(32, 32), out _, out float hot, "Delete"))
        {
            stack.Push(new ConfirmOverlay("Close the programme?", $"\"{e.Title}\" and everything it did will be gone for good.", "Delete", () =>
            {
                _problem = CareerFlow.Delete(stack.Services, careers, e); _entries = careers.List();
            }));
            changed = true;
        }
        else if (Kit.Hit("earlier", new(max.X - 44, min.Y + 43), new(32, 32), out _, out past, "Earlier saves"))
        {
            stack.Push(new EarlierSavesOverlay(careers, e)); changed = true;
        }
        else if (clicked) { _problem = CareerFlow.Open(stack.Services, careers, e.Folder, ask: stack); _entries = careers.List(); changed = true; }
        EarlierSavesOverlay.Clock(canvas, new(max.X - 28, min.Y + 59), Theme.Color(Theme.Mix(Theme.Faint, Theme.Accent, past)));
        Icons.Draw(canvas, Icon.Close, new(max.X - 28, min.Y + 25), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Danger, hot)), 1.6f);
        ImGui.PopID(); return changed;
    }
}
