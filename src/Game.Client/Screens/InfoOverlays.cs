using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Screens;

/// <summary>F1: every control, with the keys as they are bound now.</summary>
internal sealed class HelpOverlay : Overlay
{
    private static readonly (string Input, string Does)[] Mouse = [("Right drag", "Look around"), ("Scroll", "Zoom"), ("Click a part", "See and operate it"), ("Click the orbit", "Plan a burn on the map"), ("Double-click", "Focus a body on the map"), ("Esc", "Menu, or close a panel")];
    internal override string Title => "Controls";
    internal override Vector2 Size => new(900, 830);
    internal override bool KeyDown(OverlayStack stack, Silk.NET.Input.Key key) { if (stack.Services.Keys.ActionFor(key) != GameAction.Help) return false; stack.Pop(); return true; }
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        var keys = stack.Services.Keys; ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("help", size + new Vector2(12, 8)); ImGui.PopStyleVar(); var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float width = (size.X - 48) / 2, lowest = 0; const float cap = 104, line = 26;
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

/// <summary>Installed content packs and anything that went wrong while loading them.</summary>
internal sealed class ModsOverlay(ContentDatabase content) : Overlay
{
    internal override string Title => "Mods";
    internal override Vector2 Size => new(760, 600);
    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("mods", size - new Vector2(-8, 52)); ImGui.PopStyleVar(); var list = Canvas.Window; var at = ImGui.GetCursorScreenPos(); float top = at.Y, w = size.X - 4;
        foreach (var pack in content.Packs)
        {
            var m = pack.Manifest; var issues = content.Issues.Where(i => i.PackId == m.Id).ToArray(); var about = Fonts.Small.Wrap(m.Description, w - 32); float height = 50 + about.Count * 17; list.Fill(at, at + new Vector2(w, height), Theme.Color(new Vector4(.075f, .108f, .158f, .8f)), 5); list.Outline(at, at + new Vector2(w, height), Theme.Color(issues.Length > 0 ? Theme.Warning with { W = .6f } : Theme.Line), 5);
            float end = list.Text(Fonts.Strong, at + new Vector2(16, 22), m.Name, Theme.Color(Theme.Text), new(0, .5f)); list.Text(Fonts.Small, new(end + 10, at.Y + 23), m.Version + (m.Author.Length > 0 ? $" by {m.Author}" : ""), Theme.Color(Theme.Dim), new(0, .5f)); string state = issues.Length == 0 ? "Working" : issues.Length == 1 ? "1 problem" : $"{issues.Length} problems"; list.Text(Fonts.Small, at + new Vector2(w - 16, 23), state, Theme.Color(issues.Length == 0 ? Theme.Good : Theme.Warning), new(1, .5f));
            for (int i = 0; i < about.Count; i++) list.Text(Fonts.Small, at + new Vector2(16, 44 + i * 17), about[i], Theme.Color(Theme.Dim), new(0, .5f)); at.Y += height + 8;
        }
        if (content.Issues.Count > 0)
        {
            at.Y += 10; Kit.Caption(list, at, w, "Problems", Theme.Warning); at.Y += 22;
            foreach (var issue in content.Issues) { list.Text(Fonts.Strong, at + new Vector2(0, 8), $"{issue.PackId} · {Relative(issue)}", Theme.Color(Theme.Text), new(0, .5f)); at.Y += 20; foreach (string line in Fonts.Small.Wrap(issue.Message, w)) { list.Text(Fonts.Small, at + new Vector2(0, 7), line, Theme.Color(Theme.Dim), new(0, .5f)); at.Y += 16; } at.Y += 10; }
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
        canvas.Text(Fonts.Small, new(min.X, min.Y + size.Y - 26), "Put mods in this folder and restart the game", Theme.Color(Theme.Dim), new(0, .5f)); canvas.Text(Fonts.Small, new(min.X, min.Y + size.Y - 8), Fonts.Small.Fit(UserPaths.Mods, size.X), Theme.Color(Theme.Text), new(0, .5f));
    }
    /// <summary>Path inside the pack; the folder above it means nothing to a player.</summary>
    private string Relative(ContentIssue issue) { string? root = content.Packs.FirstOrDefault(p => p.Manifest.Id == issue.PackId)?.Directory; return root is not null && issue.Path.StartsWith(root, StringComparison.Ordinal) ? Path.GetRelativePath(root, issue.Path) : Path.GetFileName(issue.Path) is { Length: > 0 } name ? name : issue.Path; }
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
        ImGui.SetCursorScreenPos(min); ImGui.BeginChild("credits", size); var list = Canvas.Window; var origin = ImGui.GetCursorScreenPos(); float y = origin.Y + 8, x = min.X + size.X / 2;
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
