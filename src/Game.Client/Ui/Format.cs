using System;
using System.Globalization;

namespace Game.Client.Ui;

/// <summary>Numbers as a pilot reads them: enough digits to act on, never more.</summary>
internal static class Format
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private const string Minus = "−";
    private static string Signed(double value, string digits) => value < 0 ? Minus + digits : digits;

    /// <summary>Metres to 100 km, then km, Mm and Gm with four significant figures.</summary>
    internal static string Distance(double metres)
    {
        var (number, unit) = Split(metres); return $"{number} {unit}";
    }
    internal static (string Number, string Unit) Split(double metres)
    {
        if (!double.IsFinite(metres)) return ("—", "");
        double size = Math.Abs(metres);
        if (size < 99999.5) return (Signed(metres, size.ToString(size < 99.95 ? "0.0" : "N0", Culture)), "m");
        var (value, unit) = size < 9999500 ? (size / 1e3, "km") : size < 9999.5e6 ? (size / 1e6, "Mm") : (size / 1e9, "Gm");
        return (Signed(metres, value.ToString(value < 99.995 ? "0.00" : value < 999.95 ? "0.0" : "N0", Culture)), unit);
    }
    internal static string Speed(double metresPerSecond) => Signed(metresPerSecond, Math.Abs(metresPerSecond).ToString(Math.Abs(metresPerSecond) < 9999.5 ? "N1" : "N0", Culture));
    internal static string SignedSpeed(double metresPerSecond) => Math.Abs(metresPerSecond) < .05 ? "0.0" : (metresPerSecond < 0 ? Minus : "+") + Math.Abs(metresPerSecond).ToString("N1", Culture);
    internal static string Mass(double kilograms) => kilograms < 9999.5 ? kilograms.ToString("N0", Culture) + " kg" : (kilograms / 1000).ToString("N1", Culture) + " t";
    internal static string DeltaV(double metresPerSecond) => metresPerSecond.ToString(metresPerSecond < 99.95 ? "0.0" : "N0", Culture) + " m/s";
    internal static string Degrees(double radians) => Signed(radians, (Math.Abs(radians) * 180 / Math.PI).ToString("0.0", Culture)) + "°";
    internal static string Warp(long factor) => factor < 1000 ? factor.ToString(Culture) + "×" : factor < 1000000 ? (factor / 1000).ToString(Culture) + "k×" : (factor / 1000000).ToString(Culture) + "M×";
    internal static string Fixed(double value, int digits) => Signed(value, Math.Abs(value).ToString("F" + digits, Culture));
}
