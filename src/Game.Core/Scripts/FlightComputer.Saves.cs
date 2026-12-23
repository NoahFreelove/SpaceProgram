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
    internal ComputerSave? Save() => _scripts.Count == 0 ? null
        : new(_scripts.Select(Save).ToArray(), Pilot is null ? null : _scripts.IndexOf(Pilot), _grip, _active, _events.Count > 0 ? _events.ToArray() : null, (_word with { Left = _left is null ? null : _scripts.IndexOf(_left) }) is var word && word != new PilotsWord() ? word : null);
    private static ScriptSave Save(RunningScript s)
    {
        if (s.Kept is { } kept) return kept; var texts = s.Program.IsOwn && s.Machine is not null ? new SortedDictionary<string, string>(StringComparer.Ordinal) : null;
        if (texts is not null) foreach (var (file, text) in s.Texts) if (text is not null) texts[file] = text;
        return new(s.Program.Id, s.Program.Pack, s.Program.Name, s.Craft, s.State, s.Machine?.Save(), s.Machine is null ? null : s.Jobs.Select(j => j.Last).ToArray(), s.Lines.ToArray(), s.Problem, s.Details, s.IsOffControls, s.Had, s.SpeaksUntil, texts, s.Given);
    }

    /// <summary>Goes on from a save. What cannot go on says why; the flight goes on in any case.</summary>
    internal FlightComputer(FlightSession session, ComputerSave save) : this(session)
    {
        var there = session.Crafts.SelectMany(c => c.Loadout.Assembly.Sections.Select(p => p.Name).Append(c.VesselName)).ToHashSet(); RunningScript? pilot = null;
        for (int i = 0; i < (save.Scripts?.Length ?? 0); i++)
        {
            var s = save.Scripts![i]; if (s is null || s.Craft is not null && !there.Contains(s.Craft)) continue;
            var script = Restore(s); _scripts.Add(script); if (save.Word?.Left == i && script.Machine is not null) _left = script; if (save.Pilot == i && script is { State: ScriptState.Running, Machine: not null }) pilot = script;
        }
        _word = (save.Word ?? _word) with { Left = null }; _active = save.Active ?? _active; _grip = save.Grip; if (save.Events is { } events) _events.AddRange(events.OfType<ScriptEvent>());
        if (pilot is not null && save.Grip is { } grip) { Pilot = pilot; Stick = new(grip.Pitch, grip.Roll, grip.Yaw); } else if (save.Pilot is not null) Release();
    }

    private RunningScript Restore(ScriptSave s)
    {
        var texts = (s.Texts ?? []).ToDictionary(t => t.Key, t => (string?)t.Value, StringComparer.Ordinal);
        var program = s.Pack is null ? new ScriptProgram(s.Id, s.Name, "", null, s.Id, ScriptProgram.OwnRights, texts.GetValueOrDefault) : ScriptLibrary.Find(Session.Content, s.Pack, s.Id);
        if (program is null) { var away = new RunningScript(this, new(s.Id, s.Name, "", s.Pack, s.Id, [], _ => null), s.Craft) { State = ScriptState.Away, Kept = s, Problem = "Its mod is not in use now" }; foreach (string? line in s.Lines ?? []) away.Print(line ?? ""); return away; }
        var script = new RunningScript(this, program, s.Craft) { State = s.State, Problem = s.Problem, Details = s.Details, Texts = texts }; foreach (string? line in s.Lines ?? []) script.Print(line ?? "");
        if (s.Machine is null) { if (script.State is ScriptState.Running or ScriptState.Aside) script.State = ScriptState.Stopped; return script; }
        script.IsOffControls = s.IsOffControls; script.Had = s.Had; script.SpeaksUntil = s.SpeaksUntil; script.Given = s.Given;
        try
        {
            var found = ScriptMachine.Restore(s.Machine, name => name == GameInterface.PreludeName ? GameInterface.Prelude : program.Read(name), GameInterface.Host, Limits, FindModule(program));
            if (found.IsExact) { script.GoOnWith(found.Machine, s.Turns ?? []); return script; }
            // Half way through a program that is no longer the same there is nowhere to go on from.
            if (s.Craft is null) { script.Begin(found.Machine, Now); script.Print("This script has changed, so it began again from the top."); return script; }
            script.End(ScriptState.Stopped); script.Problem = "It has changed since this flight was saved. Start it again."; return script;
        }
        catch (ScriptException ex) { script.End(ScriptState.Failed); script.Problem = script.Details = ex.Message; }
        catch (ScriptSaveException ex) { script.End(ScriptState.Failed); script.Problem = script.Details = ex.Message; }
        return script;
    }
}
