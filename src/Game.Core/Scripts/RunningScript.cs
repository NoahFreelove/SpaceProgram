using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Scripting;

namespace Game.Core.Scripts;

public enum ScriptState
{
    Running,
    /// <summary>The pilot has the controls. It stands still until it is told to go on.</summary>
    Aside,
    Finished,
    /// <summary>Somebody stopped it, or what it was for is gone.</summary>
    Stopped,
    /// <summary>It did something wrong, and stays stopped.</summary>
    Failed,
    /// <summary>Its mod is not in use now. It is kept as it was.</summary>
    Away
}

/// <summary>A career, as far as scripts can reach it.</summary>
internal interface IScriptCareer
{
    double Days { get; }
    double Funds { get; }
    double Science { get; }
    double Reputation { get; }
    ulong Seed { get; }
    string? Flag(string name);
    /// <summary>Whoever flies a craft, by name. Null if nobody is aboard.</summary>
    string? PilotOf(string craft);
    /// <summary>Writes a flag down under the name of the mod.</summary>
    bool Note(string mod, string name, string value);
    /// <summary>Seconds for which the people of the game still have something to say.</summary>
    double SpeaksFor { get; }
    void Say(string who, string text);
}

/// <summary>Something that happened, as scripts hear of it.</summary>
internal sealed record ScriptEvent(string Name, double Time, string Subject, string Text, double Amount, string? Body);

/// <summary>What the controls were set to: to notice a hand on them, and to give them back as they were.</summary>
internal sealed record Grip(double Throttle, SasMode Sas, SpeedFrame Frame, double CoursePitch, double CourseHeading, double Pitch, double Roll, double Yaw);

/// <summary>A script on the computer of a craft, or one that runs beside the whole flight, with everything it is doing.</summary>
public sealed class RunningScript
{
    internal const int MostLines = 30, LineLength = 200, MostTasks = 32; private const string Main = "main", Handlers = " on";
    private readonly List<string> _lines = [];

    internal FlightComputer Computer { get; }
    public ScriptProgram Program { get; }
    /// <summary>The craft whose computer it runs on. Null for one that belongs to a mod and watches the flight as a whole.</summary>
    public string? Craft { get; internal set; }
    public ScriptState State { get; internal set; }
    /// <summary>It has come to an end, one way or another.</summary>
    public bool IsOver => Machine is null && State != ScriptState.Away;
    /// <summary>What it has printed last, and what has become of it.</summary>
    public IReadOnlyList<string> Lines => _lines;
    /// <summary>What went wrong, in one line, with the file and the line in it.</summary>
    public string? Problem { get; internal set; }
    /// <summary>The same with the line of the script and how it got there.</summary>
    public string? Details { get; internal set; }
    /// <summary>The pilot has taken the controls from it. A program then stands aside altogether; a script of a mod goes on without them.</summary>
    public bool IsOffControls { get; internal set; }

    /// <summary>It came with a save, and its text is not known on this computer. It stands still until the player starts it.</summary>
    public bool IsStranger { get; internal set; }

    /// <summary>What has been read of a program of the player's own. A save takes it along.</summary>
    internal Dictionary<string, string?> Texts { get; init; } = [];
    internal ScriptMachine? Machine { get; private set; }
    internal List<ScriptJob> Jobs { get; } = [];
    /// <summary>What it had set when the pilot took over.</summary>
    internal Grip? Had { get; set; }
    /// <summary>When the player last said that this one may go on, in the numbers of <see cref="PilotsWord"/>.</summary>
    internal long Given { get; set; }
    /// <summary>When the screen was last told that it flies.</summary>
    internal long? ToldAt { get; set; }
    /// <summary>Instructions that it has had in this step of the game.</summary>
    internal long Used { get; set; }
    /// <summary>How much it has said lately, in steps of the game: every line adds its share of a minute, and every step takes one away.</summary>
    internal long Said { get; set; }
    /// <summary>For one of a mod that is over: a machine with its <c>storage</c> and nothing else, for the next time it is started.</summary>
    internal byte[]? Stored { get; set; }
    /// <summary>It is over, and what it had put into <c>storage</c> is still there.</summary>
    public bool HasStored => Machine is null && Stored is not null;
    /// <summary>For one whose mod is away: just as it was in the save.</summary>
    internal ScriptSave? Kept { get; init; }

    internal RunningScript(FlightComputer computer, ScriptProgram program, string? craft) { Computer = computer; Program = program; Craft = craft; }

    // ---- beginning

    /// <exception cref="ScriptException">Its text is not a program.</exception>
    internal void Begin(ScriptMachine machine, long now)
    {
        Take(machine); var prelude = machine.NewTask(GameInterface.PreludeName); prelude.Start(machine.Load(GameInterface.PreludeName, GameInterface.Prelude)); prelude.Run(10_000); machine.Remove(prelude);
        machine.SetGlobal(Handlers, machine.EmptyTable()); string text = Program.Read(Program.File) ?? throw new ScriptException(new(ScriptErrorKind.Syntax, "there is no such file any more", Program.File, 0, null, []));
        var main = machine.NewTask(Main); main.Start(machine.Load(Program.File, text)); Jobs.Add(new(main) { Last = now }); State = ScriptState.Running;
    }
    /// <summary>Goes on with a machine from a save.</summary>
    internal void GoOnWith(ScriptMachine machine, IReadOnlyList<long> last) { Take(machine); for (int i = 0; i < machine.Tasks.Count; i++) Jobs.Add(new(machine.Tasks[i]) { Last = i < last.Count ? last[i] : 0 }); }
    private void Take(ScriptMachine machine) { Machine = machine; machine.Owner = this; machine.Printed = Print; Jobs.Clear(); }
    /// <summary>The program itself is over and done with. What it said stays, and so does the storage of one that belongs to a mod.</summary>
    internal void End(ScriptState state)
    {
        if (Craft is null && Machine is { } machine) { Stored = machine.Save(); if (FlightComputer.OnlyStorage(Stored) is { } less) Stored = less.Save(); }
        State = state; Machine = null; Jobs.Clear(); IsOffControls = IsStranger = false; Had = null;
    }

    /// <summary>Writes on the screen of the craft: a few lines of ordinary letters, whatever the script sends.</summary>
    internal void Print(string text)
    {
        foreach (string part in text.Split('\n').TakeLast(MostLines))
        {
            string line = part.Length > LineLength ? part[..(LineLength - 3)] + "..." : part; _lines.Add(string.Concat(line.Select(c => c == '\t' || FoundMods.IsPrintable(c) ? c : ' ')));
        }
        if (_lines.Count > MostLines) _lines.RemoveRange(0, _lines.Count - MostLines);
    }

    // ---- what it waits for

    internal void Listen(string name, in ScriptValue function)
    {
        var machine = Machine!; var all = machine.GetGlobal(Handlers); if (all.Kind != ScriptKind.Table) machine.SetGlobal(Handlers, all = machine.EmptyTable());
        var list = machine.Get(all, name); if (list.IsNil) machine.Set(all, name, list = machine.EmptyTable()); machine.Set(list, machine.Length(list) + 1, function);
    }
    private ScriptValue Listeners(string name) => Machine!.GetGlobal(Handlers) is { Kind: ScriptKind.Table } all ? Machine.Get(all, name) : default;
    private static bool WaitsFor(ScriptTask task, string name) => task is { Status: ScriptStatus.Waiting, WaitingFor: "wait_for" } && task.Results.Length > 0 && task.Results[0].AsText == name;
    internal bool Hears(string name) => Machine is not null && (Machine.Length(Listeners(name)) > 0 || Jobs.Exists(j => WaitsFor(j.Task, name)));
    /// <summary>Has nothing left to do and nothing to wait for.</summary>
    internal bool IsDone => Jobs.TrueForAll(j => j.Task.Status is ScriptStatus.Finished or ScriptStatus.Idle) && !GameInterface.Events.Any(e => Machine!.Length(Listeners(e)) > 0);

    internal void Hear(ScriptEvent e)
    {
        var machine = Machine!; ScriptValue Told()
        {
            ScriptValue Text(string text, int most = 200) => machine.Text(GameInterface.Cut(text, most));
            var t = machine.EmptyTable(); machine.Set(t, "name", Text(e.Name)); machine.Set(t, "time", e.Time); machine.Set(t, "subject", Text(e.Subject)); machine.Set(t, "text", Text(e.Text, 1000));
            machine.Set(t, "amount", e.Amount); if (e.Body is not null) machine.Set(t, "body", Text(e.Body)); return t;
        }
        foreach (var job in Jobs) if (WaitsFor(job.Task, e.Name)) job.Task.Answer(Told());
        var list = Listeners(e.Name); int count = machine.Length(list);
        for (int i = 1; i <= count; i++)
        {
            var handler = machine.Get(list, i); if (handler.Kind != ScriptKind.Function) continue;
            if (Jobs.Count >= MostTasks) { Print($"{e.Name}: left out, because {MostTasks} other answers are not finished yet"); break; }
            var task = machine.NewTask(e.Name); task.Start(handler, Told()); Jobs.Add(new(task));
        }
    }
}

/// <summary>One thing a script is doing, and when it last had a turn.</summary>
internal sealed class ScriptJob(ScriptTask task)
{
    internal ScriptTask Task => task;
    /// <summary>Long ago for one that has never had a turn, so that it gets the first there is.</summary>
    internal long Last = long.MinValue / 4;
    /// <summary>The tick at which it wants its next turn.</summary>
    /// <param name="gap">Ticks that have to lie between two turns.</param>
    internal long Due(long gap) => task.Status switch { ScriptStatus.Ready => Last + gap, ScriptStatus.Waiting => Math.Max(task.WaitNote, Last + gap), _ => long.MaxValue };
}
