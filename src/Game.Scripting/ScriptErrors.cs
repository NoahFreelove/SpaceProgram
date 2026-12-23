using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Scripting;

public enum ScriptErrorKind
{
    /// <summary>The text is not a program.</summary>
    Syntax,
    /// <summary>The script did something that cannot be done, or called <c>error</c>.</summary>
    Runtime,
    /// <summary>It used up its instructions.</summary>
    Budget,
    /// <summary>It holds more than it may.</summary>
    Memory,
    /// <summary>A mistake in the engine, or a damaged save. The script is stopped; nothing else happens.</summary>
    Internal
}

/// <summary>Why a script stopped, in words for its author.</summary>
/// <param name="file">Null if no place in a script is to blame.</param>
/// <param name="trace">How the script got there, innermost first.</param>
public sealed class ScriptProblem(ScriptErrorKind kind, string message, string? file, int line, string? sourceLine, IReadOnlyList<string> trace)
{
    public ScriptErrorKind Kind => kind;
    public string Message => message;
    public string? File => file;
    /// <summary>0 if it is not about one line.</summary>
    public int Line => line;
    public string? SourceLine => sourceLine;
    public IReadOnlyList<string> Trace => trace;

    /// <summary>Several lines: what is wrong, the line of the script and how it got there.</summary>
    public override string ToString()
    {
        var text = new StringBuilder(); if (File is not null) text.Append(Line > 0 ? $"{File}, line {Line}: " : $"{File}: ");
        text.Append(Message);
        if (!string.IsNullOrEmpty(SourceLine)) text.Append($"\n    {Line} | {SourceLine}");
        if (Trace.Count > 1) { text.Append("\nHow it got there:"); foreach (string step in Trace) text.Append("\n    ").Append(step); }
        return text.ToString();
    }
}

/// <summary>Thrown when a text cannot be compiled.</summary>
public sealed class ScriptException(ScriptProblem problem) : Exception(problem.ToString())
{
    public ScriptProblem Problem => problem;
}

/// <summary>Thrown when the bytes given to <see cref="ScriptMachine.Restore"/> are not a save, or a damaged one.</summary>
public sealed class ScriptSaveException(string message) : Exception(message);

/// <summary>An error on its way to whoever catches it. It never leaves the engine.</summary>
internal sealed class ScriptError : Exception
{
    internal ScriptErrorKind Kind { get; private init; } = ScriptErrorKind.Runtime;
    /// <summary>What <c>error</c> was given. If null, the message with its place in the script is the value.</summary>
    internal ScriptValue? Value { get; init; }
    /// <summary>1 blames the line that was running, 2 the line that called that function, and so on. 0 blames nobody.</summary>
    internal int Level { get; init; } = 1;

    internal ScriptError(string message) : base(message) { }
    private ScriptError(string message, Exception? inner) : base(message, inner) { }

    internal static ScriptError OutOfMemory(long limit) => new($"the script holds more than its {Numbers.Grouped(limit / 1024)} KB of memory. Look for a table that only ever grows")
    { Kind = ScriptErrorKind.Memory };
    internal static ScriptError Limit(string message) => new(message) { Kind = ScriptErrorKind.Memory };
    internal static ScriptError OutOfBudget(long budget) => new($"this took more than the {Numbers.Grouped(budget)} instructions it may use at a time. Look for a loop that never ends, or spread the work over several calls")
    { Kind = ScriptErrorKind.Budget };
    internal static ScriptError Damaged() => new("the state of this script is damaged") { Kind = ScriptErrorKind.Internal };
    internal static ScriptError Internal(Exception cause) => new($"the script engine itself made a mistake ({cause.Message})", cause) { Kind = ScriptErrorKind.Internal };
}
