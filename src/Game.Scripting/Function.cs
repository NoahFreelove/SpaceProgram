using System;
using System.Collections.Generic;

namespace Game.Scripting;

internal abstract class Function : HeapObject
{
    internal int Id;
    /// <summary>For messages.</summary>
    internal abstract string Describe();
}

/// <summary>A variable that more than one function uses.</summary>
internal sealed class Cell : HeapObject { internal const int Size = 40; internal ScriptValue Value; }

/// <summary>A function written in Lua together with the outer variables it uses.</summary>
internal sealed class Closure : Function
{
    internal readonly Prototype Code; internal readonly Cell[] Outer;
    internal Closure(Prototype code, Cell[] outer, int id) { Code = code; Outer = outer; Id = id; }
    internal static long Size(int outer) => 72 + 8L * outer;
    internal override string Describe() => Code.Describe();
}

/// <summary>How the machine handles a function that is written in C#.</summary>
internal enum Special : byte { None, Pcall, Xpcall, Resume, Wrapped, Yield }

/// <summary>A function written in C#. It has no state of its own, so all scripts share the engine's; the game's have a delegate.</summary>
internal sealed class Native : Function
{
    internal readonly string Name; internal readonly ScriptFunctionBody Body; internal readonly int Cost; internal readonly Special Special;
    internal readonly ScriptParameter[]? Parameters; internal readonly bool IsHost, Waits;
    /// <summary>The same function for one or for two numbers that are not whole. The machine calls these without the rest of what a call takes; they have to
    /// come to the same as <see cref="Body"/>, and <see cref="QuickCost"/> to the same as what that charges.</summary>
    internal Func<double, double>? One { get; init; }
    internal Func<double, double, double>? Two { get; init; }
    internal int QuickCost { get; init; }

    internal Native(string name, ScriptFunctionBody body, int cost = 0, Special special = Special.None, ScriptParameter[]? parameters = null, bool isHost = false, bool waits = false)
    {
        Name = name; Body = body; Cost = cost; Special = special; Parameters = parameters; IsHost = isHost; Waits = waits;
        // From the name, so that it is the same everywhere.
        Id = ScriptString.Constant(name).Hash;
    }
    internal override string Describe() => Name;
}

/// <summary>Where an inner function finds an outer variable: in a register of the function around it, or among that one's own outer variables.</summary>
internal readonly record struct OuterSource(bool InRegister, int Index);

/// <summary>Where in the source an operand stands, so that a message can call it by its name. Operand 0 is what is called or
/// indexed; 1, 2 and so on are the values around an operator or the arguments of a call.</summary>
internal readonly record struct Operand(int At, short Number, short Length, int Start);

/// <summary>A compiled function. Nothing in it changes, so every script that runs the same text shares it.</summary>
internal sealed class Prototype
{
    internal required Chunk Chunk { get; init; }
    internal required string? Name { get; init; }
    internal required int Line { get; init; }
    internal required int Parameters { get; init; }
    internal required bool VarArg { get; init; }
    internal required int Registers { get; init; }
    internal required Instruction[] Code { get; init; }
    internal required int[] Lines { get; init; }
    internal required ScriptValue[] Constants { get; init; }
    internal required Prototype[] Inner { get; init; }
    internal required OuterSource[] Outer { get; init; }
    internal required Operand[] Operands { get; init; }
    /// <summary>Place in <see cref="Chunk.All"/>.</summary>
    internal int Index;

    internal string Describe() => Name ?? (Line == 0 ? "the main part" : $"a function from line {Line}");

    /// <summary>What the script calls an operand of an instruction, or null.</summary>
    internal string? NameOf(int at, int operand)
    {
        if (Chunk.IsLibrary) return null;
        int low = 0, high = Operands.Length;
        while (low < high) { int middle = (low + high) / 2; if (Operands[middle].At < at) low = middle + 1; else high = middle; }
        for (; low < Operands.Length && Operands[low].At == at; low++)
            if (Operands[low].Number == operand) return Chunk.Text.Substring(Operands[low].Start, Operands[low].Length);
        return null;
    }
}

/// <summary>One compiled source file.</summary>
internal sealed class Chunk(string name, string text, bool isLibrary)
{
    internal string Name => name;
    internal string Text => text;
    /// <summary>Part of the engine. Mistakes in calls to it are the caller's.</summary>
    internal bool IsLibrary => isLibrary;
    internal readonly List<Prototype> All = [];
    internal Prototype Main => All[0];
    /// <summary>Bytes of what was compiled, for the count of the script's memory.</summary>
    internal long Bytes;
    /// <summary>Of the instructions and constants, so a save notices a changed text as well as a changed compiler.</summary>
    internal ulong Fingerprint;

    /// <summary>A line of the source, for messages.</summary>
    internal string Line(int number, Meter? meter = null)
    {
        int start = 0; for (int i = 1; i < number; i++) { start = text.IndexOf('\n', start) + 1; if (start == 0) return ""; }
        meter?.Charge((number >> 1) + (start >> 6)); var rest = text.AsSpan(start, Math.Min(text.Length - start, 1000)); int end = rest.IndexOf('\n'); var line = (end < 0 ? rest : rest[..end]).Trim();
        return line.Length > 120 ? $"{line[..117]}..." : line.ToString();
    }
}
