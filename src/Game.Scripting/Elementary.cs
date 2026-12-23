using System;

namespace Game.Scripting;

/// <summary>Sines, logarithms and powers out of additions, multiplications and divisions. .NET asks the system's C library for
/// these, and the last digit then depends on whose library it is. A script has to give the same result everywhere.</summary>
/// <remarks>The usual series after the usual reductions. Where the last bit would suffer, sums are kept as a pair of doubles, so
/// results are within one unit in the last place, and powers and logarithms that come out even do so exactly. The constants
/// were computed offline (mpmath, 400 bits). Square roots and rounding are exact in every processor and come from .NET.</remarks>
internal static class Elementary
{
    private const double Ln2 = 0.6931471805599453, Ln2B = 2.3190468138462996e-17, Ln2C = 5.707708438416212e-34, PerLn2 = 1.4426950408889634;
    private const double HalfPi = 1.5707963267948966, HalfPiB = 6.123233995736766e-17, HalfPiC = -1.4973849048591698e-33, PerHalfPi = 0.6366197723675814;
    private static readonly double[] ArcEighths = [0, 0.12435499454676144, 0.24497866312686414, 0.35877067027057225, 0.4636476090008061,
        0.5585993153435624, 0.6435011087932844, 0.7188299996216245, 0.7853981633974483];
    private static readonly double[] ArcEighthsB = [0, -3.1253241424539383e-18, 1.0698755618734451e-17, -2.4623815582638635e-17, 2.2698777452961687e-17,
        -5.4556305485916264e-18, 1.5834785051444286e-17, -2.1478388444456983e-17, 3.061616997868383e-17];

    /// <summary>The sum of two doubles, the second far smaller than the first.</summary>
    private readonly record struct Pair(double Hi, double Lo)
    {
        internal static Pair Sum(double a, double b) { double s = a + b, t = s - a; return new(s, a - (s - t) + (b - t)); }
        internal static Pair Product(double a, double b) { double p = a * b; return new(p, Math.FusedMultiplyAdd(a, b, -p)); }
        private static Pair Tidy(double a, double b) { double s = a + b; return new(s, b - (s - a)); }
        public static Pair operator +(Pair a, Pair b) { var s = Sum(a.Hi, b.Hi); return Tidy(s.Hi, s.Lo + (a.Lo + b.Lo)); }
        public static Pair operator *(Pair a, Pair b) { var p = Product(a.Hi, b.Hi); return Tidy(p.Hi, p.Lo + (a.Hi * b.Lo + a.Lo * b.Hi)); }
        internal static Pair Quotient(double a, Pair b)
        {
            double q = a / b.Hi, rest = Math.FusedMultiplyAdd(-q, b.Hi, a) - q * b.Lo; return Tidy(q, rest / b.Hi);
        }
    }

    // ---- powers and logarithms

    internal static double Exp(double x) => double.IsNaN(x) ? x : Exp(x, 0);

    private static double Exp(double x, double more)
    {
        if (x > 709.8) return double.PositiveInfinity;
        if (x < -745.2) return 0;
        double k = Math.Floor(x * PerLn2 + .5); var p = Pair.Product(k, Ln2);
        var r = new Pair(x - p.Hi, more - p.Lo) + new Pair(-k * Ln2B, 0); double z = r.Hi;
        double tail = z * z * (1 / 2.0 + z * (1 / 6.0 + z * (1 / 24.0 + z * (1 / 120.0 + z * (1 / 720.0 + z * (1 / 5040.0 + z * (1 / 40320.0
            + z * (1 / 362880.0 + z * (1 / 3628800.0 + z * (1 / 39916800.0 + z * (1 / 479001600.0 + z / 6227020800.0)))))))))));
        var s = Pair.Sum(1, z); return Math.ScaleB(s.Hi + (s.Lo + r.Lo * (1 + z) + tail), (int)k);
    }

    /// <summary>For finite numbers above zero.</summary>
    private static Pair LogPair(double x)
    {
        int e = 0; if (x < 2.2250738585072014e-308) { x *= 18014398509481984; e = -54; }
        long bits = BitConverter.DoubleToInt64Bits(x); e += (int)(bits >> 52) - 1023;
        double m = BitConverter.Int64BitsToDouble(bits & 0xFFFFFFFFFFFFF | 1023L << 52); if (m > 1.4142135623730951) { m /= 2; e++; }
        // log m = 2 (s + s^3/3 + s^5/5 + ...) with s = (m - 1) / (m + 1)
        var s = Pair.Quotient(m - 1, Pair.Sum(m, 1)); var z = s * s; double w = z.Hi;
        double tail = w * (1 / 7.0 + w * (1 / 9.0 + w * (1 / 11.0 + w * (1 / 13.0 + w * (1 / 15.0 + w * (1 / 17.0 + w * (1 / 19.0
            + w * (1 / 21.0 + w * (1 / 23.0 + w * (1 / 25.0 + w * (1 / 27.0 + w / 29.0)))))))))));
        var series = z * (new Pair(0.3333333333333333, 1.850371707708594e-17) + z * (new Pair(.2, -1.1102230246251566e-17) + new Pair(tail, 0)));
        var log = s + s * series; log = new(2 * log.Hi, 2 * log.Lo);
        return e == 0 ? log : Pair.Product(e, Ln2) + new Pair(e * Ln2B, 0) + log;
    }

    private static bool OddLog(double x, out double result)
    {
        result = x == 0 ? double.NegativeInfinity : x > 0 ? x : double.NaN; return !(x > 0) || double.IsPositiveInfinity(x);
    }
    internal static double Log(double x) => OddLog(x, out double odd) ? odd : LogPair(x).Hi;
    internal static double Log2(double x) => OddLog(x, out double odd) ? odd : (LogPair(x) * new Pair(PerLn2, 2.0355273740931033e-17)).Hi;
    internal static double Log10(double x) => OddLog(x, out double odd) ? odd : (LogPair(x) * new Pair(0.4342944819032518, 1.098319650216765e-17)).Hi;

    internal static double Pow(double x, double y)
    {
        if (y == 2) return x * x;
        if (y == 0 || x == 1) return 1;
        if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
        double size = Math.Abs(x); bool whole = Math.Floor(y) == y, odd = whole && Math.Abs(y) < 9007199254740992 && Math.Abs(y % 2) == 1;
        if (double.IsInfinity(y)) return size == 1 ? 1 : size > 1 == y > 0 ? double.PositiveInfinity : 0;
        if (x == 0 || double.IsInfinity(x)) { double end = x == 0 == y > 0 ? 0 : double.PositiveInfinity; return odd && double.IsNegative(x) ? -end : end; }
        if (x < 0 && !whole) return double.NaN;
        if (y == .5) return Math.Sqrt(x);
        double result = whole && Math.Abs(y) <= 1024 && Repeated(size, (int)Math.Abs(y), y < 0, out double exact) ? exact : FromLog(size, y);
        return x < 0 && odd ? -result : result;
    }

    private static double FromLog(double x, double y)
    {
        var log = LogPair(x); var p = Pair.Product(y, log.Hi);
        return p.Hi > 709.8 ? double.PositiveInfinity : p.Hi < -745.2 ? 0 : Exp(p.Hi, p.Lo + y * log.Lo);
    }

    private static bool Repeated(double x, int times, bool inverse, out double result)
    {
        Pair power = new(1, 0), square = new(x, 0);
        while (true)
        {
            if ((times & 1) != 0) power *= square;
            if ((times >>= 1) == 0) break;
            square *= square;
        }
        // Outside this range the second half of a pair is lost.
        result = inverse ? Pair.Quotient(1, power).Hi : power.Hi; return power.Hi is > 1e-280 and < 1e280 && double.IsFinite(square.Hi);
    }

    // ---- angles

    /// <summary>Takes away quarter turns until at most an eighth of a turn is left. Returns which quarter it was in.</summary>
    private static int Reduce(double x, out double r, out double more)
    {
        if (Math.Abs(x) > 1e15) x %= 4 * HalfPi; // such an angle says nothing any more: its neighbours are far more than a turn away
        double n = Math.Floor(x * PerHalfPi + .5);
        if (n == 0) { r = x; more = 0; return 0; }
        // Almost always the nearest quarter turn is far enough away for this to be exact enough.
        double turns = n * HalfPi, left = x - turns, gone = Math.FusedMultiplyAdd(n, HalfPi, -turns) + n * HalfPiB; r = left - gone; more = left - r - gone;
        if (Math.Abs(r) > 1e-4 && Math.Abs(n) < 1e6) return (int)((long)n & 3);
        Pair a = Pair.Product(-n, HalfPi), b = Pair.Product(-n, HalfPiB); var rest = new Pair(x + a.Hi, 0) + new Pair(a.Lo, 0) + b + new Pair(-n * HalfPiC, 0);
        r = rest.Hi; more = rest.Lo; return (int)((long)n & 3);
    }

    private static double SinOf(double r, double more)
    {
        // Written in pairs, because the processor can then work on several at a time.
        double z = r * r, w = z * z, series = -1 / 6.0 + z * (1 / 120.0) + w * (-1 / 5040.0 + z * (1 / 362880.0))
            + w * w * (-1 / 39916800.0 + z * (1 / 6227020800.0) + w * (-1 / 1307674368000.0 + z * (1 / 355687428096000.0)));
        return r + (r * z * series + more * (1 - z / 2));
    }
    private static double CosOf(double r, double more)
    {
        double z = r * r, w = z * z, series = 1 / 24.0 + z * (-1 / 720.0) + w * (1 / 40320.0 + z * (-1 / 3628800.0))
            + w * w * (1 / 479001600.0 + z * (-1 / 87178291200.0) + w * (1 / 20922789888000.0 + z * (-1 / 6402373705728000.0)));
        double half = z / 2, most = 1 - half; return most + (1 - most - half + (w * series - r * more));
    }

    internal static double Sin(double x) => Turned(x, 0);
    internal static double Cos(double x) => Turned(x, 1);
    private static double Turned(double x, int quarters)
    {
        if (!double.IsFinite(x)) return double.NaN;
        if (x == 0 && quarters == 0) return x;
        int q = Reduce(x, out double r, out double more) + quarters & 3; double value = (q & 1) == 0 ? SinOf(r, more) : CosOf(r, more);
        return q >= 2 ? -value : value;
    }
    internal static double Tan(double x)
    {
        if (!double.IsFinite(x)) return double.NaN;
        if (x == 0) return x;
        int q = Reduce(x, out double r, out double more); double s = SinOf(r, more), c = CosOf(r, more); return (q & 1) == 0 ? s / c : -c / s;
    }

    internal static double Atan(double x)
    {
        if (double.IsNaN(x) || x == 0) return x;
        double t = Math.Abs(x), result = t > 1 ? Beyond(1 / t) : Arc(t, out double more) + more; return x < 0 ? -result : result;
    }
    /// <summary>The angle of a slope steeper than 1, given the slope the other way.</summary>
    private static double Beyond(double t) => HalfPi - (Arc(t, out double less) + (less - HalfPiB));
    // For 0 to 1, as the nearest eighth and what is left.
    private static double Arc(double t, out double more)
    {
        int k = (int)(t * 8 + .5); double c = k / 8.0, u = k == 0 ? t : (t - c) / (1 + t * c), z = u * u;
        double w = z * z, series = z * (-1 / 3.0 + z * (1 / 5.0) + w * (-1 / 7.0 + z * (1 / 9.0)) + w * w * (-1 / 11.0 + z * (1 / 13.0) + w * (-1 / 15.0)));
        if (k == 0) { more = u * series; return u; }
        more = ArcEighthsB[k] + (u + u * series); return ArcEighths[k];
    }

    internal static double Atan2(double y, double x)
    {
        if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
        double up = Math.Abs(y), along = Math.Abs(x), angle;
        if (double.IsInfinity(along)) angle = double.IsInfinity(up) ? HalfPi / 2 : 0;
        else angle = up == 0 ? 0 : along == 0 ? HalfPi : up > along ? Beyond(along / up) : Arc(up / along, out double more) + more;
        if (double.IsNegative(x)) angle = 2 * HalfPi - (angle - 2 * HalfPiB);
        return double.IsNegative(y) ? -angle : angle;
    }
    internal static double Asin(double x) => Math.Abs(x) <= 1 ? x == 0 ? x : Atan2(x, Math.Sqrt((1 - x) * (1 + x))) : double.NaN;
    internal static double Acos(double x) => Math.Abs(x) <= 1 ? Atan2(Math.Sqrt((1 - x) * (1 + x)), x) : double.NaN;
}
