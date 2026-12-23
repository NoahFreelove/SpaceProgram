using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Core.Campaigns;

/// <summary>A flight event as missions and dialogue see it.</summary>
/// <param name="Name">One of <see cref="Triggers.Flight"/>.</param>
internal readonly record struct FlightSignal(string Name, string Subject, double Magnitude, string Body);

/// <summary>Everything an objective may ask about one instant of one flight. Rebuilt in
/// place each tick; expensive answers are only worked out when somebody asks.</summary>
internal sealed class FlightFacts(FlightSession session, FlightRecord record, PartIndex parts, CampaignState state, LaunchSite home)
{
    private readonly Dictionary<PartSelector, int> _partCounts = new(ReferenceEqualityComparer.Instance);
    private CraftLoadout? _countedFor, _seatedFor; private int _seats;

    internal FlightTelemetry Telemetry => session.Telemetry;
    internal CelestialBody Body => session.Vessel.Parent;
    internal string HomeBody => record.Place is null ? home.Body : "";
    internal bool IsHome => HasFlown && Telemetry.Mode == VesselMode.Landed && Telemetry.Condition != HullCondition.Destroyed && string.Equals(Body.Name, HomeBody, StringComparison.OrdinalIgnoreCase);
    internal double AtmosphereTop => Body.AtmosphereTopRadius > Body.Radius ? Body.AtmosphereTopRadius - Body.Radius : 0;
    internal bool InOrbit => Telemetry.Mode != VesselMode.Landed && Telemetry.Orbit is { Eccentricity: < 1 } o && o.PeriapsisAltitude > Math.Max(AtmosphereTop, 0) && o.ApoapsisAltitude + Body.Radius < Body.SoiRadius;
    internal List<FlightSignal> Signals { get; } = [];
    internal double DeltaSeconds { get; set; }
    internal bool HasFlown => record.HasFlown;
    internal double MissionSeconds => session.Clock.CurrentSeconds - record.ClockAtStart + record.StartedAt - record.LaunchedAt;
    internal double TouchdownSpeed => record.TouchdownSpeed;
    internal double LaunchCost => record.Cost;
    internal double LaunchMassKg => record.MassKg;
    internal int LaunchStages => record.Stages;
    internal int LaunchParts => record.Parts;
    internal IReadOnlyList<ScienceData> Data => record.Data;
    /// <summary>Whether an authored event has happened, in this flight or before it.</summary>
    internal bool Seen(string @event) => state.Flag("seen." + @event) == "true";
    internal bool Over(string eventSet) => state.Events.Any(e => e.Id == eventSet && e.Over);
    internal bool Running(string eventSet) => state.Events.Any(e => e.Id == eventSet && e.StartedAt is not null);
    internal string Flag(string name) => state.Flag(name);

    internal int CrewCount(CrewRole? role) => role is null ? record.Crew.Length : record.Crew.Count(id => state.Crew.TryGetValue(id, out var c) && c.Role == role);

    internal int FreeSeats
    {
        get
        {
            var loadout = session.Active.Loadout;
            if (!ReferenceEquals(_seatedFor, loadout)) { _seatedFor = loadout; _seats = parts.SeatsOf(loadout); }
            return _seats - record.Crew.Length;
        }
    }

    internal int PartCount(PartSelector selector)
    {
        var loadout = session.Active.Loadout;
        if (!ReferenceEquals(_countedFor, loadout)) { _partCounts.Clear(); _countedFor = loadout; }
        if (!_partCounts.TryGetValue(selector, out int n)) _partCounts[selector] = n = loadout.Parts.Count(p => parts.Matches(p.Definition.Id, selector));
        return n;
    }

    /// <summary>Whether a body goes round the one this craft is at.</summary>
    internal bool Circles(string body) { foreach (var b in session.System.Bodies) if (b.Parent == Body && string.Equals(b.Name, body, StringComparison.OrdinalIgnoreCase)) return true; return false; }

    internal bool HasLeft(string body)
    {
        if (!record.Bodies.Contains(body)) return false;
        for (var b = Body; b is not null; b = b.Parent) if (b.Name == body) return false;
        return true;
    }

    /// <summary>Great-circle distance along the datum surface.</summary>
    internal double SurfaceDistance(double latitude, double longitude) => ArcTo(Geography.Direction(latitude, longitude));
    private double ArcTo(in Vec3d direction)
    {
        Vec3d here = Geography.Direction(Telemetry.LatitudeDegrees, Telemetry.LongitudeDegrees);
        return Math.Atan2(Vec3d.Cross(here, direction).Length, Vec3d.Dot(here, direction)) * Body.Radius;
    }
    internal double DistanceFromHome => string.Equals(Body.Name, HomeBody, StringComparison.OrdinalIgnoreCase) ? SurfaceDistance(home.Latitude, home.Longitude) : double.MaxValue;
    internal double NearestCrater()
    { double best = double.MaxValue; foreach (var c in Body.Craters) best = Math.Min(best, ArcTo(c.BodyFixedDirection)); return best; }

    /// <summary>Distance and relative speed to a named craft or body, or to the nearest of a kind.</summary>
    internal (double Distance, double Speed)? Separation(string to)
    {
        double time = session.Clock.CurrentSeconds; var ship = session.Vessel;
        var here = ship.ParentRelativeState(time);
        if (to == "target") { if (session.Target is not { } name) return null; to = name; }
        if (to is not ("debris" or "vessel") && session.System.Bodies.FirstOrDefault(b => string.Equals(b.Name, to, StringComparison.OrdinalIgnoreCase)) is { } body)
        {
            var (o, v) = Relative(body.AbsoluteState(time), here, ship.Parent, time);
            return (Math.Max(0, o.Length - body.Radius), v.Length);
        }
        (double Distance, double Speed)? best = null;
        foreach (var craft in session.Crafts)
        {
            if (craft == session.Active || (to switch { "debris" => !craft.IsDebris, "vessel" => craft.IsDebris, _ => craft.VesselName != to })) continue;
            var vessel = session.VesselOf(craft);
            var there = vessel.ParentRelativeState(time);
            var (o, v) = vessel.Parent == ship.Parent ? (there.Position - here.Position, there.Velocity - here.Velocity)
                : Relative(Absolute(there, vessel.Parent, time), here, ship.Parent, time);
            if (best is null || o.Length < best.Value.Distance) best = (o.Length, v.Length);
        }
        return best;
    }
    private static OrbitalState Absolute(in OrbitalState s, CelestialBody parent, double time) { var p = parent.AbsoluteState(time); return new(p.Position + s.Position, p.Velocity + s.Velocity); }
    private static (Vec3d, Vec3d) Relative(in OrbitalState there, in OrbitalState here, CelestialBody parent, double time)
    { var p = parent.AbsoluteState(time); return (there.Position - p.Position - here.Position, there.Velocity - p.Velocity - here.Velocity); }

    internal TriggerContext Context(in FlightSignal s) => new(s.Subject, s.Body, s.Magnitude, record.Crew, Telemetry, MissionSeconds);
}
