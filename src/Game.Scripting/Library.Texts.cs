using System;
using System.Globalization;
using System.Text;

namespace Game.Scripting;

internal static partial class Library
{
    private static readonly ScriptString FormatHelper = ScriptString.Constant("format"), GsubHelper = ScriptString.Constant("gsub"), Nothing = ScriptString.Empty;

    /// <summary>Bytes that become a text. Pays as it grows.</summary>
    private struct Builder(Meter meter)
    {
        private byte[] _bytes = []; internal int Length;
        internal Span<byte> Room(long count)
        {
            if (Length + count > meter.LongestText) meter.AllocateText(Length + count); // says that it is too long
            if (Length + count > _bytes.Length) { int size = (int)Math.Max(Length + count, Math.Max(64, _bytes.Length * 2L)); meter.Allocate(Table.ArrayBytes + size); Array.Resize(ref _bytes, size); }
            var room = _bytes.AsSpan(Length, (int)count); Length += (int)count; return room;
        }
        internal void Add(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Room(bytes.Length));
        internal void Add(string ascii) => Encoding.ASCII.GetBytes(ascii, Room(ascii.Length));
        internal void Add(byte value) => Room(1)[0] = value;
        internal readonly ScriptString Text() => ScriptString.Create(_bytes.AsSpan(0, Length), meter);
    }

    // Places in a text count from 1, and from the end if they are negative.
    private static long FromEnd(long place, int length) => place >= 0 ? place : place < -(long)length ? 0 : length + place + 1;

    private static void AddTexts()
    {
        Add("string.len", c => c.Return(Text(c, 0).Length));
        Add("string.sub", c =>
        {
            var s = Text(c, 0); long first = Math.Max(1, FromEnd(Whole(c, 1), s.Length)), last = Math.Min(s.Length, FromEnd(Whole(c, 2, -1), s.Length));
            c.Return(first > last ? Nothing : first == 1 && last == s.Length ? s : ScriptString.Create(s.Bytes.AsSpan((int)first - 1, (int)(last - first) + 1), c.Meter));
        });
        Add("string.upper", c => Change(c, (from, to) => { for (int i = 0; i < from.Length; i++) to[i] = from[i] is >= (byte)'a' and <= (byte)'z' ? (byte)(from[i] - 32) : from[i]; }));
        Add("string.lower", c => Change(c, (from, to) => { for (int i = 0; i < from.Length; i++) to[i] = from[i] is >= (byte)'A' and <= (byte)'Z' ? (byte)(from[i] + 32) : from[i]; }));
        Add("string.reverse", c => Change(c, (from, to) => { from.CopyTo(to); to.Reverse(); }));
        Add("string.rep", c =>
        {
            var s = Text(c, 0); long times = Whole(c, 1); var between = Text(c, 2, Nothing); if (times <= 0 || s.Length + between.Length == 0) { c.Return(Nothing); return; }
            // Anything beyond the longest text is refused, so the product need not be exact, only not wrap round.
            long length = Math.Min(times, 1L << 32) * (s.Length + between.Length) - between.Length; c.Meter.AllocateText(length); var bytes = new byte[length];
            s.Bytes.CopyTo(bytes, 0); int done = s.Length; if (times > 1) { between.Bytes.CopyTo(bytes, done); done += between.Length; }
            while (done < length) { int more = Math.Min(done, (int)length - done); bytes.AsSpan(0, more).CopyTo(bytes.AsSpan(done)); done += more; }
            c.Return(ScriptString.Adopt(bytes));
        });
        Add("string.byte", c =>
        {
            var s = Text(c, 0); long start = Whole(c, 1, 1), first = Math.Max(1, FromEnd(start, s.Length)), last = Math.Min(s.Length, FromEnd(Whole(c, 2, start), s.Length));
            c.Meter.Charge(Math.Max(0, last - first) >> 1); for (long i = first; i <= last; i++) c.Return((long)s.Bytes[i - 1]);
        });
        Add("string.char", c =>
        {
            Span<byte> few = stackalloc byte[64]; var bytes = c.Count <= 64 ? few[..c.Count] : new byte[c.Count];
            for (int i = 0; i < c.Count; i++) { long value = Whole(c, i); bytes[i] = value is >= 0 and <= 255 ? (byte)value : throw Bad(c, i, "a number from 0 to 255"); }
            c.Meter.Charge(c.Count); c.Return(ScriptString.Create(bytes, c.Meter));
        });
        Add("string.format", Format);
        Add("string.find", c => Find(c, true));
        Add("string.match", c => Find(c, false));
        Add("string.gsub", Replace);
        Add("#match_arguments", c => { c.Return(Text(c, 0)); c.Return(Text(c, 1)); long start = FromEnd(Whole(c, 2, 1), Text(c, 0).Length); c.Return(Math.Max(1, start)); });
        // Text, pattern, where to start, end of the last match or nil, whether '^' ties it to the start. Gives where the match starts and what comes after it, and the captures.
        Add("#find_next", c =>
        {
            var s = (ScriptString)c[0].Tag!; var pattern = (ScriptString)c[1].Tag!; int at = (int)Math.Min(c[2].Bits, int.MaxValue) - 1, last = c[3].IsNil ? -1 : (int)c[3].Bits - 1; bool anchored = c[4].IsTrue && pattern.Length > 0 && pattern.Bytes[0] == '^';
            var p = c.Machine.Patterns; p.Use(s, pattern);
            for (; at <= s.Length; at++)
            {
                int end = p.MatchAt(at, anchored ? 1 : 0);
                if (end >= 0 && end != last) { c.Return(at + 1); c.Return(end + 1); for (int i = 0; i < Math.Max(1, p.Captures); i++) c.Return(p.Capture(i, at, end)); p.Done(); return; }
                if (anchored) break;
            }
            p.Done(); c.Return(default(ScriptValue));
        }, 10);
    }

    private delegate void Changing(ReadOnlySpan<byte> from, Span<byte> to);
    private static void Change(ScriptCall c, Changing how)
    {
        var s = Text(c, 0); c.Meter.AllocateText(s.Length); c.Meter.Charge(s.Length >> 3); var bytes = new byte[s.Length]; how(s.Bytes, bytes); c.Return(ScriptString.Adopt(bytes));
    }

    private static void Find(ScriptCall c, bool wantsPlace)
    {
        var s = Text(c, 0); var pattern = Text(c, 1); long start = Math.Max(1, FromEnd(Whole(c, 2, 1), s.Length)); if (start > s.Length + 1) { c.Return(default(ScriptValue)); return; }
        int at = (int)start - 1;
        if (wantsPlace && !c[3].IsTrue) c.Meter.Charge(pattern.Length >> 3); // for looking whether there is anything special in it, which .NET does byte by byte
        if (wantsPlace && (c[3].IsTrue || pattern.Bytes.AsSpan().IndexOfAny("^$*+?.([%-"u8) < 0))
        {
            int found = IndexOf(c, s.Bytes.AsSpan(at), pattern.Bytes); if (found < 0) c.Return(default(ScriptValue)); else { c.Return(at + found + 1); c.Return(at + found + pattern.Length); }
            return;
        }
        var p = c.Machine.Patterns; bool anchored = pattern.Length > 0 && pattern.Bytes[0] == '^'; p.Use(s, pattern);
        do
        {
            int end = p.MatchAt(at, anchored ? 1 : 0); if (end < 0) continue;
            if (wantsPlace) { c.Return(at + 1); c.Return(end); }
            for (int i = 0; i < (wantsPlace ? p.Captures : Math.Max(1, p.Captures)); i++) c.Return(p.Capture(i, at, end));
            p.Done(); return;
        }
        while (++at <= s.Length && !anchored);
        p.Done(); c.Return(default(ScriptValue));
    }

    private static int IndexOf(ScriptCall c, ReadOnlySpan<byte> text, ReadOnlySpan<byte> wanted)
    {
        if (wanted.Length == 0) return 0;
        if (wanted.Length <= 32) { c.Meter.Charge(text.Length >> 3); return text.IndexOf(wanted); }
        // .NET compares the whole of a long text at every place where it could be. That can take the product of both lengths, so it is counted.
        long steps = 0;
        for (int at = 0; at <= text.Length - wanted.Length;)
        {
            int next = text[at..].IndexOf(wanted[0]); if (next < 0 || at + next > text.Length - wanted.Length) { c.Meter.Charge((next < 0 ? text.Length - at : next) >> 5); break; }
            at += next;
            int same = text.Slice(at, wanted.Length).CommonPrefixLength(wanted), work = 2 + next / 32 + same / 32; c.Meter.Charge(work); if (same == wanted.Length) return at;
            if (c.Machine.IsOverBudget) throw c.Machine.OutOfBudget(); if ((steps += work) > c.Machine.Limits.PatternSteps) throw new ScriptError("looking for this long text takes too long");
            at++;
        }
        return -1;
    }

    private static void Replace(ScriptCall c)
    {
        var s = Text(c, 0); var pattern = Text(c, 1); if (c[2].Tag is not (Table or Function)) { if (c[2].Tag is not ScriptString && c[2].AsNumber is null) throw Bad(c, 2, "a text, a table or a function"); }
        long most = Whole(c, 3, long.MaxValue); if (c[2].Tag is Table or Function) { if (c[0].Tag is not ScriptString || c[1].Tag is not ScriptString) throw Bad(c, c[0].Tag is ScriptString ? 1 : 0, "a text"); Fall(c, GsubHelper); return; }
        var with = Text(c, 2); var p = c.Machine.Patterns; bool anchored = pattern.Length > 0 && pattern.Bytes[0] == '^'; var result = new Builder(c.Meter); int at = 0, last = -1, count = 0, copied = 0; p.Use(s, pattern);
        while (count < most)
        {
            int end = p.MatchAt(at, anchored ? 1 : 0);
            if (end >= 0 && end != last)
            {
                count++; result.Add(s.Bytes.AsSpan(copied, at - copied));
                for (int i = 0; i < with.Length; i++)
                {
                    byte b = with.Bytes[i]; if (b != '%') { result.Add(b); continue; }
                    byte which = ++i < with.Length ? with.Bytes[i] : (byte)0; if (which == '%') { result.Add(which); continue; }
                    if (which == '0') { result.Add(s.Bytes.AsSpan(at, end - at)); continue; }
                    if (which is < (byte)'1' or > (byte)'9') throw new ScriptError($"string.gsub: '%' in the replacement {with.Quoted()} stands for a capture and needs a digit after it. Write '%%' for the sign itself");
                    var part = p.Capture(which - '1', at, end); result.Add(((ScriptString)(part.Tag as ScriptString ?? Numbers.ToText(part, c.Meter))).Bytes);
                }
                c.Meter.Charge(3 + with.Length); at = last = copied = end;
            }
            else if (at < s.Length) at++; else break;
            if (anchored) break;
            if (c.Machine.IsOverBudget) throw c.Machine.OutOfBudget();
        }
        p.Done(); if (count == 0) c.Return(s); else { result.Add(s.Bytes.AsSpan(copied)); c.Return(result.Text()); }
        c.Return(count);
    }

    // ---- string.format

    private static void Format(ScriptCall c)
    {
        var form = Text(c, 0); for (int i = 1; i < c.Count; i++) if (!c.Machine.Metamethod(c[i], Meta.ToText).IsNil) { Fall(c, FormatHelper); return; }
        var result = new Builder(c.Meter); int argument = 0; var f = form.Bytes; c.Meter.Charge(f.Length >> 1); Span<byte> body = stackalloc byte[Numbers.Longest];
        for (int i = 0; i < f.Length; i++)
        {
            if (f[i] != '%') { result.Add(f[i]); continue; }
            if (++i < f.Length && f[i] == '%') { result.Add((byte)'%'); continue; }
            int start = i; bool left = false, plus = false, space = false, full = false, zero = false;
            for (; i < f.Length; i++)
            {
                if (f[i] == '-') left = true; else if (f[i] == '+') plus = true; else if (f[i] == ' ') space = true; else if (f[i] == '#') full = true; else if (f[i] == '0') zero = true; else break;
            }
            int width = Digits(f, ref i) ?? 0; int? precision = null; if (i < f.Length && f[i] == '.') { i++; precision = Digits(f, ref i) ?? 0; }
            char kind = i < f.Length ? (char)f[i] : '\0'; string Written() { string all = Encoding.Latin1.GetString(f.AsSpan(start, Math.Min(f.Length - 1, i) - start + 1)); return all.Length > 20 ? all[..20] + "..." : all; }
            if (width > 99 || precision > 99 || i - start > 12) throw new ScriptError($"string.format: '%{Written()}' asks for too many places; the most is 99");
            argument++; c.Meter.Charge(12 + width + (kind is 'd' or 'i' or 's' or 'c' ? 0 : 40 + 4 * (precision ?? 0))); int length, zeros = 0; var sign = ""u8;
            switch (kind)
            {
                case 'd' or 'i' or 'x' or 'X' or 'o':
                {
                    long n = Whole(c, argument); ulong size = (ulong)n; length = 0;
                    if (kind is 'd' or 'i') { if (n < 0) { size = unchecked(0 - size); sign = "-"u8; } else sign = plus ? "+"u8 : space ? " "u8 : ""u8; size.TryFormat(body, out length, default, CultureInfo.InvariantCulture); }
                    else if (kind == 'o') { for (ulong rest = size; rest > 0 || length == 0; rest >>= 3) body[length++] = (byte)('0' + (rest & 7)); body[..length].Reverse(); if (full && n != 0) sign = "0"u8; }
                    else { size.TryFormat(body, out length, new ReadOnlySpan<char>(in kind), CultureInfo.InvariantCulture); if (full && n != 0) sign = kind == 'x' ? "0x"u8 : "0X"u8; }
                    if (precision is { } places) { if (places == 0 && n == 0) length = 0; zeros = Math.Max(0, places - length); zero = false; }
                    break;
                }
                case 'c': body[0] = (byte)Whole(c, argument); length = 1; zero = false; break;
                case 'e' or 'E' or 'f' or 'F' or 'g' or 'G':
                {
                    double n = Number(c, argument); double size = Math.Abs(n); int places = precision ?? 6; sign = double.IsNaN(n) ? ""u8 : double.IsNegative(n) ? "-"u8 : plus ? "+"u8 : space ? " "u8 : ""u8;
                    if ((kind | 32) == 'f' && size > 1e15 && double.IsFinite(size)) c.Meter.Charge(2L * Math.ILogB(size) / 3); // twice the digits before the point
                    if (!double.IsFinite(n)) { (double.IsNaN(n) ? "nan"u8 : "inf"u8).CopyTo(body); length = 3; zero = false; }
                    else length = (kind | 32) == 'e' ? Numbers.Scientific(size, places, body) : (kind | 32) == 'f' ? Numbers.Plain(size, places, body) : Numbers.General(size, places, full, body);
                    if (char.IsUpper(kind)) foreach (ref byte b in body[..length]) if (b >= 'a') b -= 32;
                    break;
                }
                case 's':
                {
                    if (argument >= c.Count) throw Bad(c, argument, "a value");
                    var text = ToText(c, c[argument]).Bytes.AsSpan(); if (precision is { } places && places < text.Length) text = text[..places];
                    if (!left && width > text.Length) result.Room(width - text.Length).Fill((byte)' '); c.Meter.Charge(text.Length >> 4); result.Add(text); if (left && width > text.Length) result.Room(width - text.Length).Fill((byte)' ');
                    continue;
                }
                case 'q':
                    if (i > start) throw new ScriptError("string.format: '%q' takes no width"); if (argument >= c.Count) throw Bad(c, argument, "a value");
                    Quote(c, ref result, c[argument]); continue;
                default: throw new ScriptError($"string.format: '%{Written()}' is not something it can write. There are %d %x %o %c %f %e %g %s %q, and %% for the sign itself");
            }
            int missing = width - sign.Length - zeros - length;
            if (missing > 0 && !left && !zero) result.Room(missing).Fill((byte)' ');
            result.Add(sign); if (missing > 0 && !left && zero) result.Room(missing).Fill((byte)'0');
            if (zeros > 0) result.Room(zeros).Fill((byte)'0'); result.Add(body[..length]);
            if (missing > 0 && left) result.Room(missing).Fill((byte)' ');
        }
        c.Return(result.Text());
    }
    private static int? Digits(byte[] f, ref int i)
    {
        int first = i, value = 0; for (; i < f.Length && char.IsAsciiDigit((char)f[i]); i++) value = Math.Min(1000, value * 10 + f[i] - '0'); return i == first ? null : value;
    }

    /// <summary>So that Lua would read it back as the same value.</summary>
    private static void Quote(ScriptCall c, ref Builder to, in ScriptValue value)
    {
        if (value.Tag is not ScriptString s)
        {
            if (value.IsReal) to.Add(double.IsNaN(value.Double) ? "(0/0)" : double.IsInfinity(value.Double) ? value.Double > 0 ? "1e9999" : "-1e9999" : value.Double == Math.Floor(value.Double) && Math.Abs(value.Double) < 1e15 ? Numbers.Shown(value) : value.Double.ToString("R", CultureInfo.InvariantCulture));
            else if (value.IsWhole && value.Bits == long.MinValue) to.Add("0x8000000000000000"); else if (value.Kind <= ScriptKind.Number) to.Add(ToText(c, value).Bytes); else throw new ScriptError($"string.format: '%q' cannot write {value}");
            return;
        }
        c.Meter.Charge(s.Length); to.Add((byte)'"');
        for (int i = 0; i < s.Length; i++)
        {
            byte b = s.Bytes[i]; if (b is (byte)'"' or (byte)'\\' or (byte)'\n') { to.Add((byte)'\\'); to.Add(b); }
            else if (b < 32 || b == 127)
            {
                bool all = i + 1 < s.Length && char.IsAsciiDigit((char)s.Bytes[i + 1]); to.Add((byte)'\\');
                if (all || b >= 100) to.Add((byte)('0' + b / 100)); if (all || b >= 10) to.Add((byte)('0' + b / 10 % 10)); to.Add((byte)('0' + b % 10)); c.Meter.Charge(3);
            }
            else to.Add(b);
        }
        to.Add((byte)'"');
    }
}
