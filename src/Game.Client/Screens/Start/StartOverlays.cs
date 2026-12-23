using System;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using ImGuiNET;

namespace Game.Client.Screens.Start;

/// <summary>The sandbox has two doors: build something first, or fly at once.</summary>
internal sealed class SandboxOverlay : Overlay
{
    internal override string Title => "Sandbox";
    internal override Vector2 Size => new(560, 260);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(new(min.X - 10, min.Y)); if (Kit.MenuItem("Into the hangar", size.X + 20, "Build a craft, or take one from the shelf, and roll it out to any world.", height: 64)) GameFlow.Hangar(stack.Services);
        ImGui.SetCursorScreenPos(new(min.X - 10, min.Y + 72)); if (Kit.MenuItem("Straight to a flight", size.X + 20, "A craft is fuelled. Choose a world and a way to begin.", height: 64)) GameFlow.Sandbox(stack.Services);
    }
}

/// <summary>Which events of the universe shall happen during this flight. None, unless somebody asks.</summary>
internal sealed class StartEventsOverlay(StartChoice choice) : Overlay
{
    internal override string Title => "What else is going to happen?";
    internal override Vector2 Size => new(640, 580);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        canvas.Text(Fonts.Body, min + new Vector2(0, 2), "Dates count from the start of the flight. Warp ahead to be there.", Theme.Color(Theme.Dim));
        ImGui.SetCursorScreenPos(min + new Vector2(-8, 32)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("sets", new(size.X + 16, size.Y - 32 - 50)); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var at = ImGui.GetCursorScreenPos(); float width = size.X + 4;
        foreach (var set in choice.Sets())
        {
            var lines = Fonts.Small.Wrap(set.Description.Length > 0 ? set.Description : "Nobody has said what this is.", width - 90); float height = 40 + lines.Count * 17; bool on = choice.Events.Contains(set.Id);
            if (Kit.Hit(set.Name, at, new(width, height), out _, out float glow)) { on = !on; if (on) choice.Events.Add(set.Id); else choice.Events.Remove(set.Id); }
            if (glow > 0) list.Fill(at, at + new Vector2(width, height), Theme.Color(new Vector4(.5f, .7f, .9f, .08f), glow), 5);
            Vector2 box = at + new Vector2(12, 12); list.Outline(box, box + new Vector2(18), Theme.Color(on ? Theme.Accent : Theme.Line with { W = .5f }), 4); if (on) { list.Fill(box, box + new Vector2(18), Theme.Color(Theme.Accent, .2f), 4); Icons.Draw(list, Icon.Check, box + new Vector2(9), 6, Theme.Color(Theme.Accent), 2); }
            list.Text(Fonts.Strong, at + new Vector2(44, 12), set.Name, Theme.Color(Theme.Text)); for (int i = 0; i < lines.Count; i++) list.Text(Fonts.Small, at + new Vector2(44, 33 + i * 17), lines[i], Theme.Color(Theme.Dim)); at.Y += height + 4;
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
        ImGui.SetCursorScreenPos(new(min.X + size.X - 130, min.Y + size.Y - 36)); if (Kit.Button("Done", new(130, 36), ButtonKind.Primary)) stack.Pop();
        ImGui.SetCursorScreenPos(new(min.X, min.Y + size.Y - 36)); if (choice.Events.Count > 0 && Kit.Button("None of them", new(130, 36))) choice.Events.Clear();
    }
}

/// <summary>Behind the menu button of a pad.</summary>
internal sealed class StartMenuOverlay(StartScreen start) : Overlay
{
    internal override string Title => "Before the flight";
    internal override Vector2 Size => new(420, 300);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float y = min.Y; bool Item(string label) { ImGui.SetCursorScreenPos(new(min.X - 10, y)); y += 46; return Kit.MenuItem(label, size.X + 20); }
        if (Item("Go on choosing")) stack.Pop(); if (Item("Settings")) stack.Push(new SettingsOverlay(stack.Services)); if (Item("Controls")) stack.Push(new HelpOverlay()); if (Item(start.Request.BackLabel)) start.Request.Back();
    }
}
