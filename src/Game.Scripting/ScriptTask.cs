using System;

namespace Game.Scripting;

public enum ScriptStatus
{
    /// <summary>Nothing to do.</summary>
    Idle,
    /// <summary>Started, or stopped in the middle because its instructions ran out: <see cref="ScriptTask.Run"/> goes on.</summary>
    Ready,
    /// <summary>In a function of the game that takes time. <see cref="ScriptTask.Answer"/> makes it ready again.</summary>
    Waiting,
    Finished, Failed
}

/// <summary>One thing a script is doing.</summary>
public sealed class ScriptTask
{
    private ScriptValue[] _results = []; private int _count;
    internal readonly Coroutine Root;
    /// <summary>The coroutine that is running; it was resumed by its <see cref="Coroutine.Resumer"/> and so on down to <see cref="Root"/>.</summary>
    internal Coroutine? Current;

    public ScriptMachine Machine { get; }
    public string Name { get; }
    public ScriptStatus Status { get; internal set; }
    /// <summary>What went wrong, if it has failed.</summary>
    public ScriptProblem? Problem { get; internal set; }
    /// <summary>What the function returned, once finished; while waiting, what the script gave to <see cref="WaitingFor"/>. Good until the next call.</summary>
    public ReadOnlySpan<ScriptValue> Results => _results.AsSpan(0, _count);
    /// <summary>The function of the game it is waiting in, and the note that function left.</summary>
    public string? WaitingFor { get; internal set; }
    public long WaitNote { get; internal set; }
    /// <summary>Instructions the last <see cref="Run"/> took.</summary>
    public long Used { get; internal set; }

    internal ScriptTask(ScriptMachine machine, string name, Coroutine root) { Machine = machine; Name = name; Root = root; }

    private const int MostArguments = 100;

    /// <summary>Gets ready to run a function from its beginning. Whatever the task was doing before is forgotten.</summary>
    public void Start(in ScriptValue function, params ReadOnlySpan<ScriptValue> arguments)
    {
        if (function.Tag is not Function) throw new ArgumentException($"A task needs a function to run, not {function}."); ArgumentOutOfRangeException.ThrowIfGreaterThan(arguments.Length, MostArguments);
        Stop(); Root.Room(arguments.Length + 1, Machine.Meter, Machine.Limits.StackValues); Root.Stack[0] = function; arguments.CopyTo(Root.Stack.AsSpan(1));
        Root.Pending = arguments.Length + 1; Root.Status = CoroutineStatus.Running; Current = Root; Status = ScriptStatus.Ready;
    }

    /// <summary>Runs until the function is done, fails, waits for the game, or has used its instructions.</summary>
    /// <param name="budget">Instructions. Work that takes longer than an instruction counts as several.</param>
    /// <param name="goesOn">What happens when they are used up. False: the task fails, and the script cannot catch that. True: it stands still exactly
    /// there and stays <see cref="ScriptStatus.Ready"/>, and the next run goes on with the very next instruction.</param>
    public ScriptStatus Run(long budget, bool goesOn = false) { if (Status == ScriptStatus.Ready) Machine.Run(this, budget, goesOn); return Status; }

    /// <summary>Gives the function that is being waited for its results. <see cref="Run"/> goes on from there.</summary>
    public void Answer(params ReadOnlySpan<ScriptValue> values)
    {
        Machine.CheckIsStill(); if (Status != ScriptStatus.Waiting) throw new InvalidOperationException("This task is not waiting for anything."); ArgumentOutOfRangeException.ThrowIfGreaterThan(values.Length, MostArguments);
        Status = ScriptStatus.Ready; WaitingFor = null; Keep([]); Machine.Answer(this, values);
    }

    /// <summary>Forgets what it was doing.</summary>
    public void Stop() { Machine.CheckIsStill(); Machine.Stop(this); Status = ScriptStatus.Idle; Problem = null; WaitingFor = null; Keep([]); }

    internal long Bytes => 16L * _results.Length;
    internal int Capacity { get => _results.Length; set => _results = new ScriptValue[value]; }

    internal void Keep(ReadOnlySpan<ScriptValue> values)
    {
        if (values.Length > _results.Length) { Machine.Meter.Allocate(16L * values.Length); _results = new ScriptValue[values.Length]; }
        _results.AsSpan(values.Length).Clear(); values.CopyTo(_results); _count = values.Length;
    }
}
