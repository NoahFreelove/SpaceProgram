using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>How a flight stands when somebody asks.</summary>
public enum FlightEnding { UnderWay, Landed, Splashed, Recovered, Lost }

/// <summary>A finished (or paused) flight in a form a person can read.</summary>
/// <param name="Title">One line: what became of it.</param>
/// <param name="Where">Where that was; may be empty.</param>
/// <param name="Cause">For a lost or damaged craft, what most likely went wrong; otherwise null.</param>
/// <param name="Advice">What to try next time, or null.</param>
public sealed record FlightSummary(string VesselName, FlightEnding Ending, HullCondition Condition, string Title, string Where, string? Cause, string? Advice,
    double MissionSeconds, FlightStats Stats, IReadOnlyList<FlightLogLine> Log)
{
    /// <summary>The world the flight began on, when that was not home.</summary>
    public string? From { get; init; }

    /// <param name="recovered">True when the ground crew has just collected the craft.</param>
    public static FlightSummary Of(FlightSession flight, bool recovered = false)
    {
        var t = flight.Telemetry; string name = flight.Active.VesselName; bool lost = t.Condition == HullCondition.Destroyed;
        var ending = lost ? FlightEnding.Lost : recovered ? FlightEnding.Recovered : t.Situation switch
        { FlightSituation.Landed => FlightEnding.Landed, FlightSituation.Splashed => FlightEnding.Splashed, _ => FlightEnding.UnderWay };
        var (cause, advice) = lost || t.Condition == HullCondition.Damaged ? Explain(flight.History) : (null, null);
        return new(name, ending, t.Condition, TitleOf(ending, name, t.BodyName), Place(t, flight.Origin == flight.Home ? null : flight.Origin.Name), cause, advice, flight.MissionSeconds, flight.History.Stats,
            flight.History.Log) { From = flight.Origin == flight.Home ? null : flight.Origin.Name };
    }

    private static string TitleOf(FlightEnding ending, string name, string body) => ending switch
    {
        FlightEnding.Lost => $"{name} was lost", FlightEnding.Recovered => $"{name} is back in the shed", FlightEnding.Landed => $"Landed on {body}",
        FlightEnding.Splashed => $"Splashed down on {body}", _ => $"{name}, so far",
    };

    private static string Place(FlightTelemetry t, string? from)
    {
        if (t.Situation == FlightSituation.Prelaunch) return from is not null ? $"On a launch pad, {from}" : "On the launch pad";
        string at = $"{Math.Abs(t.LatitudeDegrees):0.0}° {(t.LatitudeDegrees < 0 ? 'S' : 'N')}, {Math.Abs(t.LongitudeDegrees):0.0}° {(t.LongitudeDegrees < 0 ? 'W' : 'E')}";
        return t.Mode == VesselMode.Landed ? $"{t.BodyName}, {at}" : $"{Height(t.AltitudeDatum)} above {t.BodyName}";
    }

    private static string Height(double metres) => metres < 10000 ? $"{metres:N0} m" : $"{metres / 1000:N0} km";

    // ---- what went wrong ------------------------------------------------

    /// <summary>Reads the log backwards the way an investigator would: the first failure is the cause, the last one only the ending.</summary>
    internal static (string? Cause, string? Advice) Explain(FlightHistory history)
    {
        if (history.RootCause is not { } t) return (null, null);
        string end = history.Troubles.LastOrDefault(x => x.Kind == FlightEventKind.Destroyed) is { Impact: true }
        crash && !ReferenceEquals(crash, t) ? $" What was left hit the ground at {crash.Speed:N0} m/s." : "";
        if (t.Kind == FlightEventKind.Blast) return ($"{t.Message}.", "Be far away when it falls, or behind a hill, or off the ground and well up.");
        var (cause, advice) = t.Kind == FlightEventKind.StructuralFailure || t is { Kind: FlightEventKind.Destroyed, Impact: false } && !Burned(t) ? Broke(t)
            : t.Impact ? Hit(t, history) : Burned(t) ? Burnt(t) : Other(t);
        return (cause + end, advice);
    }
    private static bool Burned(FlightTrouble t) => t.HeatLoad > .8;

    private static (string, string) Broke(FlightTrouble t)
    {
        if (t.Message.StartsWith(FlightSession.SpunApart, StringComparison.Ordinal)) return SpunOut(t);
        string where = $"{Height(t.Altitude)} up at {t.Speed:N0} m/s";
        if (t.AngleOfAttack < 5 || t.DynamicPressure < 1000)
            return ($"It came apart {where}, under {t.GForce:N0} g. That is more than the joints are for.", "Come in shallower, or brake more gently.");
        string cause =
            $"The nose was {t.AngleOfAttack:0}° away from the airflow, {where}, with {t.DynamicPressure / 1000:0} kPa of air pushing on its side. The stack folded.";
        return t.StabilityMargin < 0
            ? (cause, "The lift acted ahead of the centre of mass, so it wanted to fly backwards. Fins at the bottom or weight at the top would cure that.")
            : (cause, "Turn earlier and more gently, and keep the nose near the prograde mark until the air is thin.");
    }

    private static (string, string) SpunOut(FlightTrouble t)
    {
        string turn = t.SpinRate > .1 ? $"It was turning once every {2 * Math.PI / t.SpinRate:0.0} s" : "It was spinning";
        return ($"{turn}, and the ends were flung outwards harder than the joints can hold.",
            t.DynamicPressure > 1000
            ? "The air threw it around because it was not pointing along the airflow. Set SAS to prograde or retrograde before the air gets thick."
            : t.HasControl ? "Leave SAS on and tap the stick instead of holding it. SAS also stops a spin that has started."
            : "Nothing aboard could stop it. Keep power for the controls.");
    }

    private static (string, string) Burnt(FlightTrouble t) => ($"{t.HottestPart} burned through {Height(t.Altitude)} up at {t.Speed:N0} m/s.",
        t.Shielded ? "There was shield left, but it was not in front. Drop everything behind the shield and hold retrograde before the air gets thick."
        : "Come back with a heat shield under the capsule, or slow down more before reaching the thick air.");

    private static (string, string?) Hit(FlightTrouble t, FlightHistory history)
    {
        string hit = $"It hit the ground at {t.Speed:N0} m/s.";
        if (history.Troubles.LastOrDefault(x => x.Kind == FlightEventKind.ChuteTorn) is { } torn)
            return ($"The parachute tore off at {torn.Speed:N0} m/s, {Height(torn.Altitude)} up. {hit}",
            "Wait for the parachute light to turn green before opening it.");
        if (!t.HasControl)
            return ($"The batteries were flat, so nothing answered the controls. {hit}",
                "Carry more battery or a solar panel, and watch the charge.");
        if (t.ChutesPacked > 0) return ($"{hit} The parachute was still packed.", "Open it below the safe speed, a few kilometres up.");
        if (t.Speed < 20) return ($"{hit} That is a little more than the bottom parts can take.", "Legs take 10 m/s. Most other parts take less.");
        if (t.FuelKg < 1e-3) return ($"The tanks were dry. {hit}", "Leave a reserve for the landing, or bring a parachute.");
        if (t.Thrust <= 0) return ($"{hit} The engines were not running.", "Full throttle at the braking mark, nose held on retrograde.");
        return ($"{hit} The engines were burning, but they started too late.", "Start braking when the landing panel says so, not when it looks close.");
    }

    private static (string?, string?) Other(FlightTrouble t) => t.Kind switch
    {
        FlightEventKind.ChuteTorn => ($"The parachute tore off at {t.Speed:N0} m/s.", "Wait for the parachute light to turn green before opening it."),
        FlightEventKind.PowerLost => ("The batteries went flat and the craft stopped answering.", "Carry more battery or a solar panel, and watch the charge."),
        _ => ($"{t.Message}, {Height(t.Altitude)} up at {t.Speed:N0} m/s.", null),
    };
}

/// <summary>Personal bests across flights.</summary>
public enum FlightRecordKind { Altitude, Speed, GForce, Duration, Distance }

/// <summary>Best values so far, by kind. Plain data so that a profile or campaign can store it.</summary>
public sealed class FlightRecords
{
    public Dictionary<FlightRecordKind, double> Best { get; set; } = [];

    /// <summary>What a flight achieved for each kind of record.</summary>
    public static double Value(FlightSummary flight, FlightRecordKind kind) => kind switch
    {
        FlightRecordKind.Altitude => flight.Stats.MaxAltitude, FlightRecordKind.Speed => flight.Stats.MaxSpeed, FlightRecordKind.GForce =>
            flight.Stats.MaxGForce,
        FlightRecordKind.Duration => flight.MissionSeconds, _ => flight.Stats.MaxDistanceHome,
    };

    /// <summary>Enters a flight. Returns the records it broke; the very first flight sets a mark but breaks nothing.</summary>
    public IReadOnlyList<FlightRecordKind> Enter(FlightSummary flight)
    {
        var broken = new List<FlightRecordKind>();
        foreach (var kind in Enum.GetValues<FlightRecordKind>())
        {
            double value = Value(flight, kind); bool known = Best.TryGetValue(kind, out double best); if (!(value > best)) continue;
            Best[kind] = value; if (known && value > best * 1.001) broken.Add(kind);
        }
        return broken;
    }
}
