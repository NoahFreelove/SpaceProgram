using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Scripting;

namespace Game.Core.Scripts;

public sealed partial class FlightComputer
{
    /// <summary>Everything as it stands, down to the instruction. Null while there is nothing to keep, so that a flight without scripts is saved as ever.</summary>
    internal ComputerSave? Save() => _scripts.Count == 0 && _waiting.Count == 0 && _talk == 0 ? null
        : new(_scripts.Select(Save).ToArray(), Pilot is null ? null : _scripts.IndexOf(Pilot), _grip, _active, _events.Count > 0 ? _events.ToArray() : null, (_word with { Left = _left is null ? null : _scripts.IndexOf(_left) }) is var word && word != new PilotsWord() ? word : null, _talk, _legs, _panels, _waiting.Count > 0 ? _waiting.ToArray() : null);
    private static ScriptSave Save(RunningScript s)
    {
        if (s.Kept is { } kept) return kept; var texts = s.Program.IsOwn && s.Machine is not null ? new SortedDictionary<string, string>(StringComparer.Ordinal) : null;
        if (texts is not null) foreach (var (file, text) in s.Texts) if (text is not null) texts[file] = text;
        return new(s.Program.Id, s.Program.Pack, s.Program.Name, s.Craft, s.State, s.Machine?.Save(), s.Machine is null ? null : s.Jobs.Select(j => j.Last).ToArray(), s.Lines.ToArray(), s.Problem, s.Details, s.IsOffControls, s.Had, 0, texts, s.Given, s.Said, s.Machine is null ? s.Stored : null);
    }

    /// <summary>Goes on from a save. What cannot go on says why; the flight goes on in any case.</summary>
    internal FlightComputer(FlightSession session, ComputerSave save) : this(session)
    {
        var there = session.Crafts.SelectMany(c => c.Loadout.Assembly.Sections.Select(p => p.Name).Append(c.VesselName)).ToHashSet(); RunningScript? pilot = null;
        for (int i = 0; i < (save.Scripts?.Length ?? 0); i++)
        {
            var s = save.Scripts![i]; if (s?.Id is null || s.Craft is not null && !there.Contains(s.Craft)) continue;
            var script = Restore(s); if (script.Craft is null && script.State != ScriptState.Away && !ScriptLibrary.IsMeantForEachFlight(session.Content, script.Program)) continue; _scripts.Add(script); if (save.Word?.Left == i && script is { Machine: not null, IsStranger: false }) _left = script; if (save.Pilot == i && script.IsStranger) script.Had = Within(save.Grip); if (save.Pilot == i && script is { State: ScriptState.Running, Machine: not null }) pilot = script;
        }
        if (save.Word is { Acts: >= 0 and < 1L << 60 } word) _word = word with { Hand = Math.Min(word.Hand, word.Acts), Warp = Math.Min(word.Warp, word.Acts), Left = null, LeftAt = Math.Clamp(word.LeftAt, 0, Now) };
        foreach (var script in _scripts) script.Given = Math.Min(script.Given, _word.Acts);
        _talk = Math.Clamp(save.Talk, 0, Minute); _legs = Math.Clamp(save.Legs, 0, Now); _panels = Math.Clamp(save.Panels, 0, Now); _active = save.Active ?? _active; _grip = Within(save.Grip);
        _waiting.AddRange((save.Waiting ?? []).OfType<WaitingLine>().Take(MostWaiting).Select(l => new WaitingLine(FoundMods.Printable(l.Who, GameInterface.WhoLength), FoundMods.Printable(l.Text, GameInterface.LineLength))).Where(l => l.Who.Length > 0 && l.Text.Length > 0));
        if (save.Events is { } events) _events.AddRange(events.Where(e => e is { Name: not null, Subject: not null, Text: not null } && GameInterface.Events.Contains(e.Name) && double.IsFinite(e.Time) && double.IsFinite(e.Amount)));
        if (pilot is not null && _grip is { } grip) { Pilot = pilot; Stick = new(grip.Pitch, grip.Roll, grip.Yaw); } else if (save.Pilot is not null) Release();
    }

    /// <summary>Levers and angles as far as they go. A save is a file, and anybody can write anything into it.</summary>
    private static Grip? Within(Grip? g) => g is null || !double.IsFinite(g.Throttle + g.CoursePitch + g.CourseHeading + g.Pitch + g.Roll + g.Yaw) || !Enum.IsDefined(g.Sas) || !Enum.IsDefined(g.Frame) ? null
        : new(Math.Clamp(g.Throttle, 0, 1), g.Sas, g.Frame, Math.Clamp(g.CoursePitch, -90, 90), Math.IEEERemainder(g.CourseHeading, 360) is var h && Math.Abs(g.CourseHeading) <= 360 ? g.CourseHeading : h, Math.Clamp(g.Pitch, -1, 1), Math.Clamp(g.Roll, -1, 1), Math.Clamp(g.Yaw, -1, 1));

    private RunningScript Restore(ScriptSave s)
    {
        s = s with { Name = FoundMods.Printable(s.Name ?? s.Id, 60), State = Enum.IsDefined(s.State) ? s.State : ScriptState.Stopped, Machine = s.State is ScriptState.Running or ScriptState.Aside ? s.Machine : null };
        var texts = (s.Texts ?? []).ToDictionary(t => t.Key, t => (string?)t.Value, StringComparer.Ordinal);
        var program = s.Pack is null ? new ScriptProgram(s.Id, s.Name, "", null, s.Id, ScriptProgram.OwnRights, texts.GetValueOrDefault) : ScriptLibrary.Find(Session.Content, s.Pack, s.Id);
        if (program is null) { var away = new RunningScript(this, new(s.Id, s.Name, "", s.Pack, s.Id, [], _ => null), s.Craft) { State = ScriptState.Away, Kept = s, Problem = "Its mod is not in use now" }; foreach (string? line in s.Lines ?? []) away.Print(line ?? ""); return away; }
        var script = new RunningScript(this, program, s.Craft) { State = s.State, Problem = OneLine(s.Problem), Details = SomeLines(s.Details), Texts = texts }; foreach (string? line in s.Lines ?? []) script.Print(line ?? "");
        script.Said = Math.Clamp(s.Said, 0, Minute); script.Given = s.Given; if (s.Craft is null) script.Stored = s.Machine ?? s.Storage;
        if (s.Machine is null) { if (script.State is ScriptState.Running or ScriptState.Aside) script.State = ScriptState.Stopped; return script; }
        script.IsOffControls = s.IsOffControls; script.Had = Within(s.Had);
        if (program.IsOwn)
        {
            // It is somebody else's until its very text is known. Then it waits, just as if the pilot had taken the controls from it.
            if (texts.Count <= MostFiles && texts.All(t => t.Value is null || ScriptLibrary.IsKnown(Session.Content, t.Key, t.Value))) Remember(script); else { script.IsStranger = true; script.State = ScriptState.Aside; }
        }
        try
        {
            var found = ScriptMachine.Restore(s.Machine, name => name == GameInterface.PreludeName ? GameInterface.Prelude : program.Read(name), GameInterface.Host, Limits, FindModule(script));
            if (found.IsExact) { script.GoOnWith(found.Machine, (s.Turns ?? []).Select(t => Math.Clamp(t, long.MinValue / 4, Now)).ToArray()); return script; }
            // Half way through a program that is no longer the same there is nowhere to go on from.
            if (s.Craft is null) { script.Begin(found.Machine, Now); script.Print("This script has changed, so it began again from the top."); return script; }
            script.End(ScriptState.Stopped); script.Problem = "It has changed since this flight was saved. Start it again."; return script;
        }
        catch (ScriptException ex) { script.End(ScriptState.Failed); script.Problem = OneLine(ex.Message); script.Details = SomeLines(ex.Message); }
        catch (ScriptSaveException ex) { script.End(ScriptState.Failed); script.Problem = OneLine(ex.Message); script.Details = SomeLines(ex.Message); }
        return script;
    }
}
