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

/// <summary>Installed mods, a switch for each, and anything that went wrong with them.</summary>
/// <param name="shown">What to list; what the game is running with when left out.</param>
internal sealed class ModsOverlay(GameServices services, ContentDatabase? shown = null) : Overlay
{
    /// <summary>More than anybody reads here; <c>--check-content</c> lists the rest.</summary>
    private const int MostShown = 60;
    private readonly ContentDatabase _content = shown ?? services.Content; private readonly HashSet<string> _touched = new(StringComparer.Ordinal);
    internal override string Title => "Mods";
    internal override Vector2 Size => new(760, 640);
    internal override void Closed() { if (!services.IsCapture && _touched.Count > 0) services.Settings.Save(); }

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("mods", size - new Vector2(-8, 66));
        ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var at = ImGui.GetCursorScreenPos(); float w = size.X - 4; var issues = _content.Issues;
        var mods = _content.Packs.Skip(1).Concat(_content.Idle).OrderBy(p => p.Manifest.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Manifest.Id, StringComparer.Ordinal).ToArray();
        foreach (var pack in mods.Prepend(_content.Packs[0]))
        {
            var m = pack.Manifest; int problems = issues.Count(i => i.PackId == m.Id); var about = Fonts.Small.Wrap(m.Description, w - 100).Take(6).ToArray();
            float height = 50 + about.Length * 17;
            bool wanted = services.Settings.Uses(m.Id), core = pack == _content.Packs[0], running = _content.Packs.Contains(pack);
            var (state, color) = core ? ("Always on", Theme.Dim)
                : wanted != running && (!wanted || problems == 0) ? (wanted ? "On at the next start" : "Off at the next start", Theme.Accent)
                : !running ? wanted ? ("Not loaded", Theme.Warning) : ("Switched off", Theme.Dim)
                : problems switch { 0 => ("Working", Theme.Good), 1 => ("1 problem", Theme.Warning), int n => ($"{n} problems", Theme.Warning) };
            list.Fill(at, at + new Vector2(w, height), Theme.Color(new Vector4(.075f, .108f, .158f, .8f)), 5);
            list.Outline(at, at + new Vector2(w, height), Theme.Color(problems > 0 && wanted ? Theme.Warning with { W = .6f } : Theme.Line), 5);
            float right = w - 16;
            if (!core)
            {
                ImGui.SetCursorScreenPos(at + new Vector2(w - 56, 12)); ImGui.PushID(m.Id);
                if (Kit.Toggle("use", ref wanted, wanted ? "Do not use this mod" : "Use this mod")) { services.Settings.Use(m.Id, wanted); _touched.Add(m.Id); }
                ImGui.PopID(); right = w - 68;
            }
            float end = list.Text(Fonts.Strong, at + new Vector2(16, 22), Fonts.Strong.Fit(m.Name, w * .42f), Theme.Color(running ? Theme.Text : Theme.Dim),
                new(0, .5f));
            float free = at.X + right - Fonts.Small.Width(state) - 14 - (end + 10);
            if (free > 30) list.Text(Fonts.Small, new(end + 10, at.Y + 23), Fonts.Small.Fit(m.Version + (m.Author.Length > 0 ? $" by {m.Author}" : ""), free),
                Theme.Color(Theme.Dim), new(0, .5f));
            list.Text(Fonts.Small, at + new Vector2(right, 23), state, Theme.Color(color), new(1, .5f));
            for (int i = 0; i < about.Length; i++) list.Text(Fonts.Small, at + new Vector2(16, 44 + i * 17), about[i], Theme.Color(Theme.Dim), new(0, .5f));
            at.Y += height + 8;
        }
        if (mods.Length == 0) { list.Text(Fonts.Small, at + new Vector2(16, 14), "No mods found", Theme.Color(Theme.Dim), new(0, .5f)); at.Y += 28; }
        if (issues.Count > 0)
        {
            at.Y += 10; Kit.Caption(list, at, w, "Problems", Theme.Warning); at.Y += 22;
            list.Text(Fonts.Small, at + new Vector2(0, 7), "What is listed here was left out. The game uses its own version instead, or goes without.",
                Theme.Color(Theme.Dim), new(0, .5f));
            at.Y += 26;
            foreach (var issue in issues.Take(MostShown))
            {
                list.Text(Fonts.Strong, at + new Vector2(0, 8), Fonts.Strong.Fit(Heading(issue), w), Theme.Color(Theme.Text), new(0, .5f)); at.Y += 20;
                foreach (string line in Fonts.Small.Wrap(issue.Message, w))
                {
                    list.Text(Fonts.Small, at + new Vector2(0, 7), line, Theme.Color(Theme.Dim), new(0, .5f)); at.Y += 16;
                }
                at.Y += 10;
            }
            if (issues.Count > MostShown)
            {
                list.Text(Fonts.Small, at + new Vector2(0, 7), $"and {issues.Count - MostShown:N0} more", Theme.Color(Theme.Dim), new(0, .5f)); at.Y += 20;
            }
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild(); float foot = min.Y + size.Y;
        canvas.Text(Fonts.Small, new(min.X, foot - 44), "Switches, and mods you add or remove, take effect the next time the game starts.",
            Theme.Color(_touched.Count > 0 ? Theme.Accent : Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Small, new(min.X, foot - 26), "Mods go in this folder:", Theme.Color(Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Small, new(min.X, foot - 8), Fonts.Small.Fit(UserPaths.Mods, size.X), Theme.Color(Theme.Text), new(0, .5f));
    }

    /// <summary>The mod, and the file inside it; the folder above means nothing to a player.</summary>
    private string Heading(ContentIssue issue)
    {
        var pack = _content.Packs.Concat(_content.Idle).FirstOrDefault(p => p.Manifest.Id == issue.PackId); string who = pack?.Manifest.Name ?? issue.PackId;
        bool inside = pack is not null && issue.Path.StartsWith(pack.Directory, StringComparison.Ordinal);
        string where = inside ? Path.GetRelativePath(pack!.Directory, issue.Path) : Path.GetFileName(issue.Path);
        return where is "" or "." || where == issue.PackId ? who : $"{who} \u00b7 {where}";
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
