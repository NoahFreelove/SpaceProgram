using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Game.Scripting;

/// <summary>Something that lives in a script's memory. Only the types in this project derive from it.</summary>
internal abstract class HeapObject
{
    /// <summary>Which count of the memory last found this object; see <see cref="ScriptMachine.CountMemory"/>.</summary>
    internal int Counted;
}

/// <summary>Keeps one object for each name and constant that is written in a program or in the engine. Then a field is found by looking whether two objects
/// are the same one, and not by comparing letters.</summary>
/// <param name="engine">The names of the engine, which all machines share and none can add to.</param>
internal sealed class Names(Names? engine)
{
    private readonly Dictionary<string, ScriptString> _all = new(StringComparer.Ordinal);
    internal bool IsComplete;

    internal ScriptString this[ScriptString text]
    {
        get
        {
            string key = Encoding.Latin1.GetString(text.Bytes); if (engine is not null && engine._all.TryGetValue(key, out var known) || _all.TryGetValue(key, out known)) return known;
            if (!IsComplete) _all[key] = text; return text;
        }
    }
    internal ScriptString this[string text] => this[ScriptString.Constant(text)];
    /// <summary>The object for a text that is already known here, or null.</summary>
    internal ScriptString? Known(ReadOnlySpan<byte> text)
    {
        if (text.Length <= 1) return text.Length == 0 ? ScriptString.Empty : ScriptString.One(text[0]);
        string key = Encoding.Latin1.GetString(text); return engine is not null && engine._all.TryGetValue(key, out var known) || _all.TryGetValue(key, out known) ? known : null;
    }
}

/// <summary>A text as Lua has them: a row of bytes that never changes. Source files and the host use UTF-8.</summary>
internal sealed class ScriptString : HeapObject
{
    internal const int Overhead = 72; // two objects, with what .NET adds to fill up
    private static readonly ScriptString[] Short = new ScriptString[257];
    static ScriptString() { for (int i = 0; i < 256; i++) Short[i] = new([(byte)i], true); Short[256] = new([], true); }

    internal readonly byte[] Bytes;
    /// <summary>Belongs to the program or the engine and not to a running script, so it is not counted in the script's memory.</summary>
    internal readonly bool Fixed;
    private int _hash;
    /// <summary>Where a small table had a field of this name the last time. Only a guess, to look there first; nothing a script can see depends on it.
    /// Always 0 for names that cost something to compare: a save does not keep this, and the charge must not depend on it.</summary>
    internal int Place;

    private ScriptString(byte[] bytes, bool isFixed) { Bytes = bytes; Fixed = isFixed; }

    internal static ScriptString Empty => Short[256];
    internal static ScriptString One(byte value) => Short[value];
    internal int Length => Bytes.Length;

    /// <summary>For the engine's own names and the constants of a program.</summary>
    internal static ScriptString Constant(byte[] bytes) => bytes.Length == 0 ? Empty : bytes.Length == 1 ? Short[bytes[0]] : new(bytes, true);
    internal static ScriptString Constant(string text) => Constant(Encoding.UTF8.GetBytes(text));

    /// <summary>The only way a running script gets a new text. It is paid for before it is made.</summary>
    internal static ScriptString Create(ReadOnlySpan<byte> bytes, Meter meter)
    {
        if (bytes.Length <= 1) return bytes.Length == 0 ? Empty : Short[bytes[0]];
        meter.AllocateText(bytes.Length); return new(bytes.ToArray(), false);
    }
    /// <summary>Takes over an array that nobody else keeps and that <see cref="Meter.AllocateText"/> has already been asked for.</summary>
    internal static ScriptString Adopt(byte[] paidFor) => paidFor.Length == 0 ? Empty : paidFor.Length == 1 ? Short[paidFor[0]] : new(paidFor, false);
    internal static ScriptString Create(string text, Meter meter) => Create(Encoding.UTF8.GetBytes(text), meter);

    /// <summary>The same on every machine. Whoever makes texts collide pays for walking past them; see <see cref="Table"/>.</summary>
    internal int Hash
    {
        get
        {
            if (_hash != 0) return _hash;
            ReadOnlySpan<byte> rest = Bytes; ulong h = (ulong)rest.Length * 0x9E3779B97F4A7C15 ^ 0x5851F42D4C957F2D;
            for (; rest.Length >= 8; rest = rest[8..]) h = Mix(h ^ BinaryPrimitives.ReadUInt64LittleEndian(rest));
            ulong tail = 0; foreach (byte b in rest) tail = tail << 8 | b;
            h = Mix(h ^ tail); int hash = (int)(h ^ h >> 32); return _hash = hash == 0 ? 1 : hash;
        }
    }
    private static ulong Mix(ulong h) { h *= 0xFF51AFD7ED558CCD; return h ^ h >> 32; }

    /// <summary>Longer texts than this cost something to compare.</summary>
    internal const int FreeToCompare = 64;

    internal bool Same(ScriptString other, Meter meter)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Bytes.Length != other.Bytes.Length) return false;
        if (Bytes.Length > FreeToCompare) meter.Charge(Bytes.Length >> 6);
        return Bytes.AsSpan().SequenceEqual(other.Bytes);
    }

    internal static int Compare(ScriptString a, ScriptString b, Meter meter)
    {
        meter.Charge(Math.Min(a.Length, b.Length) >> 6); return a.Bytes.AsSpan().SequenceCompareTo(b.Bytes);
    }

    public override string ToString() => Encoding.UTF8.GetString(Bytes);

    /// <summary>For messages, which never need all of a long text: what the first bytes say, and three dots if there are more.</summary>
    internal string Beginning(int bytes)
    {
        if (Length <= bytes) return ToString();
        while (bytes > 0 && (Bytes[bytes] & 0xC0) == 0x80) bytes--; // not in the middle of a letter
        return Encoding.UTF8.GetString(Bytes.AsSpan(0, bytes)) + "...";
    }

    /// <summary>For messages: at most forty characters, on one line.</summary>
    internal string Quoted()
    {
        string text = Encoding.UTF8.GetString(Bytes.AsSpan(0, Math.Min(Bytes.Length, 160))); var result = new StringBuilder("\""); int taken = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (taken++ == 40) { result.Append("..."); break; }
            if (rune.Value is '\n') result.Append("\\n"); else if (Rune.IsControl(rune)) result.Append('?'); else result.Append(rune.ToString());
        }
        return result.Append('"').ToString();
    }
}
