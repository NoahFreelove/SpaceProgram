using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.Campaigns;

public enum ObjectiveState { Waiting, Active, Done, Failed }

/// <summary>Saved progress of one objective.</summary>
public sealed record ObjectiveProgress
{
    public bool Done { get; set; }
    /// <summary>Accumulated seconds or occurrences, for objectives that count.</summary>
    public double Amount { get; set; }
}

/// <summary>
/// One node of a mission's compiled objective tree. Achievements latch: once
/// true they stay true. Limits (cost, stages, crew aboard...) never latch and must
/// hold at the moment everything else is finished.
/// </summary>
public abstract class Objective
{
    /// <summary>Author's own wording, if any.</summary>
    public string? Label { get; internal set; }
    internal int Slot { get; set; }
    public virtual IReadOnlyList<Objective> Children => [];
    public virtual bool Latches => true;
    /// <summary>False for objectives that need memory and so cannot sit inside hold/together/not.</summary>
    internal virtual bool Instant => true;
    public string Text => Label ?? Describe();
    protected abstract string Describe();
    /// <summary>Whether the condition is true right now, ignoring history.</summary>
    internal abstract bool Holds(FlightFacts f);
    /// <summary>True when this flight can no longer satisfy a limit.</summary>
    internal virtual bool Hopeless(FlightFacts f, ObjectiveProgress p) => false;
    /// <summary>Fraction complete and a short reading for the HUD.</summary>
    internal virtual (double Fraction, string Reading) Gauge(FlightFacts f, ObjectiveProgress p) => (p.Done ? 1 : 0, "");
    internal virtual IEnumerable<string> Bodies => Children.SelectMany(c => c.Bodies);

    internal virtual bool Update(FlightFacts f, ObjectiveProgress[] slots)
    {
        var p = slots[Slot];
        if (p.Done && Latches) return true;
        return p.Done = Holds(f);
    }
    internal IEnumerable<Objective> Tree() => Children.SelectMany(c => c.Tree()).Prepend(this);

    protected static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    protected static string Lower(string s) => s.Length > 1 && char.IsUpper(s[1]) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}

/// <summary>An inclusive range with either end open.</summary>
public readonly record struct Bounds(double? Min, double? Max)
{
    public bool IsOpen => Min is null && Max is null;
    public bool Contains(double v) => (Min is null || v >= Min) && (Max is null || v <= Max);
    internal string Say(Func<double, string> unit) => (Min, Max) switch
    {
        ({ } a, { } b) => a == b ? $"at {unit(a)}" : $"between {unit(a)} and {unit(b)}", ({ } a, null) => $"above {unit(a)}", (null, { } b) => $"below {unit(b)}", _ => "",
    };
    internal double Fraction(double v) => Contains(v) ? 1 : Min is { } a && v < a && a > 0 ? Math.Clamp(v / a, 0, 1) : 0;
}

/// <summary>A number from the telemetry that data can refer to.</summary>
internal sealed record Measure(string Name, Func<FlightFacts, double> Read, Func<double, string> Unit)
{
    internal static readonly IReadOnlyDictionary<string, Measure> All = new Measure[]
    {
        new("altitude", f => f.Telemetry.AltitudeDatum, Units.Distance), new("terrainAltitude", f => f.Telemetry.AltitudeTerrain, Units.Distance),
        new("surfaceSpeed", f => f.Telemetry.SurfaceSpeed, Units.Speed), new("orbitalSpeed", f => f.Telemetry.OrbitalSpeed, Units.Speed),
        new("verticalSpeed", f => f.Telemetry.VerticalSpeed, Units.Speed), new("horizontalSpeed", f => f.Telemetry.HorizontalSpeed, Units.Speed),
        new("mach", f => f.Telemetry.Mach, v => "Mach " + Units.Count(v)), new("gForce", f => f.Telemetry.GForce, v => Units.Count(v) + " g"),
        new("pressure", f => f.Telemetry.PressureAtm, v => Units.Count(v) + " atm"), new("dynamicPressure", f => f.Telemetry.DynamicPressure, v => Units.Count(v / 1000) + " kPa"),
        new("heat", f => f.Telemetry.HeatFlux, Units.Count), new("mass", f => f.Telemetry.MassKg, Units.Mass),
        new("throttle", f => f.Telemetry.Throttle, v => Units.Count(v * 100) + "%"), new("thrust", f => f.Telemetry.ThrustNewtons, v => Units.Count(v / 1000) + " kN"),
        new("fuel", f => f.Telemetry.FuelCapacityKg > 0 ? f.Telemetry.FuelKg / f.Telemetry.FuelCapacityKg : 0, v => Units.Count(v * 100) + "%"),
        new("deltaV", f => f.Telemetry.TotalDeltaV, Units.Speed), new("pitch", f => f.Telemetry.PitchDegrees, Units.Degrees),
        new("latitude", f => f.Telemetry.LatitudeDegrees, Units.Degrees), new("longitude", f => f.Telemetry.LongitudeDegrees, Units.Degrees),
        new("missionTime", f => f.MissionSeconds, Units.Duration), new("downrange", f => f.DistanceFromHome, Units.Distance),
    }.ToDictionary(m => m.Name, StringComparer.Ordinal);
}

/// <summary>Any telemetry number inside a range. <c>altitude</c>, <c>speed</c> and <c>mach</c> are shorthands.</summary>
/// <param name="home">The world everybody means when they name none.</param>
internal sealed class MeasureObjective(Measure measure, Bounds range, string? body, bool limit, string home) : Objective
{
    public override bool Latches => !limit;
    internal override IEnumerable<string> Bodies => body is null ? [] : [body];
    internal override bool Holds(FlightFacts f) => (body is null || Same(body, f.Body.Name)) && range.Contains(measure.Read(f));
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p) =>
        p.Done && Latches ? (1, "") : (body is null || Same(body, f.Body.Name) ? range.Fraction(measure.Read(f)) : 0, measure.Unit(measure.Read(f)));
    protected override string Describe()
    {
        string where = body is null || Same(body, home) ? "" : $" at {body}";
        return measure.Name switch
        {
            "altitude" when range is { Min: { } a, Max: null } => $"Climb above {Units.Distance(a)}{where}",
            "altitude" when range is { Min: null, Max: { } b } => $"Get below {Units.Distance(b)}{where}",
            "mach" when range is { Min: { } m, Max: null } => $"Reach Mach {Units.Count(m)}{where}",
            "surfaceSpeed" or "orbitalSpeed" when range is { Min: { } a, Max: null } => $"Reach {Units.Speed(a)}{(measure.Name == "orbitalSpeed" ? " orbital" : "")}{where}",
            "gForce" when range is { Min: null, Max: { } b } => $"Stay under {Units.Count(b)} g",
            "downrange" when range is { Min: { } a, Max: null } => $"Travel {Units.Distance(a)} from the launch site",
            _ => $"Keep {Words(measure.Name)} {range.Say(measure.Unit)}{where}",
        };
    }
    private static string Words(string name) => string.Concat(name.Select(c => char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));
}

/// <summary>A closed orbit that clears the air and the ground, within bounds.</summary>
internal sealed class OrbitObjective(string? body, Bounds periapsis, Bounds apoapsis, Bounds inclination, Bounds eccentricity, Bounds period) : Objective
{
    internal override IEnumerable<string> Bodies => body is null ? [] : [body];
    internal override bool Holds(FlightFacts f) => (body is null || Same(body, f.Body.Name)) && f.InOrbit && f.Telemetry.Orbit is { } o
        && periapsis.Contains(o.PeriapsisAltitude) && apoapsis.Contains(o.ApoapsisAltitude) && inclination.Contains(o.InclinationRadians * 180 / Math.PI)
        && eccentricity.Contains(o.Eccentricity) && period.Contains(o.PeriodSeconds);
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p)
    {
        if (p.Done) return (1, "");
        if (f.Telemetry.Orbit is not { } o || body is not null && !Same(body, f.Body.Name)) return (0, "");
        double floor = Math.Max(f.AtmosphereTop, periapsis.Min ?? 0);
        return (o.PeriapsisAltitude > 0 && floor > 0 ? Math.Clamp(o.PeriapsisAltitude / floor, 0, .99) : 0,
            $"{Units.Distance(o.PeriapsisAltitude)} x {(double.IsFinite(o.ApoapsisAltitude) ? Units.Distance(o.ApoapsisAltitude) : "escape")}");
    }
    protected override string Describe()
    {
        var parts = new List<string>();
        void Add(string name, Bounds b, Func<double, string> unit) { if (!b.IsOpen) parts.Add($"{name} {b.Say(unit)}"); }
        Add("periapsis", periapsis, Units.Distance); Add("apoapsis", apoapsis, Units.Distance); Add("inclination", inclination, Units.Degrees);
        Add("eccentricity", eccentricity, Units.Count); Add("period", period, Units.Duration);
        return $"Orbit {body ?? "any body"}{(parts.Count > 0 ? ": " + string.Join(", ", parts) : "")}";
    }
}

/// <summary>Being inside a body's sphere of influence, or merely close to it: a small moon has hold of things for a few kilometres only.</summary>
internal sealed class ReachBodyObjective(string body, double? within) : Objective
{
    internal override IEnumerable<string> Bodies => [body];
    // At high warp the closest pass can fall between two ticks, so a flyby whose
    // periapsis is already behind us counts as well.
    internal override bool Holds(FlightFacts f) => Same(body, f.Body.Name) ? within is not { } w || f.Telemetry.AltitudeDatum <= w
        || f.Telemetry.Orbit is { Eccentricity: >= 1, TimeToPeriapsis: < 0 } o && o.PeriapsisAltitude <= w : Away(f) <= within;
    /// <summary>Distance to a body that is not the one the craft circles, when it is near enough to matter.</summary>
    private double? Away(FlightFacts f) => within is not null && f.Circles(body) ? f.Separation(body)?.Distance : null;
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p) => p.Done ? (1, "")
        : within is { } w && (Same(body, f.Body.Name) ? f.Telemetry.AltitudeDatum : Away(f)) is { } far ? (Math.Clamp(w / Math.Max(w, far), 0, .99), Units.Distance(far)) : (0, "");
    protected override string Describe() => within is { } w ? $"Pass within {Units.Distance(w)} of {body}" : $"Reach {body}";
}

/// <summary>Leaving a body for good: an open orbit, or already being elsewhere.</summary>
internal sealed class EscapeObjective(string body) : Objective
{
    internal override IEnumerable<string> Bodies => [body];
    internal override bool Holds(FlightFacts f) => f.HasFlown && f.Telemetry.Orbit is { Eccentricity: >= 1 } && Same(body, f.Body.Name) || f.HasLeft(body);
    protected override string Describe() => $"Escape {body}";
}

/// <summary>A patch of ground: a launch site, coordinates, or any crater.</summary>
internal sealed record Place(string Name, double Latitude, double Longitude, double Radius, bool Crater);

/// <summary>Standing on the ground in one piece after having flown.</summary>
internal sealed class LandObjective(string? body, bool home, double? maxSpeed, bool undamaged, Place? place) : Objective
{
    internal override IEnumerable<string> Bodies => body is null ? [] : [body];
    internal override bool Holds(FlightFacts f) => f.HasFlown && f.Telemetry.Mode == VesselMode.Landed && f.Telemetry.Condition != HullCondition.Destroyed
        && (!undamaged || f.Telemetry.Condition == HullCondition.Intact) && Same(home ? f.HomeBody : body ?? f.Body.Name, f.Body.Name)
        && (maxSpeed is not { } s || f.TouchdownSpeed <= s) && (place is null || DistanceTo(f, place) <= place.Radius);
    private static double DistanceTo(FlightFacts f, Place p) => p.Crater ? f.NearestCrater() : f.SurfaceDistance(p.Latitude, p.Longitude);
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p)
    {
        if (p.Done || place is null || !f.HasFlown || !Same(home ? f.HomeBody : body, f.Body.Name)) return (p.Done ? 1 : 0, "");
        double d = DistanceTo(f, place); return (0, d < double.MaxValue ? Units.Distance(d) + " to go" : "");
    }
    protected override string Describe() => (home ? "Come home" : $"Land on {body ?? "any body"}")
        + (place is { } p ? p.Crater ? $" within {Units.Distance(p.Radius)} of a crater" : $" within {Units.Distance(p.Radius)} of {p.Name}" : "")
        + (maxSpeed is { } s ? $", touching down at {Units.Speed(s)} or less" : home ? " in one piece" : "") + (undamaged ? ", undamaged" : "");
}

/// <summary>Arriving hard, on purpose.</summary>
internal sealed class ImpactObjective(string body, Bounds speed) : Objective
{
    internal override IEnumerable<string> Bodies => [body];
    internal override bool Holds(FlightFacts f) => f.HasFlown && f.Signals.Any(s => s.Name is "touchdown" or "splashdown" && Same(body, s.Body) && speed.Contains(s.Magnitude));
    protected override string Describe() => $"Hit {body}{(speed.IsOpen ? "" : " " + speed.Say(Units.Speed))}";
}

/// <summary>People aboard, by number and optionally by trade. Zero maximum means uncrewed.</summary>
internal sealed class CrewObjective(Bounds count, CrewRole? role) : Objective
{
    public override bool Latches => false;
    internal override bool Holds(FlightFacts f) => count.Contains(f.CrewCount(role));
    internal override bool Hopeless(FlightFacts f, ObjectiveProgress p) => !Holds(f);
    protected override string Describe()
    {
        string who = role is { } r ? Lower(r.ToString()) : "crew";
        return count switch { { Max: 0 } => role is null ? "Fly with nobody aboard" : $"Fly without a {who}", { Min: { } a, Max: null } => role is null ? a == 1 ? "Carry a crew" : $"Carry a crew of at least {a:0}" : a == 1 ? $"Carry a {who}" : $"Carry at least {a:0} {who}s", _ => $"Carry {who} numbering {count.Say(Units.Count)}" };
    }
}

/// <summary>Seats nobody is sitting in: room for somebody who is to be fetched.</summary>
internal sealed class SeatsObjective(Bounds free) : Objective
{
    public override bool Latches => false;
    internal override bool Holds(FlightFacts f) => free.Contains(f.FreeSeats);
    internal override bool Hopeless(FlightFacts f, ObjectiveProgress p) => !Holds(f);
    protected override string Describe() => free switch
    { { Min: { } a, Max: null } => a == 1 ? "Keep a seat empty" : $"Keep at least {a:0} seats empty", { Max: 0 } => "Fly with every seat taken", _ => $"Keep empty seats {free.Say(Units.Count)}" };
}

/// <summary>Hardware still attached to the active craft.</summary>
internal sealed class CarryObjective(PartSelector part, double count, string name) : Objective
{
    public override bool Latches => false;
    internal override bool Holds(FlightFacts f) => f.PartCount(part) >= count;
    internal override bool Hopeless(FlightFacts f, ObjectiveProgress p) => !Holds(f);
    internal PartSelector Part => part;
    protected override string Describe() => count > 1 ? $"Carry {count:0} of: {name}" : $"Carry {name}";
}

/// <summary>What the craft was allowed to be when it left the ground.</summary>
internal sealed class LimitObjective(double? cost, double? mass, double? stages, double? parts, double? seconds, string currency) : Objective
{
    public override bool Latches => false;
    internal override bool Holds(FlightFacts f) => !(f.LaunchCost > cost) && !(f.LaunchMassKg > mass) && !(f.LaunchStages > stages) && !(f.LaunchParts > parts) && !(f.MissionSeconds > seconds);
    internal override bool Hopeless(FlightFacts f, ObjectiveProgress p) => !Holds(f);
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p) => (Holds(f) ? 1 : 0, seconds is { } s ? Units.Duration(Math.Max(0, s - f.MissionSeconds)) + " left" : "");
    protected override string Describe()
    {
        var parts_ = new List<string>();
        if (cost is { } c) parts_.Add($"cost at most {Units.Count(c)} {currency}");
        if (mass is { } m) parts_.Add($"weigh at most {Units.Mass(m)} at launch");
        if (stages is { } s) parts_.Add(s <= 1 ? "use a single stage" : $"use at most {s:0} stages");
        if (parts is { } n) parts_.Add($"use at most {n:0} parts");
        if (seconds is { } t) parts_.Add($"finish within {Units.Duration(t)} of launch");
        string all = string.Join(", ", parts_); return char.ToUpperInvariant(all[0]) + all[1..];
    }
}

/// <summary>Distance and closing speed to another craft, dropped hardware or a body.</summary>
internal sealed class ProximityObjective(string to, Bounds distance, double? maxSpeed) : Objective
{
    internal override bool Holds(FlightFacts f) => f.Separation(to) is { } s && distance.Contains(s.Distance) && !(s.Speed > maxSpeed);
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p) => p.Done ? (1, "") : f.Separation(to) is { } s
        ? (distance.Contains(s.Distance) ? .99 : distance.Max is { } m ? Math.Clamp(m / s.Distance, 0, .99) : 0, $"{Units.Distance(s.Distance)}, {Units.Speed(s.Speed)}") : (0, "");
    internal string To => to;
    protected override string Describe()
    {
        string what = to switch { "debris" => "a spent stage", "vessel" => "another craft", "target" => "the target", _ => to };
        string slow = maxSpeed is { } v ? $" at under {Units.Speed(v)} relative" : "";
        return distance switch { { Min: { } a, Max: null } => $"Get more than {Units.Distance(a)} from {what}{slow}", { Min: null, Max: { } b } => $"Come within {Units.Distance(b)} of {what}{slow}", _ => $"Hold {distance.Say(Units.Distance)} from {what}{slow}" };
    }
}

/// <summary>An experiment run during this flight.</summary>
internal sealed class ScienceObjective(string? experiment, string name, string? body, string? situation, string? biome, bool recovered) : Objective
{
    internal string? Experiment => experiment; internal string? Situation => situation;
    internal override IEnumerable<string> Bodies => body is null ? [] : [body];
    internal override bool Holds(FlightFacts f) => (!recovered || f.IsHome) && f.Data.Any(Accepts);
    /// <summary>Whether this reading is one of those asked for, wherever it is now.</summary>
    internal bool Accepts(ScienceData d) => (experiment is null || d.Experiment == experiment) && (body is null || Same(body, d.Body))
        && (situation is null || d.Situation == situation) && (biome is null || Same(biome, d.Biome) || Same(biome, d.Region));
    protected override string Describe() => (recovered ? $"Bring home {name}" : $"Collect {name}") + (situation is null ? "" : " " + Situations.Phrase(situation, body ?? "any body"))
        + (situation is null && body is not null ? $" at {body}" : "") + (biome is null ? "" : $" ({biome})");
}

/// <summary>Being there when the universe does something: any authored event, a new crater,
/// a body breaking up, or the end of the whole event set. There is only one universe, so a named
/// event that has already happened counts as seen; inside <c>together</c>, or at a named body,
/// it has to be watched as it happens.</summary>
internal sealed class WitnessObjective(string? @event, string? eventSet, string what, string? body) : Objective
{
    internal string? EventSet => eventSet; internal string? Event => @event;
    private readonly string _signal = what switch { "impact" => "impact", "breakup" => "bodyLost", "all" => "eventsOver", _ => "worldEvent" };
    internal override IEnumerable<string> Bodies => body is null ? [] : [body];
    internal override bool Holds(FlightFacts f) => (body is null || Same(body, f.Body.Name)) && (eventSet is null || f.Running(eventSet))
        && f.Signals.Any(s => s.Name == _signal && (what != "all" || eventSet is null || s.Subject == eventSet) && (@event is null || s.Subject == @event));
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots) =>
        base.Update(f, slots) || body is null && (@event is not null ? f.Seen(@event) : what == "all" && eventSet is not null && f.Over(eventSet)) && (slots[Slot].Done = true);
    protected override string Describe() => $"Be {(body is null ? "in flight" : "at " + body)} " + what switch { "impact" => "when something hits", "breakup" => "when it breaks", _ => "when it happens" };
}

/// <summary>Any flight event by name, a number of times.</summary>
internal sealed class EventObjective(string name, double count, Bounds magnitude, string? body) : Objective
{
    internal override bool Instant => count <= 1;
    internal override IEnumerable<string> Bodies => body is null ? [] : [body];
    private int Matches(FlightFacts f) => f.Signals.Count(s => s.Name == name && magnitude.Contains(s.Magnitude) && (body is null || Same(body, s.Body)));
    internal override bool Holds(FlightFacts f) => Matches(f) > 0;
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots)
    { var p = slots[Slot]; if (!p.Done) { p.Amount += Matches(f); p.Done = p.Amount >= count; } return p.Done; }
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p) => (p.Done ? 1 : p.Amount / count, count > 1 && !p.Done ? $"{p.Amount:0} of {count:0}" : "");
    protected override string Describe() => (count > 1 ? $"{count:0} times: " : "") + name switch
    { "stageSeparated" => "Separate a stage", "parachuteDeployed" => "Open a parachute", "reentry" => "Fall back into the air", "maneuverComplete" => "Complete a planned burn", "gearDeployed" => "Put the gear down",
      "docked" => "Dock with another craft", "undocked" => "Let go of a docked craft", "storesMoved" => "Pump something from one craft to another", "strayPassed" => body is null ? "Pass close by a stray" : $"Pass close by {("aeiou".Contains(char.ToLowerInvariant(body[0])) ? "an" : "a")} {char.ToLowerInvariant(body[0])}{body[1..]}", _ => $"Event: {name}" };
}

/// <summary>A story flag having a value.</summary>
internal sealed class FlagObjective(string name, string value) : Objective
{
    internal string Name => name;
    public override bool Latches => false;
    internal override bool Holds(FlightFacts f) => f.Flag(name) == value;
    protected override string Describe() => $"{name}: {value}";
}

internal sealed class AllObjective(Objective[] children) : Objective
{
    public override IReadOnlyList<Objective> Children => children;
    internal override bool Instant => children.All(c => c.Instant);
    internal override bool Holds(FlightFacts f) => children.All(c => c.Holds(f));
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots)
    {
        var p = slots[Slot]; if (p.Done) return true;
        bool all = true; foreach (var c in children) all &= c.Update(f, slots); return p.Done = all;
    }
    protected override string Describe() => "All of these";
}

internal sealed class AnyObjective(Objective[] children) : Objective
{
    public override IReadOnlyList<Objective> Children => children;
    internal override bool Instant => children.All(c => c.Instant);
    internal override bool Holds(FlightFacts f) => children.Any(c => c.Holds(f));
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots)
    {
        var p = slots[Slot]; if (p.Done) return true;
        bool any = false; foreach (var c in children) any |= c.Update(f, slots); return p.Done = any;
    }
    protected override string Describe() => "Any one of these";
}

/// <summary>Each step only starts counting when the one before it is done.</summary>
internal sealed class SequenceObjective(Objective[] children) : Objective
{
    public override IReadOnlyList<Objective> Children => children;
    internal override bool Instant => false;
    internal override bool Holds(FlightFacts f) => false;
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots)
    {
        var p = slots[Slot]; if (p.Done) return true;
        foreach (var c in children) if (!c.Update(f, slots)) return false;
        return p.Done = true;
    }
    protected override string Describe() => "In order";
}

/// <summary>Several things true at one instant.</summary>
internal sealed class TogetherObjective(Objective[] children) : Objective
{
    internal IReadOnlyList<Objective> Parts => children;
    internal override IEnumerable<string> Bodies => children.SelectMany(c => c.Bodies);
    internal override bool Holds(FlightFacts f) => children.All(c => c.Holds(f));
    protected override string Describe() => string.Join(", and at the same moment ", children.Select((c, i) => i == 0 ? c.Text : Lower(c.Text)));
}

/// <summary>A condition kept up without a break.</summary>
internal sealed class HoldObjective(double seconds, Objective condition) : Objective
{
    internal Objective Condition => condition;
    internal override IEnumerable<string> Bodies => condition.Bodies;
    internal override bool Instant => false;
    internal override bool Holds(FlightFacts f) => condition.Holds(f);
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots)
    {
        var p = slots[Slot]; if (p.Done) return true;
        // Counting starts on the tick after the condition first holds, so one long
        // warp step cannot satisfy a hold the craft only just entered.
        p.Amount = !condition.Holds(f) ? 0 : p.Amount == 0 ? double.Epsilon : p.Amount + f.DeltaSeconds;
        return p.Done = p.Amount >= seconds;
    }
    internal override (double, string) Gauge(FlightFacts f, ObjectiveProgress p) =>
        p.Done ? (1, "") : (Math.Clamp(p.Amount / seconds, 0, .99), p.Amount > 0 ? Units.Duration(seconds - p.Amount) + " left" : condition.Gauge(f, p).Reading);
    protected override string Describe() => $"{condition.Text}, for {Units.Duration(seconds)}";
}

/// <summary>Something that must not happen at any point of the attempt.</summary>
internal sealed class NeverObjective(Objective condition) : Objective
{
    internal Objective Condition => condition;
    public override bool Latches => false;
    internal override bool Instant => false;
    internal override IEnumerable<string> Bodies => condition.Bodies;
    internal override bool Holds(FlightFacts f) => !condition.Holds(f);
    internal override bool Hopeless(FlightFacts f, ObjectiveProgress p) => p.Amount > 0;
    internal override bool Update(FlightFacts f, ObjectiveProgress[] slots)
    { var p = slots[Slot]; if (condition.Holds(f)) p.Amount = 1; return p.Done = p.Amount == 0; }
    protected override string Describe() => "Never: " + Lower(condition.Text);
}

/// <summary>True while something is not, right now.</summary>
internal sealed class NotObjective(Objective condition) : Objective
{
    internal Objective Condition => condition;
    public override bool Latches => false;
    internal override IEnumerable<string> Bodies => condition.Bodies;
    internal override bool Holds(FlightFacts f) => !condition.Holds(f);
    protected override string Describe() => "Not: " + Lower(condition.Text);
}
