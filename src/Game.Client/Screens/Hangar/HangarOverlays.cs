using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Craft;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens.Hangar;

/// <summary>The hangar's own Esc menu.</summary>
internal sealed class HangarMenuOverlay(HangarScreen hangar) : Overlay
{
    internal override string Title => hangar.Request.Title;
    internal override Vector2 Size => new(420, 480);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        bool any = hangar.Design.Parts.Count > 0;
        canvas.Text(Fonts.Strong, min + new Vector2(0, 2), any ? hangar.Design.Name : "Nothing on the floor", Theme.Color(Theme.Accent));
        float y = min.Y + 40;
        bool Item(string label, bool enabled = true, string? detail = null)
        {
            ImGui.SetCursorScreenPos(new(min.X - 10, y)); y += detail is null ? 44 : 54;
            return Kit.MenuItem(label, size.X + 20, detail, enabled, detail is null ? 42 : 52);
        }
        if (Item("Back to work")) stack.Pop();
        if (Item("New craft")) hangar.StartNew();
        if (Item("Open a craft")) hangar.Open();
        if (Item("Save", any)) hangar.Save(stack.Clear);
        if (Item("Settings")) stack.Push(new SettingsOverlay(stack.Services));
        if (Item("Controls")) stack.Push(new HangarHelpOverlay());
        if (Item(hangar.Request.LeaveLabel, detail: "Your work will be here when you come back")) hangar.Leave();
    }
}

/// <summary>Before another design takes the place of one that was not saved.</summary>
internal sealed class UnsavedOverlay(string name, Action save, Action discard) : Overlay
{
    internal override string Title => "Save your craft first?";
    internal override Vector2 Size => new(500, 200);
    internal override bool CloseButton => false;
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var lines = Fonts.Body.Wrap($"\"{name}\" has changes that are not saved. They will be gone once something else stands on the floor.", size.X);
        for (int i = 0; i < lines.Count; i++) canvas.Text(Fonts.Body, min + new Vector2(0, 4 + i * 20), lines[i], Theme.Color(Theme.Text));
        float y = min.Y + size.Y - 36, right = min.X + size.X;
        ImGui.SetCursorScreenPos(new(min.X, y)); if (Kit.Button("Don't save", new(120, 36), ButtonKind.Danger)) { stack.Pop(); discard(); return; }
        ImGui.SetCursorScreenPos(new(right - 230, y)); if (Kit.Button("Cancel", new(100, 36))) { stack.Pop(); return; }
        ImGui.SetCursorScreenPos(new(right - 120, y)); if (Kit.Button("Save", new(120, 36), ButtonKind.Primary)) { stack.Pop(); save(); }
    }
}

/// <summary>Name and description of the craft on the floor.</summary>
internal sealed class CraftNameOverlay(CraftDesign design, string action, Action<string, string> done) : Overlay
{
    private string _name = design.Name == CraftDesign.Empty().Name ? "" : design.Name, _about = design.Description; private bool _focus = true;
    internal override string Title => "Name your craft";
    internal override Vector2 Size => new(560, 350);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        canvas.Label(min + new Vector2(0, 2), "Name", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(min + new Vector2(0, 18));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, 10));
        bool enter = Kit.Field("##name", ref _name, 48, size.X, "Name of the craft", "Something you would say on the radio", ImGuiInputTextFlags.EnterReturnsTrue, _focus); _focus = false;
        canvas.Label(min + new Vector2(0, 70), "Description", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(min + new Vector2(0, 86));
        Kit.Field("##about", ref _about, 400, size.X, "Description", tall: 104); ImGui.PopStyleVar();
        ImGui.SetCursorScreenPos(new(min.X + size.X - 130, min.Y + size.Y - 36)); bool named = _name.Trim().Length > 0;
        if (Kit.Button(action, new(130, 36), ButtonKind.Primary, named) || enter && named) { stack.Pop(); done(_name.Trim(), _about.Trim()); }
    }
}

/// <summary>Reads out what is wrong with a craft before it rolls out, and lets the player decide.</summary>
internal sealed class PreflightOverlay(string name, IReadOnlyList<PreflightNote> notes, bool chooseStart, Action<LaunchKind> launch,
    Action<string> show) : Overlay
{
    private static readonly (string Name, string About, LaunchKind Kind)[] Starts =
    [
        ("Launch pad", "Fuelled and ready. Fly the whole way up.", LaunchKind.Pad), ("Low orbit", "Already circling Terra with full tanks.", LaunchKind.Orbit),
        ("Descent", "Falling towards the surface. For trying out landings.", LaunchKind.Descent),
    ];
    private readonly IReadOnlyList<string>[] _lines = notes.Select(n => Fonts.Body.Wrap(n.Text, 430)).ToArray(); private int _start;
    private bool Blocked => notes.Any(n => n.Blocks);
    internal override string Title => Blocked ? "Not ready to fly" : notes.Count > 0 ? "Before you go" : "Where does it start?";
    internal override Vector2 Size => new(560, 190 + ListHeight + (chooseStart ? 92 : 0));
    private float ListHeight => Math.Min(300, _lines.Sum(l => l.Count * 20 + 14) + 4);

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        string opening = Blocked ? $"{name} cannot leave the building like this." : notes.Count == 0 ? $"{name} checks out." : notes.Count == 1
            ? $"{name} can fly. One thing, though." : $"{name} can fly. A few things, though.";
        canvas.Text(Fonts.Body, min + new Vector2(0, 2), opening, Theme.Color(Theme.Dim)); DrawNotes(new(min.X, min.Y + 32), size.X);
        float y = min.Y + 38 + ListHeight;
        if (chooseStart && !Blocked)
        {
            canvas.Label(new(min.X, y + 2), "Start from", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(new(min.X, y + 18));
            _start = Kit.Segmented("start", Starts.Select(s => s.Name).ToArray(), _start, size.X, 32);
            canvas.Text(Fonts.Small, new(min.X, y + 64), Starts[_start].About, Theme.Color(Theme.Dim), new(0, .5f));
        }
        float bottom = min.Y + size.Y - 36, right = min.X + size.X;
        ImGui.SetCursorScreenPos(new(right - (Blocked ? 170 : 320), bottom));
        if (Kit.Button("Back to the hangar", new(170, 36), Blocked ? ButtonKind.Primary : ButtonKind.Normal)) stack.Pop();
        if (Blocked) return;
        ImGui.SetCursorScreenPos(new(right - 140, bottom));
        if (Kit.Button(notes.Count > 0 ? "Launch anyway" : "Launch", new(140, 36), ButtonKind.Primary)) launch(Starts[_start].Kind);
    }

    private void DrawNotes(Vector2 min, float width)
    {
        if (notes.Count == 0) return;
        ImGui.SetCursorScreenPos(min - new Vector2(8, 0)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("notes", new(width + 16, ListHeight)); ImGui.PopStyleVar(); Focus.Region();
        var canvas = Canvas.Window; var at = ImGui.GetCursorScreenPos();
        for (int i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            float height = _lines[i].Count * 20 + 12;
            bool clicked = Kit.Hit("note" + i, at, new(width + 16, height), out _, out float glow);
            var color = note.Blocks ? Theme.Danger : Theme.Warning;
            if (note.PartId is { } part)
            {
                if (glow > 0) canvas.Fill(at, at + new Vector2(width + 16, height), Theme.Color(Theme.Raised, glow * .8f), 4);
                canvas.Text(Fonts.Small, at + new Vector2(width + 4, height / 2), "Show", Theme.Color(Theme.Mix(Theme.Dim, Theme.Accent, glow)),
                    new(1, .5f));
                if (clicked) { ImGui.EndChild(); show(part); return; }
            }
            Icons.Draw(canvas, Icon.Warning, at + new Vector2(18, 16), 8, Theme.Color(color), 1.5f);
            for (int l = 0; l < _lines[i].Count; l++)
                canvas.Text(Fonts.Body, at + new Vector2(38, 16 + l * 20), _lines[i][l], Theme.Color(Theme.Text), new(0, .5f));
            at.Y += height + 2;
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
    }
}

/// <summary>Keys and mouse in the hangar, or the buttons of a pad.</summary>
internal sealed class HangarHelpOverlay : Overlay
{
    private static readonly (string Input, string Does)[] Mouse =
    [
        ("Click a card", "Take a part from the shelf"), ("Click", "Attach a part, or pick one up"),
            ("Shift + click", "Attach it and keep another in hand"), ("Alt + click", "Copy a part with all it carries"),
        ("Right click", "Put it back, or open a part's menu"), ("Drop on the shelf", "Throw it away"), ("Drag", "Look around"),
            ("Shift + right drag", "Move the view up and down"), ("Scroll", "Zoom to the pointer"),
        ("Esc", "Let go, or open the menu"),
    ];
    private static readonly PadPage[] Pages = [PadPage.Hangar, PadPage.HangarLeft, PadPage.Menus]; private int _page;
    internal override string Title => "Working in the hangar";
    internal override Vector2 Size => new(860, Focus.Shown ? 700 : 500);
    internal override bool KeyDown(OverlayStack stack, Key key)
    {
        if (stack.Services.Keys.ActionFor(key) != GameAction.Help) return false; stack.Pop(); return true;
    }
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        if (Focus.Shown) { PadPicture.DrawPages(stack.Services.Pad, canvas, min, size, Pages, ref _page); return; }
        float half = (size.X - 48) / 2, y = min.Y; Kit.Caption(canvas, new(min.X, y + 6), half, "Mouse"); y += 28;
        foreach (var (input, does) in Mouse)
        {
            canvas.Text(Fonts.Small, new(min.X, y + 11), input, Theme.Color(Theme.Accent), new(0, .5f));
            canvas.Text(Fonts.Body, new(min.X + 126, y + 11), does, Theme.Color(Theme.Text), new(0, .5f)); y += 29;
        }
        float x = min.X + half + 48; y = min.Y; Kit.Caption(canvas, new(x, y + 6), half, "Keys"); y += 28;
        foreach (var a in KeyMap.Actions.Where(a => a.Hangar))
        {
            Kit.KeyCap(canvas, new(x, y + 11), stack.Services.Keys.NameOf(a.Action));
            canvas.Text(Fonts.Body, new(x + 78, y + 11), a.Name, Theme.Color(Theme.Text), new(0, .5f)); y += 27;
        }
    }
}
