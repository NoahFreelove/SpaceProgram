using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Content;
using ImGuiNET;

namespace Game.Client.Screens;

/// <summary>Every mod there is with a switch, and beside it what the game knows about the one that is looked at.</summary>
/// <param name="shown">What to list; what the game is running with when left out.</param>
internal sealed class ModsOverlay(GameServices services, ContentDatabase? shown = null, ModCare? decisions = null) : Overlay
{
    /// <summary>More problems of one mod than anybody reads here; <c>--check-content</c> lists the rest.</summary>
    private const int MostProblems = 30, MostThings = 8;
    private const float ListWidth = 384, RowHeight = 46, SearchFrom = 11;
    private static readonly string[] Shelves = ["Waiting for you", "In use", "Switched off", "Cannot be used"];
    /// <param name="Mod">Null for something in the folder that turned out not to be a mod.</param>
    /// <param name="Shelf">Where it was when the page was opened. It stays there, so that nothing runs away from under the pointer.</param>
    private sealed record Entry(LoadedPack? Mod, string Id, string Name, int Shelf, bool Running, IReadOnlyList<ContentIssue> Problems);

    private readonly ContentDatabase _content = shown ?? services.Content; private readonly ModCare _care = decisions ?? (shown is null ? services.Mods : new(shown.Found));
    private readonly HashSet<string> _touched = new(StringComparer.Ordinal); private IReadOnlyList<Entry>? _entries; private Entry? _chosen; private string _search = "";
    /// <summary>The mod to begin with, by its id.</summary>
    internal string? Wanted { get; init; }
    internal override string Title => "Mods";
    internal override Vector2 Size => new(900, 680);
    internal override void Closed() { _care.LeftAlone(Entries.Select(e => e.Mod).OfType<LoadedPack>()); _care.Heard(all: true); _care.Save(); }

    // ---- what there is --------------------------------------------------

    private IReadOnlyList<Entry> Entries => _entries ??= Look();
    private Entry[] Look()
    {
        var now = _care.Look(); var ids = now.Packs.Select(p => p.Manifest.Id).ToHashSet(StringComparer.Ordinal); var issues = _content.Issues.Concat(now.Issues).Distinct().ToArray();
        var mods = now.Packs.Select(p => new Entry(p, p.Manifest.Id, p.Manifest.Name, _care.State(p) switch { ModState.On => 1, ModState.Off => 2, _ => 0 },
            _content.Packs.Any(r => r.Manifest.Id == p.Manifest.Id), issues.Where(i => i.PackId.Split(", ").Contains(p.Manifest.Id)).ToArray()));
        var others = now.Issues.Where(i => !ids.Contains(i.PackId)).GroupBy(i => i.PackId).Select(g => new Entry(null, g.Key, g.Key, 3, false, g.ToArray()));
        return mods.Concat(others).OrderBy(e => e.Shelf).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id, StringComparer.Ordinal).ToArray();
    }
    private bool IsOn(Entry entry) => entry.Mod is { } mod && _care.State(mod) == ModState.On;
    private void Use(Entry entry, bool on) { _care.Use(entry.Mod!, on); _touched.Add(entry.Id); }
    private string NameOf(string id) => Entries.FirstOrDefault(e => e.Id == id)?.Name ?? id;

    /// <summary>The one thing about a mod that matters most at this moment.</summary>
    private (string Text, Vector4 Color) State(Entry entry)
    {
        if (entry.Mod is not { } mod) return ("The game cannot read this", Theme.Dim);
        var state = _care.State(mod);
        if (_touched.Contains(entry.Id) && state == ModState.On != entry.Running) return state == ModState.On ? ("On from the next start", Theme.Accent) : ("Off from the next start", Theme.Accent);
        if (state == ModState.Changed) return ("Changed since you switched it on", Theme.Accent);
        if (state == ModState.New) return ("New, and off until you switch it on", Theme.Accent);
        if (state == ModState.On && !entry.Running) return entry.Problems.Count > 0 ? ("Not in use, because of a problem", Theme.Warning) : ("Left out this time", Theme.Warning);
        if (state == ModState.On && entry.Problems.Count > 0) return (entry.Problems.Count == 1 ? "1 problem" : $"{entry.Problems.Count} problems", Theme.Warning);
        var shared = Shared(mod); if (shared.Length == 0) return (By(mod), Theme.Dim);
        return (shared.Length > 1 ? $"Shares things with {shared.Length} other mods" : $"Shares {Things(shared[0].Things.Count)} with {Other(shared[0], mod).Manifest.Name}", Theme.Dim);
    }
    private ModConflict[] Shared(LoadedPack mod) => _content.Conflicts.Where(c => c.Earlier.Manifest.Id == mod.Manifest.Id || c.Later.Manifest.Id == mod.Manifest.Id).ToArray();
    private static LoadedPack Other(ModConflict conflict, LoadedPack mod) => conflict.Later.Manifest.Id == mod.Manifest.Id ? conflict.Earlier : conflict.Later;
    private static string Things(int count) => count == 1 ? "1 thing" : $"{count:N0} things";
    private static string By(LoadedPack mod) => mod.Manifest is var m && m.Version.Length > 0 ? m.Version + (m.Author.Length > 0 ? $" by {m.Author}" : "") : m.Author.Length > 0 ? $"by {m.Author}" : "";

    // ---- the page -------------------------------------------------------

    internal override void Draw(OverlayStack stack, Canvas canvas, Vector2 min, Vector2 size)
    {
        float foot = min.Y + size.Y, tall = size.Y - 58; canvas.Rule(new(min.X, foot - 44), size.X, Theme.Color(Theme.Line));
        if (Entries.Count > 0) canvas.Text(Fonts.Small, new(min.X, foot - 24), _touched.Count > 0 ? "The game does what you chose here from its next start on." : "What you switch here takes effect the next time the game starts.",
            Theme.Color(_touched.Count > 0 ? Theme.Accent : Theme.Dim), new(0, .5f));
        float end = canvas.Text(Fonts.Small, new(min.X, foot - 4), "Mods go in this folder:", Theme.Color(Theme.Dim), new(0, .5f)); canvas.Text(Fonts.Small, new(end + 8, foot - 4), Fonts.Small.Fit(UserPaths.Mods, min.X + size.X - end - 8), Theme.Color(Theme.Text), new(0, .5f));
        if (Entries.Count == 0) { Nothing(canvas, min, new(size.X, tall)); return; }

        float top = min.Y;
        if (Entries.Count >= SearchFrom) { ImGui.SetCursorScreenPos(new(min.X, top)); Kit.Field("##find", ref _search, 40, ListWidth - 4, "Find a mod", "Find a mod by its name"); top += 42; }
        var fitting = Entries.Where(e => _search.Length == 0 || e.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase) || e.Id.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (_chosen is null || !fitting.Contains(_chosen)) _chosen = _chosen is null && Wanted is not null ? fitting.FirstOrDefault(e => e.Id == Wanted) ?? fitting.FirstOrDefault() : fitting.FirstOrDefault();
        ImGui.SetCursorScreenPos(new(min.X, top)); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("mods", new(ListWidth + 8, min.Y + tall - top)); ImGui.PopStyleVar(); Focus.Region();
        var list = Canvas.Window; var at = ImGui.GetCursorScreenPos(); int shelf = -1;
        foreach (var entry in fitting)
        {
            if (entry.Shelf != shelf) { if (shelf >= 0) at.Y += 8; shelf = entry.Shelf; Kit.Caption(list, at + new Vector2(0, 4), ListWidth - 4, Shelves[shelf]); at.Y += 22; }
            Row(list, entry, at, new(ListWidth - 4, RowHeight)); at.Y += RowHeight + 5;
        }
        if (fitting.Length == 0) list.Text(Fonts.Small, at + new Vector2(0, 14), "None of them is called that.", Theme.Color(Theme.Dim), new(0, .5f));
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();
        if (_chosen is not null) About(_chosen, new(min.X + ListWidth + 28, min.Y), new(size.X - ListWidth - 28, tall));
    }

    /// <summary>What a mod is, for whoever has never seen one.</summary>
    private static void Nothing(Canvas canvas, Vector2 min, Vector2 size)
    {
        float y = min.Y + size.Y / 2 - 88; canvas.Text(Fonts.Number, new(min.X + size.X / 2, y), "No mods yet", Theme.Color(Theme.Text), new(.5f, .5f)); y += 36;
        foreach (string text in new[] { "A mod is something other players have made for this game: a part, a mission, a sound, sometimes a whole world.",
            "It comes as a .zip file or as a folder. Put it into the folder below as it is, and open this page again.", "Nothing you put there is used before you switch it on here." })
        {
            foreach (string line in Fonts.Body.Wrap(text, 580)) { canvas.Text(Fonts.Body, new(min.X + size.X / 2, y), line, Theme.Color(Theme.Dim), new(.5f, .5f)); y += 21; }
            y += 9;
        }
    }

    private void Row(Canvas canvas, Entry entry, Vector2 min, Vector2 size)
    {
        ImGui.PushID(entry.Id); bool can = entry.Mod is not null, on = IsOn(entry), chosen = entry == _chosen;
        // With a pad the whole row is the switch, and what stands beside it follows along.
        bool clicked = Kit.Hit("mod", min, Focus.On || !can ? size : size - new Vector2(62, 0), out bool over, out float glow); if (clicked || over && Focus.On) _chosen = entry;
        var max = min + size; canvas.Fill(min, max, Theme.Color(chosen ? new(.15f, .205f, .28f, 1) : Theme.Mix(new(.075f, .108f, .158f, .8f), new(.12f, .165f, .23f, 1), glow)), 5);
        canvas.Outline(min, max, Theme.Color(chosen ? Theme.Accent : Theme.Line, chosen ? .8f : 1), 5); float right = can ? 70 : 14;
        if (can && Focus.On) { Kit.Switch(canvas, new(max.X - 54, min.Y + 12), Kit.Ease(ImGui.GetID("on"), on), glow); if (clicked) Use(entry, !on); }
        else if (can) { ImGui.SetCursorScreenPos(new(max.X - 54, min.Y + 12)); if (Kit.Toggle("use", ref on, on ? "Do not use this mod" : "Use this mod")) { _chosen = entry; Use(entry, on); } }
        var (state, color) = State(entry); canvas.Text(Fonts.Strong, min + new Vector2(14, 15), Fonts.Strong.Fit(entry.Name, size.X - 14 - right), Theme.Color(on || chosen ? Theme.Text : Theme.Dim), new(0, .5f));
        canvas.Text(Fonts.Small, min + new Vector2(14, 33), Fonts.Small.Fit(state, size.X - 14 - right), Theme.Color(color), new(0, .5f)); ImGui.PopID();
    }

    // ---- one of them ----------------------------------------------------

    private void About(Entry entry, Vector2 min, Vector2 size)
    {
        var state = entry.Mod is { } m ? _care.State(m) : ModState.Off; bool ask = state is ModState.New or ModState.Changed, write = entry.Mod is not null && state is ModState.On or ModState.Changed && _care.CanBeWorkedOn(entry.Mod!);
        float below = (ask ? 48 : 0) + (write ? 56 : 0); ImGui.PushID(entry.Id);
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.BeginChild("about", size - new Vector2(-8, below)); ImGui.PopStyleVar(); Focus.Region(main: true);
        var canvas = Canvas.Window; var at = ImGui.GetCursorScreenPos(); float width = size.X - 4;
        void Say(string text, Vector4 color, UiFont? font = null, float line = 18) { font ??= Fonts.Small; foreach (string part in font.Wrap(text, width)) { canvas.Text(font, at + new Vector2(0, 8), part, Theme.Color(color), new(0, .5f)); at.Y += line; } }
        void Heading(string text, Vector4? color = null) { at.Y += 14; Kit.Caption(canvas, at, width, text, color); at.Y += 20; }
        Say(entry.Name, Theme.Text, Fonts.Number, 26);
        if (entry.Mod is { } mod)
        {
            if (By(mod) is { Length: > 0 } by) Say(by, Theme.Dim);
            if (mod.Manifest.Description.Length > 0) { at.Y += 8; Say(mod.Manifest.Description, Theme.Text); }
            if (state == ModState.Changed) { Heading("Changed", Theme.Accent); Say("Changed since you switched it on. That is what happens when you put a newer version in its place. It stays off until you say that this one is fine too.", Theme.Text); }
            Heading("What is in it");
            // Worked out from the files. A label for scripts goes here as soon as a mod can have any, and says what they may do.
            foreach (var label in mod.Labels) if (label == ModLabel.Content) Say("Content. " + char.ToUpperInvariant(Kinds(mod)[0]) + Kinds(mod)[1..] + ".", Theme.Text);
            if (mod.Labels.Count == 0) Say("Nothing that the game has a use for.", Theme.Dim);
            Say(mod.IsArchive ? $"In the file {Path.GetFileName(mod.Directory)}" : $"In the folder {Path.GetFileName(mod.Directory)}", Theme.Dim);
            Needs(mod); Clashes(mod);
        }
        if (entry.Problems.Count > 0)
        {
            Heading(entry.Mod is null ? "Why" : "Problems", entry.Mod is null ? null : Theme.Warning);
            if (entry.Mod is not null && entry.Running) { Say("What is listed here was left out. The game uses its own version instead, or goes without.", Theme.Dim); at.Y += 6; }
            foreach (var issue in entry.Problems.Take(MostProblems))
            {
                if (Inside(entry, issue) is { } file) Say(file, Theme.Text, Fonts.Strong, 19); Say(issue.Message, entry.Mod is null ? Theme.Text : Theme.Dim, line: 17); at.Y += 8;
            }
            if (entry.Problems.Count > MostProblems) Say($"and {entry.Problems.Count - MostProblems:N0} more", Theme.Dim);
        }
        ImGui.SetCursorScreenPos(at); ImGui.Dummy(new(1, 1)); ImGui.EndChild();

        canvas = Canvas.Window; float y = min.Y + size.Y;
        if (ask)
        {
            ImGui.SetCursorScreenPos(new(min.X + size.X - 210, y - 36)); if (Kit.Button(state == ModState.New ? "Switch it on" : "Use it as it is now", new(210, 36), ButtonKind.Primary)) Use(entry, true);
            y -= 48;
        }
        if (write)
        {
            bool mine = _care.IsWorkedOn(entry.Mod!); ImGui.SetCursorScreenPos(new(min.X, y - 34)); if (Kit.Toggle("mine", ref mine, "For people who write mods")) { _care.WorkOn(entry.Mod!, mine); _touched.Add(entry.Id); }
            canvas.Text(Fonts.Strong, new(min.X + 52, y - 30), "I am working on this one", Theme.Color(mine ? Theme.Text : Theme.Dim), new(0, .5f));
            canvas.Text(Fonts.Small, new(min.X + 52, y - 13), "It may change without the game asking you about it.", Theme.Color(Theme.Dim), new(0, .5f));
        }
        ImGui.PopID();

        void Needs(LoadedPack mod)
        {
            if (mod.Manifest.Dependencies is not { Length: > 0 } needs) return; Heading("Needs");
            foreach (string id in needs)
            {
                var other = Entries.FirstOrDefault(e => e.Id == id && e.Mod is not null); string? trouble = other is null ? "which is not there" : IsOn(other) ? null : "which is off";
                Say(trouble is null ? NameOf(id) : $"{NameOf(id)}, {trouble}", trouble is null ? Theme.Text : Theme.Warning);
            }
        }
        void Clashes(LoadedPack mod)
        {
            var conflicts = Shared(mod); if (conflicts.Length == 0) return; Heading("Shared with other mods");
            foreach (var c in conflicts.Take(MostProblems))
            {
                int count = c.Things.Count; Say($"{mod.Manifest.Name} changes {Things(count)} that {Other(c, mod).Manifest.Name} also changes:", Theme.Text);
                Say(string.Join(", ", c.Things.Take(MostThings).Select(t => $"{t.Name} ({t.Kind})")) + (count > MostThings ? $" and {count - MostThings:N0} more" : ""), Theme.Dim);
                Say($"{c.Later.Manifest.Name} wins, because it is loaded after {c.Earlier.Manifest.Name}.", Theme.Text); at.Y += 8;
            }
        }
    }

    private static string Kinds(LoadedPack mod)
    {
        var kinds = mod.Kinds.Select(k => ContentKinds.Many(k)).Distinct().ToArray(); return kinds.Length < 2 ? string.Concat(kinds) : $"{string.Join(", ", kinds[..^1])} and {kinds[^1]}";
    }
    /// <summary>The file inside the mod; the folder above means nothing to a player.</summary>
    private static string? Inside(Entry entry, ContentIssue issue)
    {
        string? inside = entry.Mod is { } mod && issue.Path.StartsWith(mod.Directory, StringComparison.Ordinal) ? Path.GetRelativePath(mod.Directory, issue.Path) : null;
        return inside is null or "." ? null : inside;
    }
}
