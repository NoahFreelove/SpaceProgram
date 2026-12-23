using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Scripts;
using ImGuiNET;

namespace Game.Client.Flight;

// The page of the drawer for the computer of the craft: programs that fly it, and scripts of mods that run beside the flight.
internal sealed partial class FlightHud
{
    private const int LinesShown = 10; private const float ComputerRow = 44, ComputerButton = 66;
    private OwnPrograms? _ownPrograms; private IReadOnlyList<ScriptProgram>? _own; private float _computerUsed = 300; private (string? Pack, string Id)? _openProgram;

    /// <summary>Hears what the scripts of this flight have to say, from its first tick; null when the screen closes.</summary>
    internal void Listen(FlightSession? session)
    {
        if (_heard is { } before) { before.Computer.Told -= OnScript; before.Computer.Spoke -= OnSpoken; }
        _heard = session; if (session is null) return; session.Computer.Told += OnScript; session.Computer.Spoke += OnSpoken;
        if (session.Computer.Here.FirstOrDefault(s => s.IsStranger) is { } stranger) Notify($"{stranger.Program.Name} came with this save. It waits on the Computer page", Theme.Accent, 8, Urgency.News);
    }
    private FlightSession? _heard;

    private void OnScript(ScriptNews news)
    {
        string name = news.Script.Program.Name;
        switch (news.Kind)
        {
            // The sign beside the speed says that it flies.
            case ScriptNewsKind.TookControls: Note($"{name} has the controls"); break;
            // Said as soon as the line before it has been read: somebody is holding the stick.
            case ScriptNewsKind.HandedOver: Now(news.Script.Craft is null ? $"You have the controls. {name} has let go of them" : $"You have the controls. {name} waits", Theme.Guide, 5); break;
            case ScriptNewsKind.Finished: Notify($"{name} has finished", Theme.Good, 4, Urgency.News, "script"); break;
            case ScriptNewsKind.Failed: Now($"{name} has stopped. {news.Script.Problem}", Theme.Warning, 9); break;
        }
        void Now(string text, Vector4 color, double seconds) { Notify(text, color, seconds, Urgency.Warning, "script"); Note(text); }
    }
    private void OnSpoken(string who, string text)
    {
        var known = Character(who); Say(new(known?.Name ?? who, text, known?.Role ?? "", Character: known?.Id) { IsFromScript = true });
    }
    private CharacterDefinition? Character(string who)
    {
        _characters ??= services.Content.All<CharacterDefinition>("characters").ToDictionary(c => c.Id, StringComparer.Ordinal); return _characters.GetValueOrDefault(who) ?? _characters.Values.FirstOrDefault(c => c.Name == who);
    }
    private Dictionary<string, CharacterDefinition>? _characters;

    /// <summary>Starts one of the player's own, as if its button had been pressed.</summary>
    internal void ShowProgram(string pack, string id) => _openProgram = (pack, id);
    internal void OpenProgram(FlightSession session, string file) { if (OwnPrograms.For(services).Look().FirstOrDefault(p => p.Id == file) is { } own) { session.Computer.Start(own); _openProgram = (null, file); } }

    // ---- the page -------------------------------------------------------

    private void ListPrograms(Canvas canvas, FlightSession session)
    {
        const float width = DrawerWidth - 20; var computer = session.Computer; var top = ImGui.GetCursorScreenPos(); float y = top.Y + 2;
        var store = _ownPrograms ??= OwnPrograms.For(services); _own ??= store.Look(); var there = computer.Here.ToList();
        // One that came with a save may have the name of the player's own. It is not that one.
        RunningScript? Of(ScriptProgram p) { var found = there.Find(s => s.Craft is not null && !s.IsStranger && s.Program.Pack == p.Pack && s.Program.Id == p.Id); if (found is not null) there.Remove(found); return found; }

        foreach (var p in ScriptLibrary.Programs(session.Content)) Row(p, Of(p));
        var mine = _own.Select(p => (Program: p, Script: Of(p))).ToArray(); var strangers = there.Where(s => s.IsStranger).ToArray(); var gone = there.Where(s => s.Craft is not null && !s.IsStranger).ToArray();
        Heading("Your own"); foreach (var (p, s) in mine) Row(p, s); foreach (var s in gone) Row(s.Program, s, isThere: false);
        Words(mine.Length == 0 ? "A program is a text file with the ending .lua. Put yours in this folder, or begin with a copy of one of those above." : "A file is read anew each time you press Start.", Theme.Dim); Words(Short(store.Folder), Theme.Text);
        y += 4; ImGui.SetCursorScreenPos(new(top.X + 6, y)); if (Kit.Button("Look again", new(94, 25), tip: "Finds files that are new in the folder")) _own = store.Look(); y += 34;
        if (strangers.Length > 0) { Heading("From this save"); foreach (var s in strangers) Row(s.Program, s, isThere: false); }
        var always = there.Where(s => s.Craft is null).ToArray(); if (always.Length > 0) { Heading("From your mods, in every flight"); foreach (var s in always) Row(s.Program, s); }
        _computerUsed = y - top.Y + 4; ImGui.SetCursorScreenPos(new(top.X, y)); ImGui.Dummy(new(1, 0));

        void Heading(string text) { y += 6; canvas.Rule(new(top.X + 6, y), width - 12, Theme.Color(Theme.Line)); y += 10; Kit.Caption(canvas, new(top.X + 6, y), width - 12, text); y += 18; }
        void Words(string text, Vector4 color, float indent = 6)
        {
            foreach (string line in Fonts.Small.Wrap(text, width - indent - 8)) { canvas.Text(Fonts.Small, new(top.X + indent, y + 8), line, Theme.Color(color), new(0, .5f)); y += 16; }
        }

        void Row(ScriptProgram p, RunningScript? s, bool isThere = true)
        {
            bool stranger = s is { IsStranger: true }; var key = (stranger ? " " : p.Pack, p.Id); ImGui.PushID($"{key}"); var min = new Vector2(top.X, y); bool open = _openProgram == key, runs = s?.State is ScriptState.Running or ScriptState.Aside, always = s is { Craft: null }; var (state, color) = Told(session, p, s); if (open && s?.State == ScriptState.Failed) state = "Stopped";
            if (Kit.Hit("row", min, new(width - ComputerButton - 8, ComputerRow - 2), out _, out float glow)) { _openProgram = open ? null : key; open = !open; }
            if (glow > 0 || open) canvas.Fill(min, min + new Vector2(width, ComputerRow - 2), Theme.Color(Theme.Raised, open ? 1 : glow * .8f), 4);
            if (session.Computer.Pilot is { } pilot && pilot == s) canvas.Fill(min + new Vector2(0, 6), min + new Vector2(3, ComputerRow - 8), Theme.Color(Theme.Guide), 1.5f);
            float room = width - ComputerButton - 20; canvas.Text(Fonts.Strong, min + new Vector2(10, 13), Fonts.Strong.Fit(p.Name, room), Theme.Color(Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, min + new Vector2(10, 30), Fonts.Small.Fit(state, room), Theme.Color(color), new(0, .5f));

            ImGui.SetCursorScreenPos(min + new Vector2(width - ComputerButton - 4, 8)); var size = new Vector2(ComputerButton, 26);
            if (stranger) { if (Kit.Button("Start", size, enabled: session.Telemetry.HasControl, tip: session.Telemetry.HasControl ? "It goes on where it was" : "The craft does not answer")) { computer.GoOn(s!); _openProgram = (p.Pack, p.Id); } }
            else if (s is not null && (s.State == ScriptState.Aside || s is { State: ScriptState.Running, IsOffControls: true })) { if (Kit.Button("Go on", size, ButtonKind.Primary, session.Telemetry.HasControl, "Gives the controls back to it")) computer.GoOn(s); }
            else if (runs) { if (Kit.Button("Stop", size, tip: always ? "It does nothing more, in this flight and those after it" : "The throttle and the nose stay as they are")) computer.Stop(s!); }
            else if (s?.State != ScriptState.Away && isThere && Kit.Button("Start", size, enabled: always || session.Telemetry.HasControl, tip: session.Telemetry.HasControl || always ? null : "The craft does not answer"))
            { if (always) computer.StartAgain(s!); else { computer.Start(p); _openProgram = (p.Pack, p.Id); } }
            y += ComputerRow; if (open) About(p, s, isThere); ImGui.PopID();
        }

        void About(ScriptProgram p, RunningScript? s, bool isThere)
        {
            float begins = y; y += 4; if (p.Description.Length > 0 && (s is not null || Fonts.Small.Width(p.Description) > width - ComputerButton - 20)) Words(p.Description, Theme.Dim, 10);
            if (p.Pack is { } pack && pack != ContentDatabase.CorePackId) Words($"From {session.Content.Packs.FirstOrDefault(m => m.Manifest.Id == pack)?.Manifest.Name ?? pack}", Theme.Dim, 10);
            if (s is { IsStranger: true }) Words("Nobody has started it on this computer yet, so it stands still. If you know it, press Start, and it goes on where it was.", Theme.Text, 10);
            if (s is not null)
            {
                if (s.Lines.Count > 0) { y += 6; foreach (string line in s.Lines.TakeLast(LinesShown)) Words(line.Replace('\t', ' '), Theme.Text, 10); }
                if (s.Details is { } wrong) { y += 6; foreach (string line in wrong.Split('\n')) Words(line.Trim(), s.State == ScriptState.Failed ? Theme.Warning : Theme.Dim, 10); }
            }
            float x = top.X + 10; y += 6;
            void Action(string label, float w, string tip, Action act) { ImGui.SetCursorScreenPos(new(x, y)); if (Kit.Button(label, new(w, 25), tip: tip)) act(); x += w + 6; }
            bool any = false; if (s is { State: ScriptState.Aside, Craft: not null }) { Action("Stop", 60, "It does nothing more", () => computer.Stop(s)); any = true; }
            if (s is { Craft: null, State: ScriptState.Failed, HasStored: true }) { Action("Start from nothing", 140, "Start goes on with what it has kept from earlier flights. This forgets that too", () => computer.StartAgain(s, fromNothing: true)); any = true; }
            if (p.Pack is not null && s?.Craft is not null | s is null) { Action("Make a copy", 104, "Puts a copy among your own programs, for you to change", () => Copy(p)); any = true; }
            if (s is { Craft: not null, IsOver: true } && !isThere) { Action("Take it off", 90, "The file is gone. This takes it off the list too", () => computer.Dismiss(s)); any = true; }
            y += any ? 32 : 0; canvas.Fill(new(top.X, begins), new(top.X + 2, y - 4), Theme.Color(Theme.Line), 1); y += 4;
        }
    }

    private void Copy(ScriptProgram program)
    {
        try { string file = _ownPrograms!.Take(program); _own = _ownPrograms.Look(); _openProgram = (null, file); Notify($"{file} is among your own programs now. Open it with any editor", Theme.Good, 6); }
        catch (InvalidDataException ex) { Notify($"No copy was made: {ex.Message}", Theme.Danger, 6); }
    }

    /// <summary>What becomes of it, in a line.</summary>
    private static (string Text, Vector4 Color) Told(FlightSession session, ScriptProgram p, RunningScript? s) => s?.State switch
    {
        null => (p.Description.Length > 0 ? p.Description : "Not started", Theme.Dim),
        ScriptState.Aside when s.IsStranger => ("Came with this save. Do you know it?", Theme.Warning), ScriptState.Aside => ("You have the controls. It waits", Theme.Accent),
        ScriptState.Running when s.IsOffControls => ("Running. You have the controls", Theme.Accent),
        ScriptState.Running => session.Computer.Pilot == s ? ("Flying the craft", Theme.Guide) : s.Craft is not null && !session.Telemetry.HasControl ? ("Waits until the craft answers", Theme.Warning) : ("Running", Theme.Good),
        ScriptState.Finished => ("Finished", Theme.Good), ScriptState.Failed => (s.Problem ?? "Stopped", Theme.Warning), ScriptState.Away => (s.Problem ?? "", Theme.Dim), _ => (s.Problem ?? "Stopped", Theme.Dim),
    };
    /// <summary>A path as people write it.</summary>
    private static string Short(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return home.Length > 1 && path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }
}
