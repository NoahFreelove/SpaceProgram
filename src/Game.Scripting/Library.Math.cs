using System;

namespace Game.Scripting;

internal static partial class Library
{
    private static void AddMath()
    {
        void One(string name, Func<double, double> f, int cost) => Add(name, c => c.Return(f(Number(c, 0))), cost, one: f);
        One("math.sqrt", Math.Sqrt, 2); One("math.sin", Elementary.Sin, 8); One("math.cos", Elementary.Cos, 8); One("math.tan", Elementary.Tan, 12);
        One("math.asin", Elementary.Asin, 10); One("math.acos", Elementary.Acos, 10); One("math.exp", Elementary.Exp, 8);
        Add("math.atan", c => c.Return(Elementary.Atan2(Number(c, 0), c[1].IsNil ? 1 : Number(c, 1))), 10, one: x => Elementary.Atan2(x, 1), two: Elementary.Atan2);
        One("math.deg", x => x * (180 / Math.PI), 1); One("math.rad", x => x * (Math.PI / 180), 1);
        Add("math.log", c =>
        {
            double x = Number(c, 0); if (c[1].IsNil) { c.Return(Elementary.Log(x)); return; }
            double b = Number(c, 1); c.Return(b == 2 ? Elementary.Log2(x) : b == 10 ? Elementary.Log10(x) : Elementary.Log(x) / Elementary.Log(b));
        }, 10, one: Elementary.Log);
        Add("math.floor", c => Round(c, Math.Floor));
        Add("math.ceil", c => Round(c, Math.Ceiling));
        Add("math.abs", c => { if (c[0].IsWhole) c.Return(unchecked(c[0].Bits < 0 ? -c[0].Bits : c[0].Bits)); else c.Return(Math.Abs(Number(c, 0))); }, one: Math.Abs);
        Add("math.fmod", c =>
        {
            if (!c[0].IsWhole || !c[1].IsWhole) { double x = Number(c, 0), y = Number(c, 1); c.Meter.Charge(Numbers.ModuloCost(x, y)); c.Return(x % y); return; }
            if (c[1].Bits == 0) throw Bad(c, 1, "a number other than zero"); c.Return(c[1].Bits == -1 ? 0 : c[0].Bits % c[1].Bits);
        });
        Add("math.modf", c => { if (c[0].IsWhole) { c.Return(c[0]); c.Return(0.0); return; } double x = Number(c, 0), whole = Math.Truncate(x); if (Numbers.ToWhole(whole, out long exact)) c.Return(exact); else c.Return(whole); c.Return(double.IsInfinity(x) ? 0.0 : x - whole); });
        Add("math.tointeger", c => { Need(c, 0); c.Return(Numbers.Coerce(c[0], out var n, c.Meter) && n.AsWhole is { } whole ? whole : default(ScriptValue)); });
        Add("math.type", c => { Need(c, 0); if (c[0].AsNumber is null) c.Return(default(ScriptValue)); else c.Return(c[0].IsWhole ? WholeName : RealName); });
        Add("math.ult", c => c.Return((ulong)Whole(c, 0) < (ulong)Whole(c, 1)));
        Add("math.max", c => Best(c, Numbers.Less), two: (a, b) => a < b ? b : a, charges: 2);
        Add("math.min", c => Best(c, (in ScriptValue a, in ScriptValue b) => Numbers.Less(b, a)), two: (a, b) => b < a ? b : a, charges: 2);
        Add("math.random", c =>
        {
            ulong bits = c.Machine.NextRandom(); if (c.Count == 0) { c.Return((bits >> 11) * (1.0 / (1L << 53))); return; }
            long low = c.Count > 1 ? Whole(c, 0) : 1, high = Whole(c, c.Count > 1 ? 1 : 0); if (c.Count == 1 && high == 0) { c.Return((long)bits); return; }
            if (low > high) throw new ScriptError($"math.random: there is no number from {Shown(low)} to {Shown(high)}");
            // Numbers beyond the last full round are thrown away, or some results would come more often than others.
            ulong count = unchecked((ulong)high - (ulong)low) + 1; if (count != 0) { ulong rest = unchecked(0 - count) % count; while (bits < rest) bits = c.Machine.NextRandom(); bits %= count; }
            c.Return(unchecked((long)((ulong)low + bits)));
        }, 4);
        // Without a number this does nothing: chance comes from the game's seed, never from the clock.
        Add("math.randomseed", c => { if (c.Count == 0) return; Number(c, 0); c.Machine.RandomState = (ulong)(c[0].AsWhole ?? (c[0].AsNumber is double.NaN ? 0 : c[0].Bits)); });
    }
    private static readonly ScriptString WholeName = ScriptString.Constant("integer"), RealName = ScriptString.Constant("float");

    private static void Round(ScriptCall c, Func<double, double> how)
    {
        if (c[0].IsWhole) { c.Return(c[0]); return; }
        double x = how(Number(c, 0)); if (Numbers.ToWhole(x, out long whole)) c.Return(whole); else c.Return(x);
    }

    private delegate bool Order(in ScriptValue a, in ScriptValue b);
    private static void Best(ScriptCall c, Order isBetter)
    {
        Number(c, 0); ScriptValue best = Coerced(0); for (int i = 1; i < c.Count; i++) { var next = Coerced(i); if (isBetter(best, next)) best = next; }
        c.Meter.Charge(c.Count); c.Return(best);
        ScriptValue Coerced(int i) => Numbers.Coerce(c[i], out var n, c.Meter) ? n : throw Bad(c, i, "a number");
    }

    // ---- utf8

    /// <summary>The character that starts here, or -1 if there is none that is written correctly. <paramref name="next"/> is the place after it.</summary>
    private static int Decode(ReadOnlySpan<byte> s, int at, out int next)
    {
        int first = s[at], more = first < 0x80 ? 0 : first is >= 0xC2 and < 0xE0 ? 1 : first is >= 0xE0 and < 0xF0 ? 2 : first is >= 0xF0 and < 0xF5 ? 3 : -1; next = at + 1; if (more <= 0) return more < 0 ? -1 : first;
        int code = first & 0x3F >> more; if (at + more >= s.Length) return -1;
        for (int i = 1; i <= more; i++) { if ((s[at + i] & 0xC0) != 0x80) return -1; code = code << 6 | s[at + i] & 0x3F; }
        next = at + more + 1; return code < (more == 1 ? 0x80 : more == 2 ? 0x800 : 0x10000) || code > 0x10FFFF || code is >= 0xD800 and < 0xE000 ? -1 : code;
    }
    private static bool Continues(ScriptString s, long at) => at < s.Length && (s.Bytes[at] & 0xC0) == 0x80;

    private static void AddUtf8()
    {
        Add("utf8.char", c =>
        {
            var result = new Builder(c.Meter); c.Meter.Charge(c.Count); Span<byte> bytes = stackalloc byte[4];
            for (int i = 0; i < c.Count; i++) { long code = Whole(c, i); if (code is < 0 or > 0x10FFFF || !System.Text.Rune.IsValid((int)code)) throw Bad(c, i, "the number of a character"); result.Add(bytes[..new System.Text.Rune((int)code).EncodeToUtf8(bytes)]); }
            c.Return(result.Text());
        });
        Add("utf8.len", c =>
        {
            var s = Text(c, 0); long at = FromEnd(Whole(c, 1, 1), s.Length) - 1, last = FromEnd(Whole(c, 2, -1), s.Length) - 1; int count = 0; if (at < 0 || at > s.Length) throw Bad(c, 1, "a place in the text"); if (last >= s.Length) throw Bad(c, 2, "a place in the text");
            c.Meter.Charge(Math.Max(0, last - at) >> 1); while (at <= last) { if (Decode(s.Bytes, (int)at, out int next) < 0) { c.Return(default(ScriptValue)); c.Return(at + 1); return; } at = next; count++; }
            c.Return(count);
        });
        Add("utf8.codepoint", c =>
        {
            var s = Text(c, 0); long start = Whole(c, 1, 1), at = FromEnd(start, s.Length) - 1, last = FromEnd(Whole(c, 2, at + 1), s.Length) - 1; if (at < 0) throw Bad(c, 1, "a place in the text"); if (last >= s.Length) throw Bad(c, 2, "a place in the text");
            c.Meter.Charge(Math.Max(0, last - at)); while (at <= last) { int code = Decode(s.Bytes, (int)at, out int next); if (code < 0) throw new ScriptError($"utf8.codepoint: there is no UTF-8 character at place {at + 1}"); c.Return(code); at = next; }
        });
        Add("utf8.offset", c =>
        {
            var s = Text(c, 0); long n = Whole(c, 1), at = FromEnd(Whole(c, 2, n >= 0 ? 1 : s.Length + 1), s.Length) - 1, from = at; if (at < 0 || at > s.Length) throw Bad(c, 2, "a place in the text");
            if (n == 0) { while (at > 0 && Continues(s, at)) at--; c.Return(at + 1); return; }
            if (Continues(s, at)) throw new ScriptError($"utf8.offset: place {at + 1} is in the middle of a character");
            if (n < 0) while (n < 0 && at > 0) { do at--; while (at > 0 && Continues(s, at)); n++; }
            else for (n--; n > 0 && at < s.Length; n--) do at++; while (Continues(s, at));
            c.Meter.Charge(Math.Abs(at - from) >> 1); c.Return(n == 0 ? at + 1 : default(ScriptValue));
        });
        Add("#utf8_step", c =>
        {
            var s = Text(c, 0); long at = Whole(c, 1); long from = at; if (at > 0) while (Continues(s, at)) at++; c.Meter.Charge(at - from >> 1); if (at >= s.Length) { c.Return(default(ScriptValue)); return; }
            int code = Decode(s.Bytes, (int)at, out _); if (code < 0) throw new ScriptError($"utf8.codes: there is no UTF-8 character at place {at + 1}"); c.Return(at + 1); c.Return(code);
        });
    }
}
