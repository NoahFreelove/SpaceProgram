using System;
using System.Runtime.CompilerServices;

namespace Game.Scripting;

/// <summary>Lua's patterns. Trying again and again from different places can take very long, so every step is counted.</summary>
internal sealed class Patterns(ScriptMachine machine)
{
    private const int MostCaptures = 32, MostNested = 200, Position = -2, Unfinished = -1, StepsPerCheck = 1024;
    private byte[] _text = [], _pattern = []; private int _depth, _count; private long _steps, _charged;
    private readonly int[] _starts = new int[MostCaptures], _lengths = new int[MostCaptures];

    /// <summary>How many captures the last match had. The whole match counts as one if there are none.</summary>
    internal int Captures => _count;

    internal void Use(ScriptString text, ScriptString pattern) { _text = text.Bytes; _pattern = pattern.Bytes; _steps = _charged = 0; }
    /// <summary>Has to be called after the last match, also to let go of the texts.</summary>
    internal void Done() { machine.Meter.Charge(_steps - _charged); _text = _pattern = []; }

    private void Step(int count = 1)
    {
        if ((_steps += count) - _charged < StepsPerCheck) return;
        machine.Meter.Charge(_steps - _charged); _charged = _steps; if (machine.IsOverBudget) throw machine.OutOfBudget();
        if (_steps > machine.Limits.PatternSteps) throw new ScriptError($"the pattern {ScriptString.Constant(_pattern).Quoted()} takes too long on a text of {Numbers.Grouped(_text.Length)} bytes. Patterns with several '*', '+' or '-' in a row are slow");
    }
    private ScriptError Wrong(string why) => Paid($"the pattern {ScriptString.Constant(_pattern).Quoted()} is not right: {why}");

    /// <summary>What was looked at until something turned out to be wrong is paid for as well.</summary>
    private ScriptError Paid(string message) { machine.Meter.Charge(_steps - _charged); _charged = _steps; return new(message); }

    /// <summary>Tries the pattern, from <paramref name="p"/> on, at exactly this place. Gives the end of the match or -1.</summary>
    internal int MatchAt(int at, int p) { _count = 0; _depth = 0; return Match(at, p); }

    private int Match(int at, int p)
    {
        while (p < _pattern.Length)
        {
            Step(3); byte c = _pattern[p], after = p + 1 < _pattern.Length ? _pattern[p + 1] : (byte)0;
            if (c == '(')
            {
                if (_count == MostCaptures) throw Wrong($"it has more than {MostCaptures} captures");
                bool position = after == ')'; _starts[_count] = at; _lengths[_count++] = position ? Position : Unfinished;
                int end = Deeper(at, p + (position ? 2 : 1)); if (end < 0) _count--; return end;
            }
            if (c == ')')
            {
                int open = _count - 1; while (open >= 0 && _lengths[open] != Unfinished) open--;
                if (open < 0) throw Wrong("a ')' has no '('");
                _lengths[open] = at - _starts[open]; int end = Deeper(at, p + 1); if (end < 0) _lengths[open] = Unfinished; return end;
            }
            if (c == '$' && p + 1 == _pattern.Length) return at == _text.Length ? at : -1;
            if (c == '%' && after == 'b') { if ((at = Balanced(at, p + 2)) < 0) return -1; p += 4; continue; }
            if (c == '%' && after == 'f')
            {
                p += 2; if (p >= _pattern.Length || _pattern[p] != '[') throw Wrong("'%f' needs a set in '[...]' after it");
                int set = ItemEnd(p); byte before = at > 0 ? _text[at - 1] : (byte)0, here = at < _text.Length ? _text[at] : (byte)0;
                if (InSet(before, p, set - 1) || !InSet(here, p, set - 1)) return -1;
                p = set; continue;
            }
            if (c == '%' && after is >= (byte)'0' and <= (byte)'9')
            {
                int which = after - '1'; if (which < 0 || which >= _count || _lengths[which] == Unfinished) throw Wrong($"'%{(char)after}' stands for a capture that is not there yet");
                if (_lengths[which] == Position) return -1; // a place, not a text
                int length = _lengths[which]; Step(1 + length / 32);
                if (_text.Length - at < length || !_text.AsSpan(_starts[which], length).SequenceEqual(_text.AsSpan(at, length))) return -1;
                at += length; p += 2; continue;
            }
            int next = ItemEnd(p); byte many = next < _pattern.Length ? _pattern[next] : (byte)0;
            switch (many)
            {
                case (byte)'?':
                    if (Fits(at, p, next) && Deeper(at + 1, next + 1) is >= 0 and var end) return end;
                    p = next + 1; continue;
                case (byte)'*' or (byte)'+':
                {
                    // As many as there are, then fewer and fewer until the rest fits too.
                    int least = many == '+' ? 1 : 0, count = 0; while (Fits(at + count, p, next)) count++;
                    for (; count >= least; count--) if (Deeper(at + count, next + 1) is >= 0 and var found) return found;
                    return -1;
                }
                case (byte)'-':
                    while (true)
                    {
                        if (Deeper(at, next + 1) is >= 0 and var found) return found;
                        if (!Fits(at, p, next)) return -1;
                        at++;
                    }
                default: if (!Fits(at, p, next)) return -1; at++; p = next; continue;
            }
        }
        return at;
    }
    private int Deeper(int at, int p)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        // Every level makes an error dearer to throw.
        if (++_depth > MostNested) { machine.Meter.Charge(MostNested * 50); throw Wrong("it is too complicated"); }
        int end = Match(at, p); _depth--; return end;
    }

    /// <summary>Where the item that starts here (a letter, a class or a set) ends.</summary>
    private int ItemEnd(int p)
    {
        byte c = _pattern[p++];
        if (c == '%') return p < _pattern.Length ? p + 1 : throw Wrong("it ends with a '%'. Write '%%' for the sign itself");
        if (c != '[') return p;
        int from = p; if (p < _pattern.Length && _pattern[p] == '^') p++;
        do
        {
            if (p >= _pattern.Length) { _steps += p - from >> 1; throw Wrong("a '[' has no ']'"); }
            if (_pattern[p++] == '%') p++;
        }
        while (p >= _pattern.Length || _pattern[p] != ']');
        Step(1 + (p - from >> 1)); return p + 1;
    }

    private bool Fits(int at, int p, int end)
    {
        Step(2); if (at >= _text.Length) return false;
        byte c = _text[at];
        return _pattern[p] switch { (byte)'.' => true, (byte)'%' => InClass(c, _pattern[p + 1]), (byte)'[' => InSet(c, p, end - 1), var own => own == c };
    }

    /// <param name="close">Place of the ']'.</param>
    private bool InSet(byte c, int p, int close)
    {
        bool found = true; Step(close - p >> 1); if (_pattern[p + 1] == '^') { found = false; p++; }
        while (++p < close)
        {
            if (_pattern[p] == '%') { p++; if (InClass(c, _pattern[p])) return found; }
            else if (p + 2 < close && _pattern[p + 1] == '-') { if (_pattern[p] <= c && c <= _pattern[p + 2]) return found; p += 2; }
            else if (_pattern[p] == c) return found;
        }
        return !found;
    }

    private static bool InClass(byte c, byte name)
    {
        char letter = (char)c; bool found;
        switch (name | 32)
        {
            case 'a': found = char.IsAsciiLetter(letter); break;
            case 'c': found = c < 32 || c == 127; break;
            case 'd': found = char.IsAsciiDigit(letter); break;
            case 'g': found = c is > 32 and < 127; break;
            case 'l': found = char.IsAsciiLetterLower(letter); break;
            case 'p': found = c is > 32 and < 127 && !char.IsAsciiLetterOrDigit(letter); break;
            case 's': found = c is 32 or >= 9 and <= 13; break;
            case 'u': found = char.IsAsciiLetterUpper(letter); break;
            case 'w': found = char.IsAsciiLetterOrDigit(letter); break;
            case 'x': found = char.IsAsciiHexDigit(letter); break;
            case 'z': found = c == 0; break; // from older versions of Lua, which still take it
            default: return name == c;
        }
        return char.IsAsciiLetter((char)name) ? char.IsAsciiLetterUpper((char)name) ? !found : found : name == c;
    }

    private int Balanced(int at, int p)
    {
        if (p + 1 >= _pattern.Length) throw Wrong("'%b' needs two characters after it, such as '%b()'");
        if (at >= _text.Length || _text[at] != _pattern[p]) return -1;
        byte open = _pattern[p], close = _pattern[p + 1]; int level = 1;
        while (++at < _text.Length)
        {
            Step(); byte c = _text[at]; if (c == close) { if (--level == 0) return at + 1; } else if (c == open) level++;
        }
        return -1;
    }

    /// <summary>A capture of the last match. If there are none, 0 is the whole match.</summary>
    internal ScriptValue Capture(int index, int from, int end)
    {
        if (index >= _count) return index == 0 ? ScriptValue.Of(ScriptString.Create(_text.AsSpan(from, end - from), machine.Meter)) : throw Wrong($"it has no capture number {index + 1}");
        int length = _lengths[index]; if (length == Unfinished) throw Wrong("a '(' has no ')'");
        return length == Position ? _starts[index] + 1 : ScriptValue.Of(ScriptString.Create(_text.AsSpan(_starts[index], length), machine.Meter));
    }
}
