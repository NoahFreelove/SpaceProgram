using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Screens;

/// <summary>F1: every control, with the keys as they are bound now, or the buttons for whoever holds a pad.</summary>
internal sealed class HelpOverlay : Overlay
{
    private static readonly (string Input, string Does)[] Mouse = [("Right drag", "Look around"), ("Scroll", "Zoom"), ("Click a part", "See and operate it"), ("Touch a small sign", "Open the instrument waiting there"), ("Click the orbit", "Plan a burn on the map"), ("Double-click", "Focus a body on the map"), ("Esc", "Menu, or close a panel")];
    private static readonly PadPage[] Pages = [PadPage.Cockpit, PadPage.CockpitLeft, PadPage.CockpitRight, PadPage.Map, PadPage.Menus]; private int _page;
    internal override string Title => "Controls";
    internal override Vector2 Size => new(900, Focus.Shown ? 720 : 830);
    internal override bool KeyDown(OverlayStack stack, Silk.NET.Input.Key key) { if (stack.Services.Keys.ActionFor(key) != GameAction.Help) return false; stack.Pop(); return true; }
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        if (Focus.Shown) { PadPicture.DrawPages(stack.Services.Pad, canvas, min, size, Pages, ref _page); return; }
        var keys = stack.Services.Keys; ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("help", size + new Vector2(12, 8)); ImGui.PopStyleVar(); Focus.Region(); var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float width = (size.X - 48) / 2, lowest = 0; const float cap = 104, line = 26;
        foreach (var (groups, column) in SettingsOverlay.Columns())
        {
            float x = origin.X + column * (width + 48), y = origin.Y;
            foreach (var group in groups.Where(g => g.Key != KeyMap.HangarGroup)) { Kit.Caption(list, new(x, y + 6), width, group.Key); y += 26; foreach (var a in group) { Kit.KeyCap(list, new(x, y + 11), keys.NameOf(a.Action)); list.Text(Fonts.Body, new(x + cap, y + 11), a.Name, Theme.Color(Theme.Text), new(0, .5f)); y += line; } y += 10; }
            if (column == 1) { Kit.Caption(list, new(x, y + 6), width, "Mouse"); y += 26; foreach (var (input, does) in Mouse) { list.Text(Fonts.Small, new(x, y + 11), input, Theme.Color(Theme.Accent), new(0, .5f)); list.Text(Fonts.Body, new(x + cap, y + 11), does, Theme.Color(Theme.Text), new(0, .5f)); y += line - 3; } }
            lowest = Math.Max(lowest, y - origin.Y);
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(0, lowest)); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
    }
}

/// <summary>Says why there are no mods this time, after a start with them that never got as far as the menu.</summary>
/// <param name="listed">False when the mods could not even be looked at.</param>
internal sealed class LeftOutOverlay(GameServices services, bool listed) : Overlay
{
    private string Text => "The last time the game started with mods it stopped before this menu came up, "
        + "so this time they were left out. They will be tried again at the next start.\n"
        + (listed ? "If it stops again, switch off the mod you added last."
            : $"Looking through them stopped it too. Take the mod you added last out of {UserPaths.Mods}.");
    internal override string Title => "Started without mods";
    internal override Vector2 Size => new(500, 190 + Lines(452).Length * 20);
    private string[] Lines(float width) => Text.Split('\n').SelectMany(p => Fonts.Body.Wrap(p, width)).ToArray();
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var lines = Lines(size.X);
        for (int i = 0; i < lines.Length; i++) canvas.Text(Fonts.Body, min + new Vector2(0, 4 + i * 20), lines[i], Theme.Color(Theme.Text));
        ImGui.SetCursorScreenPos(new(min.X + size.X - 290, min.Y + size.Y - 36)); if (Kit.Button("Carry on", new(140, 36))) stack.Pop();
        ImGui.SetCursorScreenPos(new(min.X + size.X - 140, min.Y + size.Y - 36));
        if (Kit.Button("Choose mods", new(140, 36), ButtonKind.Primary, listed)) { stack.Pop(); stack.Push(new ModsOverlay(services)); }
    }
}

/// <summary>Explains a last time that ended without the game being able to say why.</summary>
/// <param name="left">What it wanted said, or nothing when it was simply gone.</param>
internal sealed class CutShortOverlay(string left) : Overlay
{
    private readonly string _text = (left.Length > 0 ? left : "The last time, the game ended without closing: it was stopped from outside, the computer went off, or the graphics driver failed.")
        + "\n \nIn a flight the game saves by itself every few minutes. Continue takes you to the last save, and the clock beside a career under Load game leads to earlier ones.";
    private string[] Lines(float width) => _text.Split('\n').SelectMany(p => Fonts.Body.Wrap(p, width)).ToArray();
    internal override string Title => "Last time";
    internal override Vector2 Size => new(600, 180 + Lines(552).Length * 20);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var lines = Lines(size.X); for (int i = 0; i < lines.Length; i++) canvas.Text(Fonts.Body, min + new Vector2(0, 4 + i * 20), lines[i], Theme.Color(Theme.Text));
        ImGui.SetCursorScreenPos(new(min.X + size.X - 140, min.Y + size.Y - 36)); if (Kit.Button("Carry on", new(140, 36), ButtonKind.Primary)) stack.Pop();
    }
}

/// <param name="Id">Unique across packs.</param>
internal sealed record CreditSection(string Id, string Title, string[] Lines, int Order = 100);

internal sealed class CreditsOverlay(ContentDatabase content) : Overlay
{
    private readonly CreditSection[] _sections = content.All<CreditSection>("credits").OrderBy(s => s.Order).ToArray();
    internal override string Title => "Credits";
    internal override Vector2 Size => new(560, 520);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min); ImGui.BeginChild("credits", size); Focus.Region(); var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float y = origin.Y + 8, x = min.X + size.X / 2;
        foreach (var s in _sections) { list.Text(Fonts.Label, new(x, y), s.Title.ToUpperInvariant(), Theme.Color(Theme.Accent), new(.5f, 0)); y += 22; foreach (string line in s.Lines) { list.Text(Fonts.Body, new(x, y), line, Theme.Color(Theme.Text), new(.5f, 0)); y += 22; } y += 22; }
        ImGui.SetCursorScreenPos(new(origin.X, y)); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
    }
}

internal sealed class SandboxOverlay : Overlay
{
    private static readonly (string Name, string About, LaunchKind Kind)[] Starts = [("Launch pad", "Fuelled and ready. Fly the whole way up.", LaunchKind.Pad), ("Low orbit", "Already circling Terra, tanks full. Good for trying the map.", LaunchKind.Orbit), ("Descent", "Falling towards the surface. Land it.", LaunchKind.Descent)];
    internal override string Title => "Sandbox flight";
    internal override Vector2 Size => new(560, 340);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    { for (int i = 0; i < Starts.Length; i++) { ImGui.SetCursorScreenPos(new(min.X - 10, min.Y + i * 72)); if (Kit.MenuItem(Starts[i].Name, size.X + 20, Starts[i].About, height: 64)) GameFlow.Sandbox(stack.Services, Starts[i].Kind); } }
}
