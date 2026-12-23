using System;
using System.Globalization;

namespace Game.Core.Campaigns;

/// <summary>Numbers as people read them.</summary>
public static class Units
{
    /// <summary>One turn of Terra. Every authored "days" value uses it.</summary>
    public const double DaySeconds = 21600;

    /// <summary>With a real minus sign, and none in front of nothing.</summary>
    private static string N(FormattableString s)
    { string text = s.ToString(CultureInfo.InvariantCulture); return !text.StartsWith('-') ? text : text.AsSpan().IndexOfAnyInRange('1', '9') < 0 ? text[1..] : "−" + text[1..]; }

    public static string Distance(double metres)
    {
        double a = Math.Abs(metres);
        return a < 10000 ? N($"{metres:#,0} m") : a < 1e9 ? N($"{metres / 1000:#,0.#} km") : N($"{metres / 1e9:#,0.#} million km");
    }
    public static string Speed(double metresPerSecond) => Math.Abs(metresPerSecond) < 100 ? N($"{metresPerSecond:0.#} m/s") : N($"{metresPerSecond:#,0} m/s");
    public static string Mass(double kilograms) => kilograms < 1000 ? N($"{kilograms:0} kg") : N($"{kilograms / 1000:#,0.#} t");
    public static string Degrees(double degrees) => N($"{degrees:0.#} degrees");
    public static string Count(double value) => N($"{value:#,0.##}");

    public static string Duration(double seconds) => seconds switch
    {
        < 90 => N($"{seconds:0} seconds"), < 5400 => N($"{seconds / 60:0.#} minutes"), < 4 * DaySeconds => N($"{seconds / 3600:0.#} hours"), _ => N($"{seconds / DaySeconds:#,0.#} days"),
    };
}
