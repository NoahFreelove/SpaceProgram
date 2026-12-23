using System;
using System.Collections.Generic;

namespace Game.Scripting;

/// <summary>How much of everything a script may have.</summary>
public sealed class ScriptLimits
{
    /// <summary>Bytes of texts, tables, functions and coroutines, and of the compiled program.</summary>
    public long Memory { get; init; } = 8L << 20;
    /// <summary>Bytes of a single text.</summary>
    public int TextLength { get; init; } = 512 << 10;
    /// <summary>Coroutines at one time.</summary>
    public int Coroutines { get; init; } = 256;
    /// <summary>Functions inside each other, in one coroutine.</summary>
    public int Calls { get; init; } = 2000;
    /// <summary>Values on the stack of one coroutine: variables, arguments and results in between.</summary>
    public int StackValues { get; init; } = 50_000;
    /// <summary>Characters of source text, all files together.</summary>
    public int SourceLength { get; init; } = 512 << 10;
    /// <summary>Steps that one search with a pattern may take.</summary>
    public int PatternSteps { get; init; } = 1_000_000;
}

public delegate void ScriptFunctionBody(ScriptCall call);

/// <summary>What a function of the game expects at one place. It is checked before the function runs, so its body gets only what it asked for.</summary>
public sealed class ScriptParameter
{
    public string Name { get; private init; } = "";
    public ScriptKind? Kind { get; private init; }
    public bool IsWhole { get; private init; }
    public bool IsOptional { get; private init; }
    public double Least { get; private init; } = double.NegativeInfinity;
    public double Most { get; private init; } = double.PositiveInfinity;

    /// <summary>Never nan and never infinite.</summary>
    public static ScriptParameter Number(string name, double least = double.MinValue, double most = double.MaxValue) => new() { Name = name, Kind = ScriptKind.Number, Least = least, Most = most };
    public static ScriptParameter Whole(string name, long least = long.MinValue, long most = long.MaxValue) => new() { Name = name, Kind = ScriptKind.Number, IsWhole = true, Least = least, Most = most };
    /// <param name="most">Bytes.</param>
    public static ScriptParameter Text(string name, int most = 1000) => new() { Name = name, Kind = ScriptKind.Text, Most = most };
    public static ScriptParameter Boolean(string name) => new() { Name = name, Kind = ScriptKind.Boolean };
    public static ScriptParameter Table(string name) => new() { Name = name, Kind = ScriptKind.Table };
    public static ScriptParameter Function(string name) => new() { Name = name, Kind = ScriptKind.Function };
    public static ScriptParameter Any(string name) => new() { Name = name };
    /// <summary>The same, but it may be left out or nil.</summary>
    public ScriptParameter Optional() => new() { Name = Name, Kind = Kind, IsWhole = IsWhole, Least = Least, Most = Most, IsOptional = true };

    private static string Bound(double value) => Numbers.Shown(Numbers.ToWhole(value, out long whole) ? new ScriptValue(ScriptValue.Whole, whole) : value);

    /// <summary>What is expected, or null if the value will do.</summary>
    internal string? Reject(in ScriptValue value)
    {
        if (value.IsNil && IsOptional || Kind is null) return null;
        bool isGood = value.Kind == Kind;
        if (isGood && Kind == ScriptKind.Text) isGood = ((ScriptString)value.Tag!).Length <= Most;
        if (isGood && Kind == ScriptKind.Number) { double number = value.AsNumber!.Value; isGood = number >= Least && number <= Most && double.IsFinite(number) && (!IsWhole || value.AsWhole is not null); }
        // The words are only made when they are needed: this runs at every call.
        return isGood ? null : Kind switch
        {
            ScriptKind.Text => Most < 1000 || value.Kind == ScriptKind.Text ? $"a text of at most {Numbers.Grouped(Most)} bytes" : "a text", ScriptKind.Boolean => "true or false", ScriptKind.Table => "a table", ScriptKind.Function => "a function",
            _ => (IsWhole ? "a whole number" : "a number") + (Least > -1e15 && Most < 1e15 ? $" from {Bound(Least)} to {Bound(Most)}"
                : Least > -1e15 ? $" of at least {Bound(Least)}" : Most < 1e15 ? $" of at most {Bound(Most)}" : "")
        };
    }
}

/// <summary>What the game offers to scripts: functions, and tables that can only be read. Nothing else of the game exists for a script.
/// One of these serves any number of machines. A name such as <c>ship.throttle</c> makes a table <c>ship</c> with that in it.</summary>
public sealed class ScriptHost
{
    internal readonly List<Native> Functions = [];
    internal readonly List<(string Name, string[] Fields)> Tables = [];

    /// <param name="cost">Instructions that a call takes from the script's budget, for the work the function does.</param>
    /// <param name="body">Reads its arguments from the call and gives results to it. It must not run scripts.</param>
    public ScriptHost Function(string name, int cost, ScriptFunctionBody body, params ScriptParameter[] parameters) => Add(name, cost, body, parameters, false);

    /// <summary>A function that may call <see cref="ScriptCall.Wait"/>: the script then stands still until the game answers with <see cref="ScriptTask.Answer"/>.</summary>
    public ScriptHost WaitingFunction(string name, int cost, ScriptFunctionBody body, params ScriptParameter[] parameters) => Add(name, cost, body, parameters, true);

    private ScriptHost Add(string name, int cost, ScriptFunctionBody body, ScriptParameter[] parameters, bool waits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cost); if (Functions.Exists(f => f.Name == name)) throw new ArgumentException($"There is already a function '{name}'.");
        Functions.Add(new(name, body, cost, Special.None, parameters, true, waits)); return this;
    }

    /// <summary>A table whose fields the game fills in with <see cref="ScriptMachine.Fields"/>. <c>pairs</c> shows them in this order.</summary>
    public ScriptHost Table(string name, params string[] fields) { Tables.Add((name, fields)); return this; }
}

/// <summary>One of the read-only tables in one machine, for the game to fill in.</summary>
public sealed class ScriptFields
{
    private readonly ScriptValue[] _names;
    internal readonly Table Table;
    internal int Count => _names.Length;
    internal ScriptFields(Table table, string[] names) { Table = table; _names = Array.ConvertAll(names, n => ScriptValue.Of(ScriptString.Constant(n))); }
    /// <summary>By the place of the field in <see cref="ScriptHost.Table"/>. This is the quick way.</summary>
    public ScriptValue this[int field] { get => Table.Get(_names[field]); set => Table.Put(_names[field], value); }
}

/// <summary>A call from a script to a function in C#: its arguments, and where its results go. It is only good until the function returns.</summary>
public sealed class ScriptCall
{
    public ScriptMachine Machine { get; }
    internal readonly Meter Meter;
    internal ScriptValue[] Stack = []; internal int FirstArgument;
    internal Native Function = null!;
    /// <summary>How many arguments the script gave.</summary>
    public int Count { get; internal set; }
    internal const int FirstResults = 64;
    internal ScriptValue[] Results = new ScriptValue[FirstResults]; internal int Returned;
    /// <summary>Room for very many results is given back at once, so that what a call costs never depends on the calls before it.</summary>
    internal void Clear() { Returned = 0; if (Results.Length > FirstResults) Results = new ScriptValue[FirstResults]; }
    /// <summary>Instead of returning, go on with this function and the same arguments.</summary>
    internal Closure? Instead;
    internal bool IsWaiting; internal long WaitNote;

    internal ScriptCall(ScriptMachine machine, Meter meter) { Machine = machine; Meter = meter; }

    /// <summary>An argument, counted from 0. Nil if the script gave fewer.</summary>
    public ScriptValue this[int index] => index < Count ? Stack[FirstArgument + index] : default;
    internal ReadOnlySpan<ScriptValue> Arguments => Stack.AsSpan(FirstArgument, Count);

    // For functions of the game, whose parameters have been checked.
    public double Number(int index) => this[index].AsNumber ?? 0;
    public double Number(int index, double otherwise) => this[index].AsNumber ?? otherwise;
    public long Whole(int index) => this[index].AsWhole ?? 0;
    public bool Boolean(int index) => this[index].IsTrue;
    public string Text(int index) => this[index].AsText ?? "";

    public void Return(in ScriptValue value)
    {
        if (Returned == Results.Length)
        {
            if (Returned >= Machine.Limits.StackValues) throw new ScriptError("too many results at once");
            Meter.Allocate(16L * Returned * 2); Array.Resize(ref Results, Returned * 2);
        }
        Results[Returned++] = value;
    }
    public void Return(string text) => Return(ScriptString.Create(text, Meter));
    internal void Return(HeapObject value) => Return(ScriptValue.Of(value));
    /// <summary>Stops the script here with an error. It blames the line that called the function, and the script can catch it with <c>pcall</c>.</summary>
    public Exception Fail(string message) => throw new ScriptError(message);
    /// <summary>Lets the script stand still until <see cref="ScriptTask.Answer"/>. The note is the game's own: it is kept in
    /// <see cref="ScriptTask.WaitNote"/> and in saves, for instance the tick at which to go on.</summary>
    public void Wait(long note = 0)
    {
        if (!Function.Waits) throw new InvalidOperationException($"'{Function.Name}' was not registered as a function that waits.");
        IsWaiting = true; WaitNote = note;
    }
}
