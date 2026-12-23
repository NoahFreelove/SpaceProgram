using System;
using System.Globalization;

namespace Game.Client.Ui;

/// <summary>Numbers as a pilot reads them: enough digits to act on, never more.</summary>
internal static class Format
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private const string Minus = "−";
    /// <summary>What rounds to nothing has no sign.</summary>
    private static string Signed(double value, string digits) => value < 0 && digits.AsSpan().ContainsAnyInRange('1', '9') ? Minus + digits : digits;

    /// <summary>Metres below 10 km, kilometres up to ten million, then millions of kilometres (Gm).</summary>
    internal static string Distance(double metres) { var (number, unit) = Split(metres, 9999.5); return unit.Length == 0 ? number : $"{number} {unit}"; }

    /// <summary>Number and unit apart. The altimeter keeps metres up to 100 km so its last digits show motion.</summary>
    internal static (string Number, string Unit) Split(double metres, double metresBelow = 99999.5)
    {
        if (!double.IsFinite(metres)) return ("—", "");
        double size = Math.Abs(metres); if (size < metresBelow) return (Signed(metres, size.ToString(size < 99.95 ? "0.0" : "N0", Culture)), "m");
        var (value, unit) = size < 1e10 ? (size / 1e3, "km") : (size / 1e9, "Gm"); return (Signed(metres, value.ToString(value < 999.95 ? "0.0" : "N0", Culture)), unit);
    }
    internal static string Speed(double metresPerSecond) => Signed(metresPerSecond, Math.Abs(metresPerSecond).ToString(Math.Abs(metresPerSecond) < 9999.5 ? "N1" : "N0", Culture));
    internal static string SignedSpeed(double metresPerSecond) => Math.Abs(metresPerSecond) < .05 ? "0.0" : (metresPerSecond < 0 ? Minus : "+") + Math.Abs(metresPerSecond).ToString("N1", Culture);
    internal static string Mass(double kilograms) => kilograms < 9999.5 ? kilograms.ToString("N0", Culture) + " kg" : (kilograms / 1000).ToString("N1", Culture) + " t";
    internal static string DeltaV(double metresPerSecond) => metresPerSecond.ToString(metresPerSecond < 99.95 ? "0.0" : "N0", Culture) + " m/s";
    internal static string Degrees(double radians) => Signed(radians, (Math.Abs(radians) * 180 / Math.PI).ToString("0.0", Culture)) + "°";
    internal static string Warp(long factor) => factor < 1000 ? factor.ToString(Culture) + "×" : factor < 1000000 ? (factor / 1000).ToString(Culture) + "k×" : (factor / 1000000).ToString(Culture) + "M×";
    internal static string Fixed(double value, int digits) => Signed(value, Math.Abs(value).ToString("F" + digits, Culture));
}
