using System;
using System.Globalization;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>Years, days and hours as the home world counts them: Terra turns once in six hours.</summary>
public sealed record Calendar(double DaySeconds, double DaysPerYear)
{
    public static Calendar For(StarSystem system, WorldDefinition world)
    {
        // A world that has been struck turns faster or slower, or is gone. The dates go on as they were.
        string name = world.Site().Body; CelestialBody? home = null; foreach (var b in system.Bodies) if (b.Name == name) home = b; if (home is null || home.Remade) home = world.Build()[name]; double day = Math.Abs(home.Rotation?.SiderealPeriodSeconds ?? 21600);   // negative where the sun rises in the west
        return new(day, home.Orbit is { IsHyperbolic: false } orbit ? Math.Max(1, Math.Floor(orbit.Period / day)) : 426);
    }

    public (long Years, long Days, int Hours, int Minutes, int Seconds) Split(double seconds)
    {
        double whole = Math.Floor(Math.Abs(seconds)); long days = (long)(whole / DaySeconds); int rest = (int)(whole - days * DaySeconds);
        return (days / (long)DaysPerYear, days % (long)DaysPerYear, rest / 3600, rest / 60 % 60, rest % 60);
    }

    /// <summary>Fixed-width mission clock, e.g. <c>T+ 0y 012d 03:45:10</c>.</summary>
    public string Elapsed(double seconds)
    {
        var t = Split(seconds);
        return string.Create(CultureInfo.InvariantCulture,
            $"T{(seconds < 0 ? '−' : '+')} {t.Years}y {t.Days:000}d {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}");
    }

    /// <summary>The same without the years and days that have not gone by yet, e.g. <c>T+ 00:03:45</c>.</summary>
    public string Running(double seconds)
    {
        var t = Split(seconds); string days = t.Years > 0 ? $"{t.Years}y {t.Days:000}d " : t.Days > 0 ? $"{t.Days}d " : "";
        return string.Create(CultureInfo.InvariantCulture, $"T{(seconds < 0 ? '−' : '+')} {days}{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}");
    }

    /// <summary>Compact mission time for lists, e.g. <c>3:45</c>, <c>2:03:45</c> or <c>12d 03:45</c>.</summary>
    public string Clock(double seconds)
    {
        var t = Split(seconds); long days = t.Years * (long)DaysPerYear + t.Days; var c = CultureInfo.InvariantCulture;
        return days > 0 ? string.Create(c, $"{days}d {t.Hours:00}:{t.Minutes:00}") : t.Hours > 0
            ? string.Create(c, $"{t.Hours}:{t.Minutes:00}:{t.Seconds:00}") : string.Create(c, $"{t.Minutes}:{t.Seconds:00}");
    }

    /// <summary>Universal date; the first day of the first year is Y1 D1.</summary>
    public string Date(double seconds)
    { var t = Split(seconds); return string.Create(CultureInfo.InvariantCulture, $"Year {t.Years + 1}, day {t.Days + 1}, {t.Hours}:{t.Minutes:00}"); }

    /// <summary>The day alone, e.g. <c>year 2, day 41</c>.</summary>
    public string Day(double seconds) { var t = Split(seconds); return string.Create(CultureInfo.InvariantCulture, $"year {t.Years + 1}, day {t.Days + 1}"); }

    /// <summary>Shortest useful duration, e.g. <c>4m 05s</c> or <c>3d 2h</c>.</summary>
    public string Duration(double seconds)
    {
        if (!double.IsFinite(seconds)) return "—";
        var t = Split(seconds); string sign = seconds < 0 && Math.Abs(seconds) >= 1 ? "−" : "";
        return sign + (t.Years > 0 ? $"{t.Years}y {t.Days}d" : t.Days > 0 ? $"{t.Days}d {t.Hours}h" : t.Hours > 0 ? $"{t.Hours}h {t.Minutes:00}m"
            : t.Minutes > 0 ? $"{t.Minutes}m {t.Seconds:00}s" : $"{t.Seconds}s");
    }
}
