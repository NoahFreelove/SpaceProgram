using System;

namespace Game.Scripting;

public enum ScriptKind { Nil, Boolean, Number, Text, Table, Function, Coroutine }

/// <summary>Anything a script can hold: nil, true, false, a whole number, a number, a text, a table, a function or a coroutine.
/// There is no kind for a .NET object, so a script can never hold one.</summary>
public struct ScriptValue
{
    // What kind of value it is, or the object itself. Numbers keep one of the marks below and their 64 bits beside it.
    internal object? Tag;
    internal long Bits;

    internal static readonly object Whole = new(), Real = new(), Yes = new(), No = new();

    internal ScriptValue(object? tag, long bits = 0) { Tag = tag; Bits = bits; }

    public static ScriptValue Nil => default;
    public static implicit operator ScriptValue(double value) => new(Real, BitConverter.DoubleToInt64Bits(value));
    public static implicit operator ScriptValue(long value) => new(Whole, value);
    public static implicit operator ScriptValue(int value) => new(Whole, value);
    public static implicit operator ScriptValue(bool value) => new(value ? Yes : No);
    internal static ScriptValue Of(HeapObject value) => new(value);

    public readonly ScriptKind Kind => Tag switch
    {
        null => ScriptKind.Nil,
        ScriptString => ScriptKind.Text,
        Table => ScriptKind.Table,
        Function => ScriptKind.Function,
        Coroutine => ScriptKind.Coroutine,
        _ when Tag == Whole || Tag == Real => ScriptKind.Number,
        _ when Tag == Yes || Tag == No => ScriptKind.Boolean,
        // The machine's own way to keep a variable. Only a forged save brings it out here, and the game that looks at it is not to blame.
        _ => ScriptKind.Nil
    };

    public readonly bool IsNil => Tag is null;
    /// <summary>Everything but nil and false counts as true.</summary>
    public readonly bool IsTrue => Tag is not null && Tag != No;
    /// <summary>A number that is kept as a 64-bit whole number.</summary>
    public readonly bool IsWhole => Tag == Whole;
    internal readonly bool IsReal => Tag == Real;
    internal readonly double Double => BitConverter.Int64BitsToDouble(Bits);

    /// <summary>The number, or null if this is not one. Texts are not converted.</summary>
    public readonly double? AsNumber => Tag == Real ? Double : Tag == Whole ? Bits : null;
    /// <summary>The number if it is a whole one that fits, or null.</summary>
    public readonly long? AsWhole => Tag == Whole ? Bits : Tag == Real && Numbers.ToWhole(Double, out long whole) ? whole : null;
    public readonly bool? AsBoolean => Tag == Yes ? true : Tag == No ? false : null;
    /// <summary>The text, or null if this is not one. Bytes that are not UTF-8 come out as replacement characters.</summary>
    public readonly string? AsText => (Tag as ScriptString)?.ToString();

    internal readonly bool ToDouble(out double value)
    {
        if (Tag == Real) { value = Double; return true; }
        value = Bits; return Tag == Whole;
    }

    // Writing the mark only when it changes spares the garbage collector's bookkeeping in every sum of a loop.
    internal void SetReal(double value) { if (Tag != Real) Tag = Real; Bits = BitConverter.DoubleToInt64Bits(value); }
    internal void Take(in ScriptValue value) { if (Tag != value.Tag) Tag = value.Tag; Bits = value.Bits; }
    internal void SetWhole(long value) { if (Tag != Whole) Tag = Whole; Bits = value; }

    /// <summary>The same as <c>rawequal</c> in a script.</summary>
    internal static bool Same(in ScriptValue a, in ScriptValue b, Meter meter)
    {
        if (a.Tag == b.Tag) return a.Tag == Real ? a.Double == b.Double : a.Bits == b.Bits;
        if (a.Tag is ScriptString s) return b.Tag is ScriptString t && s.Same(t, meter);
        return a.Tag == Whole ? b.Tag == Real && Numbers.Same(a.Bits, b.Double) : a.Tag == Real && b.Tag == Whole && Numbers.Same(b.Bits, a.Double);
    }

    /// <summary>The word a script gets from <c>type</c>.</summary>
    internal readonly string TypeName => Kind switch
    {
        ScriptKind.Nil => "nil", ScriptKind.Boolean => "boolean", ScriptKind.Number => "number", ScriptKind.Text => "string",
        ScriptKind.Table => "table", ScriptKind.Function => "function", _ => "thread"
    };

    /// <summary>For people looking at it, not for scripts: short, with quotation marks around texts.</summary>
    public override readonly string ToString() => Tag switch
    {
        null => "nil",
        ScriptString s => s.Quoted(),
        Table => "a table", Function => "a function", Coroutine => "a coroutine",
        _ => Tag == Whole || Tag == Real ? Numbers.Shown(this) : Tag == Yes ? "true" : "false"
    };
}
