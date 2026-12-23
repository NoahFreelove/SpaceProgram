using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Scripting;

internal enum Word : byte
{
    End, Name, Number, Text,
    And, Break, Do, Else, ElseIf, EndWord, False, For, Function, Goto, If, In, Local, Nil, Not, Or, Repeat, Return, Then, True, Until, While,
    Plus, Minus, Star, Slash, DoubleSlash, Percent, Caret, Hash, Ampersand, Tilde, Pipe, ShiftLeft, ShiftRight, Equal, NotEqual, LessOrSame, MoreOrSame, Less, More, Assign,
    Open, Close, OpenBrace, CloseBrace, OpenBracket, CloseBracket, DoubleColon, Semicolon, Colon, Comma, Dot, Join, Dots
}

/// <summary>Splits a source text into words.</summary>
internal sealed class Lexer(string file, string text)
{
    internal string Text(int start, int end) => text[start..end];
    private static readonly Dictionary<string, Word> Keywords = new(StringComparer.Ordinal)
    {
        ["and"] = Word.And, ["break"] = Word.Break, ["do"] = Word.Do, ["else"] = Word.Else, ["elseif"] = Word.ElseIf, ["end"] = Word.EndWord,
        ["false"] = Word.False, ["for"] = Word.For, ["function"] = Word.Function, ["goto"] = Word.Goto, ["if"] = Word.If, ["in"] = Word.In,
        ["local"] = Word.Local, ["nil"] = Word.Nil, ["not"] = Word.Not, ["or"] = Word.Or, ["repeat"] = Word.Repeat, ["return"] = Word.Return,
        ["then"] = Word.Then, ["true"] = Word.True, ["until"] = Word.Until, ["while"] = Word.While
    };

    private int _at;
    /// <summary>The word just read, where it starts and ends, and its line.</summary>
    internal Word Kind; internal int Start, End, Line = 1; internal ScriptValue Value;
    private int _line = 1;

    internal ScriptException Fail(string message, int line = 0)
    {
        if (line == 0) line = Line;
        return new(new(ScriptErrorKind.Syntax, message, file, line, new Chunk(file, text, false).Line(line), []));
    }

    internal string Spelling => Kind == Word.End ? "the end of the file" : Kind == Word.Text ? "the text " + ((ScriptString)Value.Tag!).Quoted()
        : $"'{(End - Start > 40 ? text.Substring(Start, 40) + "..." : text[Start..End])}'";
    internal string Name => text[Start..End];
    private char Now => _at < text.Length ? text[_at] : '\0';
    private char Later => _at + 1 < text.Length ? text[_at + 1] : '\0';

    internal void Next()
    {
        SkipSpace(); Start = _at; Line = _line; Value = default; Kind = Read(); End = _at;
    }

    /// <summary>The word after this one, without going there.</summary>
    internal Word Peek()
    {
        var (at, now, kind, start, end, line, value) = (_at, _line, Kind, Start, End, Line, Value); Next(); var next = Kind;
        (_at, _line, Kind, Start, End, Line, Value) = (at, now, kind, start, end, line, value); return next;
    }

    private void SkipSpace()
    {
        while (_at < text.Length)
        {
            char c = text[_at];
            if (c == '\n') { _line++; _at++; }
            else if (c is ' ' or '\t' or '\r' or '\v' or '\f' || c == '\uFEFF' && _at == 0 || c == '#' && _at == 0) { if (c == '#') SkipLine(); else _at++; }
            else if (c == '-' && Later == '-')
            {
                _at += 2; int level = Now == '[' ? LongLevel() : -1;
                if (level >= 0) LongText(level, "comment"); else SkipLine();
            }
            else return;
        }
    }
    private void SkipLine() { while (_at < text.Length && text[_at] != '\n') _at++; }

    private Word Read()
    {
        if (_at >= text.Length) return Word.End;
        char c = text[_at];
        if (char.IsAsciiLetter(c) || c == '_')
        {
            int start = _at; while (char.IsAsciiLetterOrDigit(Now) || Now == '_') _at++;
            if (_at - start > 200) throw Fail("this name is longer than 200 letters", _line);
            return _at - start <= 8 && Keywords.TryGetValue(text[start.._at], out var word) ? word : Word.Name;
        }
        if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(Later)) return Number();
        if (c is '"' or '\'') return Quoted(c);
        if (c == '[' && LongLevel() is >= 0 and var level) { Value = Constant(LongText(level, "text")); return Word.Text; }
        _at++;
        switch (c)
        {
            case '+': NoShortcut('+'); return Word.Plus;
            case '-': NoShortcut('-'); return Word.Minus;
            case '*': NoShortcut('*'); return Word.Star;
            case '/': if (Take('/')) return Word.DoubleSlash; NoShortcut('/'); return Word.Slash;
            case '%': NoShortcut('%'); return Word.Percent;
            case '^': return Word.Caret;
            case '#': return Word.Hash;
            case '&': return Now == '&' ? throw Fail("Lua writes 'and' instead of '&&'") : Word.Ampersand;
            case '|': return Now == '|' ? throw Fail("Lua writes 'or' instead of '||'") : Word.Pipe;
            case '~': return Take('=') ? Word.NotEqual : Word.Tilde;
            case '!': throw Fail(Now == '=' ? "Lua writes 'not equal' as '~=' instead of '!='" : "Lua writes 'not' instead of '!'");
            case '<': return Take('=') ? Word.LessOrSame : Take('<') ? Word.ShiftLeft : Word.Less;
            case '>': return Take('=') ? Word.MoreOrSame : Take('>') ? Word.ShiftRight : Word.More;
            case '=': return Take('=') ? Word.Equal : Word.Assign;
            case '(': return Word.Open;
            case ')': return Word.Close;
            case '{': return Word.OpenBrace;
            case '}': return Word.CloseBrace;
            case '[': return Word.OpenBracket;
            case ']': return Word.CloseBracket;
            case ';': return Word.Semicolon;
            case ':': return Take(':') ? Word.DoubleColon : Word.Colon;
            case ',': return Word.Comma;
            case '.': return Take('.') ? Take('.') ? Word.Dots : Word.Join : Word.Dot;
            default:
                string shown = char.IsHighSurrogate(c) && char.IsLowSurrogate(Now) ? $"{c}{Now}" : char.IsControl(c) || char.IsSurrogate(c) ? $"character {(int)c}" : c.ToString();
                throw Fail(c is '\u201C' or '\u201D' or '\u2018' or '\u2019' ? $"{shown} is a typographic quotation mark; a program needs \" or '"
                    : $"'{shown}' means nothing here. Names are made of the letters a to z, digits and '_'");
        }
    }
    private bool Take(char c) { if (Now != c) return false; _at++; return true; }
    private void NoShortcut(char c)
    {
        if (Now == '=' && Later != '=') throw Fail($"Lua has no '{c}='; write 'x = x {c} ...'");
        if (c == '+' && Now == '+') throw Fail("Lua has no '++'; write 'x = x + 1'");
    }

    private static ScriptValue Constant(List<byte> bytes) => ScriptValue.Of(ScriptString.Constant(bytes.ToArray()));

    private Word Number()
    {
        int start = _at; bool hex = Now == '0' && (Later | 32) == 'x'; if (hex) _at += 2;
        while (char.IsAsciiLetterOrDigit(Now) || Now is '.' or '_')
        {
            char c = (char)(Now | 32); _at++;
            if (c == (hex ? 'p' : 'e') && Now is '+' or '-') _at++;
        }
        string word = text[start.._at];
        if (!Numbers.Parse(Numbers.Ascii(word), out Value)) throw Fail($"'{(word.Length > 40 ? word[..40] + "..." : word)}' is not a number");
        return Word.Number;
    }

    private Word Quoted(char mark)
    {
        var bytes = new List<byte>(); int first = _line; _at++; Span<byte> utf8 = stackalloc byte[4];
        while (true)
        {
            if (_at >= text.Length || Now == '\n') throw Fail($"this text is never closed: the {mark} has no partner on its line", first);
            char c = text[_at++];
            if (c == mark) { Value = Constant(bytes); return Word.Text; }
            if (c != '\\')
            {
                Rune rune; if (Rune.TryCreate(c, out rune)) { }
                else if (_at < text.Length && Rune.TryCreate(c, text[_at], out rune)) _at++;
                else rune = Rune.ReplacementChar;
                bytes.AddRange(utf8[..rune.EncodeToUtf8(utf8)]); continue;
            }
            c = Now; _at++;
            switch (c)
            {
                case 'n': bytes.Add(10); break;
                case 't': bytes.Add(9); break;
                case 'r': bytes.Add(13); break;
                case 'a': bytes.Add(7); break;
                case 'b': bytes.Add(8); break;
                case 'f': bytes.Add(12); break;
                case 'v': bytes.Add(11); break;
                case '\\' or '"' or '\'': bytes.Add((byte)c); break;
                case '\n': _line++; bytes.Add(10); break;
                case '\r' when Now == '\n': _at++; _line++; bytes.Add(10); break;
                case 'z':
                    while (_at < text.Length && Now is ' ' or '\t' or '\r' or '\n' or '\v' or '\f') { if (Now == '\n') _line++; _at++; }
                    break;
                case 'x':
                    int high = Numbers.HexDigit(Now), low = Numbers.HexDigit(Later); if (high < 0 || low < 0) throw Fail("'\\x' needs two hexadecimal digits after it", _line);
                    bytes.Add((byte)(high * 16 + low)); _at += 2; break;
                case 'u':
                    if (!Take('{')) throw Fail("'\\u' is written like this: \\u{1F680}", _line);
                    int code = 0, digits = 0; while (Numbers.HexDigit(Now) is >= 0 and var digit) { code = Math.Min(code * 16 + digit, 0x110000); digits++; _at++; }
                    if (!Take('}') || digits == 0 || !Rune.IsValid(code)) throw Fail("'\\u{...}' needs the hexadecimal number of a character", _line);
                    bytes.AddRange(utf8[..new Rune(code).EncodeToUtf8(utf8)]); break;
                case >= '0' and <= '9':
                    int value = c - '0'; for (int i = 0; i < 2 && char.IsAsciiDigit(Now); i++) value = value * 10 + text[_at++] - '0';
                    if (value > 255) throw Fail($"'\\{value}' is too large: a byte goes up to 255", _line);
                    bytes.Add((byte)value); break;
                default: throw Fail(_at > text.Length ? $"this text is never closed: the {mark} has no partner on its line"
                    : "a backslash in a text begins a special character, such as \\n for a new line; write \\\\ for the backslash itself", _line);
            }
        }
    }

    /// <summary>How many '=' an opening long bracket has here, or -1 if there is none.</summary>
    private int LongLevel()
    {
        int at = _at + 1; while (at < text.Length && text[at] == '=') at++;
        return at < text.Length && text[at] == '[' ? at - _at - 1 : -1;
    }
    private List<byte> LongText(int level, string what)
    {
        int first = _line; _at += level + 2;
        if (Now == '\r') _at++; if (Now == '\n') { _line++; _at++; }
        string close = "]" + new string('=', level) + "]"; int end = text.IndexOf(close, _at, StringComparison.Ordinal);
        if (end < 0) throw Fail($"this long {what} is never closed: '{close}' is missing", first);
        for (int i = _at; i < end; i++) if (text[i] == '\n') _line++;
        var bytes = what == "text" ? new List<byte>(Encoding.UTF8.GetBytes(text[_at..end])) : []; _at = end + close.Length; return bytes;
    }
}
