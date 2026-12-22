using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Content;

namespace Game.Core.Flight;

/// <summary>Situations a hint can wait for. Fixed vocabulary for the <c>hints</c> content category.</summary>
public enum CoachCue
{
    OnPad, ThrottleOpen, ThrottleClosed, ClimbingStraightUp, LeaningEast, StageEmpty, Staged, ApoapsisInSpace, NearApoapsis, InOrbit, Warping, MapOpen, OrbitOnMap, BurnPlanned, ComingInToLand, Landed,
}

/// <summary>One lesson from the <c>hints</c> category. Lower order wins when several apply.</summary>
public sealed record CoachHint(string Id, string Title, string Text, CoachCue When, CoachCue Until, int Order = 100);

/// <summary>Teaches by doing: shows the hint that fits the moment and retires it once the player has
/// done what it asks, whether or not they needed telling.</summary>
public sealed class FlightCoach(ContentDatabase content, ICollection<string> learned)
{
    private readonly CoachHint[] _hints = content.All<CoachHint>("hints").OrderBy(h => h.Order).ThenBy(h => h.Id, StringComparer.Ordinal).ToArray();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private bool _staged;

    public CoachHint? Current { get; private set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Raised with the hint id so the caller can store it.</summary>
    public event Action<string>? Learned;

    public void On(FlightEvent e) { if (e.Kind == FlightEventKind.StageSeparated) _staged = true; }
    public void Dismiss() { if (Current is { } hint) Learn(hint); Current = null; }

    public void Update(FlightSession flight, bool mapOpen)
    {
        foreach (var hint in _hints)
        {
            if (learned.Contains(hint.Id)) continue;
            if (_seen.Contains(hint.Id) && Holds(hint.Until, flight, mapOpen)) Learn(hint); else if (Holds(hint.When, flight, mapOpen)) _seen.Add(hint.Id);
        }
        _staged = false;
        Current = Enabled && flight.Active.Condition == HullCondition.Intact ? _hints.FirstOrDefault(h => !learned.Contains(h.Id) && Holds(h.When, flight, mapOpen)) : null;
    }
    private void Learn(CoachHint hint) { if (learned.Contains(hint.Id)) return; learned.Add(hint.Id); Learned?.Invoke(hint.Id); }

    internal bool Holds(CoachCue cue, FlightSession flight, bool mapOpen)
    {
        var t = flight.Telemetry; var body = flight.Vessel.Parent; double space = body.AtmosphereTopRadius - body.Radius; bool flying = t.Mode != VesselMode.Landed, air = body.Atmosphere is not null;
        bool orbit = flying && t.Orbit is { } o && o.PeriapsisAltitude > Math.Max(space, 0) && double.IsFinite(o.ApoapsisAltitude);
        return cue switch
        {
            CoachCue.OnPad => !flying && flight.MissionSeconds < 3600 && t.ThrustToWeight > 1, CoachCue.Landed => !flying,
            CoachCue.ThrottleOpen => t.Throttle > .5, CoachCue.ThrottleClosed => t.Throttle <= 0,
            CoachCue.ClimbingStraightUp => flying && air && t.VerticalSpeed > 40 && t.AltitudeTerrain > 700 && t.AltitudeDatum < space * .5 && t.PitchDegrees > 78,
            CoachCue.LeaningEast => flying && t.PitchDegrees < 75 && t.HeadingDegrees is > 30 and < 150,
            CoachCue.StageEmpty => flying && flight.Active.Loadout.HasNextStage && t.StageFuelCapacityKg > 0 && t.StageFuelKg < 1e-3, CoachCue.Staged => _staged,
            CoachCue.ApoapsisInSpace => flying && air && !orbit && t.Throttle > 0 && t.VerticalSpeed > 0 && t.Orbit is { } a && a.ApoapsisAltitude > space * 1.1 && a.PeriapsisAltitude < 0 && t.AltitudeDatum < space * 1.1,
            CoachCue.NearApoapsis => flying && !orbit && t.AltitudeDatum > space * .7 && t.Orbit is { } n && n.ApoapsisAltitude > space && n.TimeToApoapsis < 75,
            CoachCue.InOrbit => orbit, CoachCue.Warping => flight.RequestedWarp > 1, CoachCue.MapOpen => mapOpen, CoachCue.OrbitOnMap => orbit && mapOpen, CoachCue.BurnPlanned => flight.Plan.Next is not null,
            CoachCue.ComingInToLand => flying && t.VerticalSpeed < -5 && t.AltitudeTerrain < 4000 && flight.MissionSeconds > 60, _ => false,
        };
    }
}
