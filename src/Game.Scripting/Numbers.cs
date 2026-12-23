using System;
using System.Globalization;
using System.Text;

namespace Game.Scripting;

/// <summary>What Lua says about numbers: 64-bit whole numbers that wrap round, doubles, and how the two mix.</summary>
internal static class Numbers
{
    private const double TwoTo63 = 9223372036854775808.0;
    internal const double TwoTo53 = 9007199254740992.0;

    internal static bool ToWhole(double value, out long whole)
    {
        if (value >= -TwoTo63 && value < TwoTo63) { whole = (long)value; return whole == value; }
        whole = 0; return false;
    }

    internal static bool Same(long a, double b) => ToWhole(b, out long whole) && whole == a;
    internal static bool Less(long a, double b) => b >= TwoTo63 || b > -TwoTo63 && a < (long)Math.Ceiling(b);
    internal static bool Less(double a, long b) => a < -TwoTo63 || a < TwoTo63 && (long)Math.Floor(a) < b;
    internal static bool LessOrSame(long a, double b) => b >= TwoTo63 || b >= -TwoTo63 && a <= (long)Math.Floor(b);
    internal static bool LessOrSame(double a, long b) => a < -TwoTo63 || a < TwoTo63 && (long)Math.Ceiling(a) <= b;

    internal static bool Less(in ScriptValue a, in ScriptValue b) => a.IsWhole
        ? b.IsWhole ? a.Bits < b.Bits : Less(a.Bits, b.Double) : b.IsWhole ? Less(a.Double, b.Bits) : a.Double < b.Double;
    internal static bool LessOrSame(in ScriptValue a, in ScriptValue b) => a.IsWhole
        ? b.IsWhole ? a.Bits <= b.Bits : LessOrSame(a.Bits, b.Double) : b.IsWhole ? LessOrSame(a.Double, b.Bits) : a.Double <= b.Double;

    /// <summary>A remainder is worked out a few bits at a time, so what it takes grows with how much larger the first number is. Nothing for all but odd ones.</summary>
    internal static int ModuloCost(double a, double b) => Math.Abs(a) > Math.Abs(b) * TwoTo53 && b != 0 && double.IsFinite(a) ? Math.ILogB(a) - Math.ILogB(b) >> 5 : 0;
    internal static double Modulo(double a, double b) { double rest = a % b; return rest > 0 && b < 0 || rest < 0 && b > 0 ? rest + b : rest; }
    internal static long Modulo(long a, long b)
    {
        if (b == -1) return 0; // the one case the processor cannot do
        long rest = a % b; return rest != 0 && (rest ^ b) < 0 ? rest + b : rest;
    }
    internal static long FloorDivide(long a, long b)
    {
        if (b == -1) return unchecked(-a);
        long quotient = a / b; return a % b != 0 && (a ^ b) < 0 ? quotient - 1 : quotient;
    }
    internal static long ShiftLeft(long value, long by) => by <= -64 || by >= 64 ? 0 : by >= 0 ? value << (int)by : (long)((ulong)value >> (int)-by);

    /// <summary>An operation on two numbers. False if one of them is not a number, or not a whole one where it has to be.</summary>
    /// <param name="result">May be one of the two. It is left as it was if they are not numbers.</param>
    internal static bool Calculate(Op op, in ScriptValue a, in ScriptValue b, ref ScriptValue result)
    {
        if (op >= Op.BitAnd && op <= Op.ShiftRight)
        {
            if (a.AsWhole is not { } x || b.AsWhole is not { } y) return false;
            result = op switch { Op.BitAnd => x & y, Op.BitOr => x | y, Op.BitXor => x ^ y, Op.ShiftLeft => ShiftLeft(x, y), _ => ShiftLeft(x, y == long.MinValue ? 64 : -y) };
            return true;
        }
        if (a.IsWhole && b.IsWhole && op is not (Op.Divide or Op.Power))
        {
            long x = a.Bits, y = b.Bits;
            if (y == 0 && (op is Op.FloorDivide or Op.Modulo))
                throw new ScriptError(op == Op.Modulo ? "cannot take the remainder of a division by zero ('n % 0')" : "cannot divide a whole number by zero with '//'");
            result = op switch
            {
                Op.Add => unchecked(x + y), Op.Subtract => unchecked(x - y), Op.Multiply => unchecked(x * y),
                Op.FloorDivide => FloorDivide(x, y), _ => Modulo(x, y)
            };
            return true;
        }
        if (!a.ToDouble(out double p) || !b.ToDouble(out double q)) return false;
        result = op switch
        {
            Op.Add => p + q, Op.Subtract => p - q, Op.Multiply => p * q, Op.Divide => p / q,
            Op.FloorDivide => Math.Floor(p / q), Op.Modulo => Modulo(p, q), _ => Elementary.Pow(p, q)
        };
        return true;
    }

    // ---- numbers as texts. Always into bytes the caller has, because scripts do this a lot and strings would be garbage.

    /// <summary>Room for any number with any number of places up to 99.</summary>
    internal const int Longest = 512;

    /// <summary>How <c>tostring</c> and <c>..</c> write a number: a whole one in full, any other with fourteen digits and something that shows it is not whole.</summary>
    internal static int Write(in ScriptValue number, Span<byte> to)
    {
        int length; if (number.IsWhole) { number.Bits.TryFormat(to, out length, default, CultureInfo.InvariantCulture); return length; }
        double value = number.Double; if (!double.IsFinite(value)) { var word = double.IsNaN(value) ? "nan"u8 : value > 0 ? "inf"u8 : "-inf"u8; word.CopyTo(to); return word.Length; }
        length = General(value, 14, false, to); if (to[..length].IndexOfAny((byte)'.', (byte)'e') >= 0) return length;
        to[length] = (byte)'.'; to[length + 1] = (byte)'0'; return length + 2;
    }

    private static int Format(double value, char kind, int places, Span<byte> to)
    {
        ReadOnlySpan<char> how = stackalloc char[] { kind, (char)('0' + places / 10), (char)('0' + places % 10) }; return value.TryFormat(to, out int length, how, CultureInfo.InvariantCulture) ? length : throw ScriptError.Damaged();
    }
    /// <summary>C's <c>%f</c>.</summary>
    internal static int Plain(double value, int decimals, Span<byte> to) => Format(value, 'F', decimals, to);
    /// <summary>C's <c>%e</c>.</summary>
    internal static int Scientific(double value, int decimals, Span<byte> to)
    {
        // .NET writes three digits of exponent, C two or more.
        int length = Format(value, 'E', decimals, to), e = length - 5; to[e] = (byte)'e'; if (to[e + 2] != '0') return length;
        to[e + 2] = to[e + 3]; to[e + 3] = to[e + 4]; return length - 1;
    }
    /// <summary>C's <c>%g</c>.</summary>
    internal static int General(double value, int digits, bool keepZeros, Span<byte> to)
    {
        if (digits == 0) digits = 1;
        Span<byte> made = stackalloc byte[128]; int length = Scientific(value, digits - 1, made), e = made[..length].LastIndexOf((byte)'e'), exponent = 0; foreach (byte b in made[(e + 2)..length]) exponent = exponent * 10 + b - '0';
        if (made[e + 1] == '-') exponent = -exponent;
        int at = 0; if (made[0] == '-') { to[at++] = (byte)'-'; made = made[1..]; e--; length--; }
        // The digits without the point, and where the point goes.
        Span<byte> all = stackalloc byte[100]; all[0] = made[0]; if (digits > 1) made[2..e].CopyTo(all[1..]);
        bool isScientific = exponent < -4 || exponent >= digits; int whole = isScientific ? 1 : exponent + 1;
        if (!keepZeros) while (digits > Math.Max(whole, 1) && all[digits - 1] == '0') digits--;
        if (whole <= 0) { to[at++] = (byte)'0'; to[at++] = (byte)'.'; for (; whole < 0; whole++) to[at++] = (byte)'0'; all[..digits].CopyTo(to[at..]); at += digits; }
        else { all[..whole].CopyTo(to[at..]); at += whole; if (digits > whole || keepZeros) { to[at++] = (byte)'.'; all[whole..digits].CopyTo(to[at..]); at += digits - whole; } }
        if (value == 0 && !keepZeros) { at = to[0] == '-' ? 2 : 1; to[at - 1] = (byte)'0'; }
        if (isScientific) { made[e..length].CopyTo(to[at..]); at += length - e; }
        return at;
    }

    /// <summary>For messages: 12,000 in every country.</summary>
    internal static string Grouped(double count) => count.ToString("N0", CultureInfo.InvariantCulture);
    /// <summary>For messages.</summary>
    internal static string Shown(in ScriptValue number) { Span<byte> text = stackalloc byte[Longest]; return Encoding.ASCII.GetString(text[..Write(number, text)]); }

    // ---- texts as numbers

    private static bool IsSpace(byte b) => b is (byte)' ' or >= 9 and <= 13;
    internal static int HexDigit(int c) => c is >= '0' and <= '9' ? c - '0' : (c | 32) is >= 'a' and <= 'f' ? (c | 32) - 'a' + 10 : -1;

    /// <summary>Reads a number the way Lua does in a program, in <c>tonumber</c> and where a text is used in a sum.</summary>
    internal static bool Parse(ReadOnlySpan<byte> text, out ScriptValue value)
    {
        value = default;
        while (text.Length > 0 && IsSpace(text[0])) text = text[1..];
        while (text.Length > 0 && IsSpace(text[^1])) text = text[..^1];
        bool negative = false; if (text.Length > 0 && (text[0] is (byte)'-' or (byte)'+')) { negative = text[0] == '-'; text = text[1..]; }
        if (text.Length > 1 && text[0] == '0' && (text[1] | 32) == 'x') return ParseHex(text[2..], negative, out value);
        int digits = 0, i = 0; ulong whole = 0; bool fits = true;
        for (; i < text.Length && text[i] is >= (byte)'0' and <= (byte)'9'; i++, digits++)
        {
            uint d = (uint)(text[i] - '0'); fits &= whole < 922337203685477580 || whole == 922337203685477580 && d <= (negative ? 8u : 7u);
            whole = unchecked(whole * 10 + d);
        }
        if (i == text.Length)
        {
            if (digits == 0) return false;
            if (fits) { value = unchecked(negative ? -(long)whole : (long)whole); return true; }
        }
        if (i < text.Length && text[i] == '.') for (i++; i < text.Length && text[i] is >= (byte)'0' and <= (byte)'9'; i++) digits++;
        if (digits == 0) return false;
        if (i < text.Length && (text[i] | 32) == 'e')
        {
            i++; if (i < text.Length && (text[i] is (byte)'-' or (byte)'+')) i++;
            int first = i; while (i < text.Length && text[i] is >= (byte)'0' and <= (byte)'9') i++;
            if (i == first) return false;
        }
        if (i != text.Length || !double.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double real)) return false;
        value = negative ? -real : real; return true;
    }

    private static bool ParseHex(ReadOnlySpan<byte> text, bool negative, out ScriptValue value)
    {
        value = default; ulong whole = 0, mantissa = 0; int digits = 0, exponent = 0, i = 0; bool real = false, dropped = false;
        for (; i < text.Length; i++)
        {
            if (text[i] == '.') { if (real) return false; real = true; continue; }
            int d = HexDigit(text[i]); if (d < 0) break;
            digits++; whole = whole << 4 | (uint)d; if (real) exponent -= 4;
            if (mantissa >> 60 == 0) mantissa = mantissa << 4 | (uint)d; else { exponent += 4; dropped |= d != 0; }
        }
        if (digits == 0) return false;
        if (i < text.Length && (text[i] | 32) == 'p')
        {
            real = true; i++; bool minus = i < text.Length && text[i] == '-'; if (i < text.Length && (text[i] is (byte)'-' or (byte)'+')) i++;
            int first = i, power = 0; for (; i < text.Length && text[i] is >= (byte)'0' and <= (byte)'9'; i++) power = Math.Min(100_000_000, power * 10 + text[i] - '0');
            if (i == first) return false;
            exponent += minus ? -power : power;
        }
        if (i != text.Length) return false;
        if (!real) value = unchecked(negative ? -(long)whole : (long)whole);
        else { double result = Math.ScaleB((double)(dropped ? mantissa | 1 : mantissa), exponent); value = negative ? -result : result; }
        return true;
    }

    /// <summary>A number, or a text that reads as one.</summary>
    internal static bool Coerce(in ScriptValue value, out ScriptValue number, Meter meter)
    {
        if (value.IsWhole || value.IsReal) { number = value; return true; }
        if (value.Tag is ScriptString s) { meter.Charge(8 + (s.Length >> 1)); return Parse(s.Bytes, out number); }
        number = default; return false;
    }

    /// <summary>What <c>..</c> and <c>tostring</c> make of a number.</summary>
    internal static ScriptString ToText(in ScriptValue number, Meter meter)
    {
        meter.Charge(number.IsWhole ? 10 : 40); Span<byte> text = stackalloc byte[Longest]; return ScriptString.Create(text[..Write(number, text)], meter);
    }
    internal static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
