using System;
using System.Globalization;
using System.Text;

namespace Game.Scripting;

/// <summary>What Lua says about numbers: 64-bit whole numbers that wrap round, doubles, and how the two mix.</summary>
internal static class Numbers
{
    private const double TwoTo63 = 9223372036854775808.0;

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
    internal static bool Calculate(Op op, in ScriptValue a, in ScriptValue b, out ScriptValue result)
    {
        result = default;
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

    // ---- numbers as texts

    /// <summary>How <c>tostring</c> writes a number that is not a whole one: fourteen digits, and something that shows it is not whole.</summary>
    internal static string Text(double value)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
        string text = General(value, 14, false);
        foreach (char c in text) if (c is '.' or 'e') return text;
        return text + ".0";
    }

    /// <summary>C's <c>%e</c>.</summary>
    internal static string Scientific(double value, int decimals)
    {
        string text = value.ToString("E" + decimals, CultureInfo.InvariantCulture); int e = text.IndexOf('E');
        // .NET writes three digits of exponent, C two or more.
        return text[e + 2] == '0' ? string.Concat(text.AsSpan(0, e), "e", text.AsSpan(e + 1, 1), text.AsSpan(e + 3)) : string.Concat(text.AsSpan(0, e), "e", text.AsSpan(e + 1));
    }
    /// <summary>C's <c>%f</c>.</summary>
    internal static string Plain(double value, int decimals) => value.ToString("F" + decimals, CultureInfo.InvariantCulture);
    /// <summary>C's <c>%g</c>.</summary>
    internal static string General(double value, int digits, bool keepZeros)
    {
        if (digits == 0) digits = 1;
        string text = Scientific(value, digits - 1); int e = text.IndexOf('e'), exponent = int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string result = exponent < -4 || exponent >= digits ? text[..e] : Plain(value, digits - 1 - exponent);
        if (!keepZeros && result.Contains('.')) result = result.TrimEnd('0').TrimEnd('.');
        return exponent < -4 || exponent >= digits ? result + text[e..] : result;
    }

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
        if (value.Tag is ScriptString s) { meter.Charge(8 + (s.Length >> 2)); return Parse(s.Bytes, out number); }
        number = default; return false;
    }

    /// <summary>What <c>..</c> and <c>tostring</c> make of a number.</summary>
    internal static ScriptString ToText(in ScriptValue number, Meter meter)
    {
        meter.Charge(20); return ScriptString.Create(number.IsWhole ? number.Bits.ToString(CultureInfo.InvariantCulture) : Text(number.Double), meter);
    }
    internal static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
}
