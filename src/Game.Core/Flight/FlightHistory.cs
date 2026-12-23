using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.Flight;

/// <summary>One line of the flight log.</summary>
/// <param name="Own">Whether it concerns the craft being flown at the time.</param>
public sealed record FlightLogLine(double MissionSeconds, FlightEventKind Kind, string Text, bool Own);

/// <summary>What the craft was doing at the moment something went wrong; enough to say why.</summary>
/// <param name="Impact">Whether it happened by hitting something.</param>
/// <param name="Speed">Over the ground, or the speed of the impact itself.</param>
/// <param name="Shielded">Whether there was still ablator aboard.</param>
/// <param name="ChutesPacked">Parachutes that had not been opened.</param>
/// <param name="SpinRate">Rad/s, about any axis.</param>
public sealed record FlightTrouble(double MissionSeconds, FlightEventKind Kind, string Message, string Body, bool Impact, double Altitude, double Speed,
    double DynamicPressure, double AngleOfAttack, double StabilityMargin, double GForce, double HeatLoad, string HottestPart, bool Shielded,
    double Throttle, double Thrust, double FuelKg, bool HasControl, int ChutesPacked, double SpinRate = 0);

/// <summary>Extremes and counts of one flight. Speeds are over the ground, altitudes above the datum of <see cref="FlightTelemetry.BodyName"/>.</summary>
public sealed record FlightStats
{
    public double MaxAltitude { get; set; }
    public string MaxAltitudeBody { get; set; } = "";
    public double MaxSpeed { get; set; }
    public double MaxGForce { get; set; }
    public double MaxDynamicPressure { get; set; }
    public double MaxHeatLoad { get; set; }
    public string HottestPart { get; set; } = "";
    /// <summary>Farthest from the surface of the world the flight began on, metres.</summary>
    public double MaxDistanceHome { get; set; }
    public double LastTouchdownSpeed { get; set; }
    public int StagesFired { get; set; }
    public int PartsLost { get; set; }
    public int Readings { get; set; }
    /// <summary>Worlds reached, orbited and stood on, in order.</summary>
    public List<string> Visited { get; set; } = [];
    public List<string> Orbited { get; set; } = [];
    public List<string> Landed { get; set; } = [];
}

/// <summary>Remembers a flight: a log a person can read, its extremes, and the circumstances of every failure.</summary>
/// <remarks>Fed by the session on every tick, so what it says does not depend on who was watching. It is saved with the flight.</remarks>
public sealed class FlightHistory
{
    private const int LogLimit = 200, TroubleLimit = 12;
    private readonly List<FlightLogLine> _log = []; private readonly List<FlightTrouble> _troubles = [];

    public FlightStats Stats { get; private init; } = new();
    public IReadOnlyList<FlightLogLine> Log => _log;
    public IReadOnlyList<FlightTrouble> Troubles => _troubles;

    internal sealed record Snapshot(FlightStats Stats, FlightLogLine[] Log, FlightTrouble[] Troubles);
    internal Snapshot Save() => new(Stats, _log.ToArray(), _troubles.ToArray());
    internal static FlightHistory Load(Snapshot? saved)
    {
        if (saved is null) return new();
        var history = new FlightHistory { Stats = saved.Stats }; history._log.AddRange(saved.Log); history._troubles.AddRange(saved.Troubles); return history;
    }

    internal void Sample(FlightTelemetry t, double distanceHome)
    {
        var s = Stats; if (t.Condition == HullCondition.Destroyed) return;
        if (t.AltitudeDatum > s.MaxAltitude) { s.MaxAltitude = t.AltitudeDatum; s.MaxAltitudeBody = t.BodyName; }
        s.MaxDistanceHome = Math.Max(s.MaxDistanceHome, distanceHome); if (s.Visited.Count == 0) s.Visited.Add(t.BodyName);
        if (t.Mode == Engine.Sim.VesselMode.Landed) return;
        s.MaxSpeed = Math.Max(s.MaxSpeed, t.SurfaceSpeed); s.MaxGForce = Math.Max(s.MaxGForce, t.GForce);
        s.MaxDynamicPressure = Math.Max(s.MaxDynamicPressure, t.DynamicPressure);
        if (t.HeatLoad > s.MaxHeatLoad) { s.MaxHeatLoad = t.HeatLoad; s.HottestPart = t.HottestPart; }
    }

    /// <summary>These say what the pilot is doing rather than what happened to the flight.</summary>
    private static bool Chatter(FlightEventKind kind) => kind is FlightEventKind.WarpChanged or FlightEventKind.WarpLimited or FlightEventKind.Message
        or FlightEventKind.Ignition or FlightEventKind.Shutdown or FlightEventKind.StageActivated or FlightEventKind.DebrisRemoved or FlightEventKind.Damaged;

    private const int SwitchLimit = 10;
    private static bool Switch(FlightEventKind kind) => kind is FlightEventKind.GearDeployed or FlightEventKind.GearRetracted or FlightEventKind.PanelsDeployed or FlightEventKind.PanelsRetracted;

    /// <summary>Headlines speak for themselves; their subject is an event id nobody should read.</summary>
    private static bool News(FlightEventKind kind) => kind is FlightEventKind.WorldEvent or FlightEventKind.BodyImpact;

    /// <param name="before">Telemetry from before the event.</param>
    /// <param name="grounded">Whether the craft is on the ground now: what breaks there was broken by the ground.</param>
    internal void On(FlightEvent e, double missionSeconds, FlightTelemetry before, bool own, bool grounded, int chutesPacked)
    {
        if (!Chatter(e.Kind) && e.Message.Length > 0)
        {
            // Legs and panels can go in and out for the whole flight, and that is no reason to forget the rest of it.
            if (Switch(e.Kind) && _log.Count(l => l.Kind == e.Kind) >= SwitchLimit) _log.RemoveAt(_log.FindIndex(l => l.Kind == e.Kind));
            if (_log.Count >= LogLimit) _log.RemoveAt(0);
            _log.Add(new(missionSeconds, e.Kind, own || News(e.Kind) ? e.Message : $"{e.Subject}: {e.Message}", own));
        }
        if (!own) return;
        Count(e);
        if (e.Kind is not (FlightEventKind.StructuralFailure or FlightEventKind.PartFailed or FlightEventKind.ChuteTorn or FlightEventKind.PowerLost
            or FlightEventKind.Destroyed) && e is not { Kind: FlightEventKind.Blast, Magnitude: > 0 } || _troubles.Count >= TroubleLimit) return;
        _troubles.Add(new(missionSeconds, e.Kind, e.Message, before.BodyName, grounded, before.AltitudeDatum, grounded ? e.Magnitude : before.SurfaceSpeed,
            before.DynamicPressure, before.AngleOfAttackDegrees, before.StabilityMargin, before.GForce, before.HeatLoad, before.HottestPart,
            before.AblatorKg > 0,
            before.Throttle, before.ThrustNewtons, before.FuelKg, before.HasControl, chutesPacked,
            before.AngularVelocityBody.Length));
    }

    private void Count(FlightEvent e)
    {
        static void Once(List<string> list, string? name) { if (name is not null && !list.Contains(name)) list.Add(name); }
        switch (e.Kind)
        {
            case FlightEventKind.StageActivated: Stats.StagesFired++; break;
            case FlightEventKind.PartFailed: Stats.PartsLost++; break;
            case FlightEventKind.ScienceCollected: Stats.Readings++; break;
            case FlightEventKind.BodyChanged: Once(Stats.Visited, e.Data); break;
            case FlightEventKind.OrbitReached: Once(Stats.Orbited, e.Data); break;
            case FlightEventKind.Touchdown or FlightEventKind.Splashdown:
                Stats.LastTouchdownSpeed = e.Magnitude; if (e.Magnitude <= FlightSession.HardLanding) Once(Stats.Landed, e.Data); break;
        }
    }

    /// <summary>The failure that started it, for a craft that was lost: whatever came apart first outranks how it ended.</summary>
    internal FlightTrouble? RootCause => _troubles.FirstOrDefault(t => t.Kind == FlightEventKind.Blast)
        ?? _troubles.FirstOrDefault(t => t.Kind == FlightEventKind.StructuralFailure)
        ?? _troubles.FirstOrDefault(t => t.Kind == FlightEventKind.PartFailed && !t.Impact && t.HeatLoad > .8)
        ?? _troubles.LastOrDefault(t => t.Kind == FlightEventKind.Destroyed) ?? _troubles.LastOrDefault();
}
