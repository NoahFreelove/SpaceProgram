using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using ImGuiNET;

namespace Game.Client.Screens;

/// <summary>Save browser. With a flight it also stores that flight; without one it only opens saves.</summary>
internal sealed class SavesOverlay(SaveStore store, FlightScreen? saving = null) : Overlay
{
    private IReadOnlyList<SaveEntry> _entries = store.List(); private string _name = saving is null ? "" : saving.Session.Active.VesselName; private string? _problem;
    internal override string Title => saving is null ? "Load game" : "Save game";
    internal override Vector2 Size => new(720, 600);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float y = min.Y;
        if (saving is not null)
        {
            canvas.Label(new(min.X, y + 2), "Name", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(new(min.X, y + 18)); ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, (36 - ImGui.GetFontSize()) / 2));
            bool enter = Kit.Field("##name", ref _name, 60, size.X - 130, "Name of the save", flags: ImGuiInputTextFlags.EnterReturnsTrue); ImGui.PopStyleVar(); ImGui.SetCursorScreenPos(new(min.X + size.X - 118, y + 18));
            if (Kit.Button("Save", new(118, 36), ButtonKind.Primary) || enter) Store(stack, null); y += 72;
        }
        if (_problem is not null) { canvas.Text(Fonts.Small, new(min.X, y + 6), _problem, Theme.Color(Theme.Danger)); y += 28; }
        if (_entries.Count == 0) { canvas.Text(Fonts.Body, new(min.X + size.X / 2, y + (min.Y + size.Y - y) / 2), "No saved games yet", Theme.Color(Theme.Dim), new(.5f, .5f)); return; }
        ImGui.SetCursorScreenPos(new(min.X, y)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("rows", new(size.X + 8, min.Y + size.Y - y)); ImGui.PopStyleVar(); Focus.Region(); var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); DateTime now = DateTime.Now; const float row = 66;
        for (int i = 0; i < _entries.Count; i++) if (Row(stack, list, _entries[i], origin + new Vector2(0, i * (row + 6)), new(size.X - 4, row), now)) break;
        ImGui.EndChild();
    }

    private bool Row(OverlayStack stack, Canvas canvas, SaveEntry e, Vector2 min, Vector2 size, DateTime now)
    {
        ImGui.PushID(e.Path); bool broken = e.Problem is not null, changed = false; ImGui.SetNextItemAllowOverlap(); bool clicked = Kit.Hit("row", min, size, out _, out float glow); var max = min + size;
        canvas.Fill(min, max, Theme.Color(Theme.Mix(new(.075f, .108f, .158f, .8f), new(.13f, .18f, .25f, 1), glow)), 5); canvas.Outline(min, max, Theme.Color(Theme.Mix(Theme.Line, Theme.Accent, glow * .7f)), 5); float x = min.X + 16, right = max.X - 52;
        canvas.Text(Fonts.Strong, new(x, min.Y + 23), Fonts.Strong.Fit(e.Title, size.X - 240), Theme.Color(broken ? Theme.Dim : Theme.Text), new(0, .5f)); canvas.Text(Fonts.Small, new(right, min.Y + 23), SaveStore.When(e.Written, now), Theme.Color(Theme.Dim), new(1, .5f));
        string detail = broken ? e.Problem! : e.Craft.Length == 0 || e.Craft == e.Title ? e.Situation : $"{e.Craft} · {e.Situation}"; canvas.Text(Fonts.Small, new(x, min.Y + 45), Fonts.Small.Fit(detail, size.X - 240), Theme.Color(broken ? Theme.Warning : Theme.Dim), new(0, .5f)); canvas.Text(Fonts.Small, new(right, min.Y + 45), e.Clock, Theme.Color(Theme.Dim), new(1, .5f));
        if (Kit.Hit("delete", new(max.X - 42, min.Y + 17), new(32, 32), out _, out float hot, "Delete")) { stack.Push(new ConfirmOverlay("Delete this save?", $"\"{e.Title}\" will be gone for good.", "Delete", () => { _problem = store.Delete(e); _entries = store.List(); })); changed = true; }
        else if (clicked && saving is not null) { stack.Push(new ConfirmOverlay("Replace this save?", $"\"{e.Title}\" will be overwritten with the current flight.", "Replace", () => Store(stack, e))); changed = true; }
        else if (clicked) _problem = GameFlow.Load(stack.Services, store, e, stack);
        Icons.Draw(canvas, Icon.Close, new(max.X - 26, min.Y + 33), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Danger, hot)), 1.6f); ImGui.PopID(); return changed;
    }
    private void Store(OverlayStack stack, SaveEntry? over)
    {
        try { store.Write(saving!.Session, over?.Title ?? _name, over is null ? null : System.IO.Path.GetFileNameWithoutExtension(over.Path)); stack.Pop(); saving.Saved(); saving.Hud.Notify("Game saved", Theme.Good); }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { _problem = $"Could not save, because {SafeFile.Say(ex)}."; }
    }
}
