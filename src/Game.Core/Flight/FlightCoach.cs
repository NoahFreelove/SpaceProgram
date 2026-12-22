using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

/// <summary>Situations a hint can wait for. Fixed vocabulary for the <c>hints</c> content category.</summary>
public enum CoachCue
{
    OnPad, ThrottleOpen, ThrottleClosed, ClimbingStraightUp, LeaningEast, StageEmpty, Staged, ApoapsisInSpace, NearApoapsis, InOrbit, Warping,
        MapOpen, OrbitOnMap, BurnPlanned, ComingInToLand, Landed,
    /// <summary>On the pad with the first engines still waiting for the stage key.</summary>
    IgnitionNext,
    EnginesRunning,
    /// <summary>On the way down from space with hardware still attached behind the heat shield.</summary>
    ReturningWithStages,
    /// <summary>Nothing left to drop: capsule, shield and parachute.</summary>
    CapsuleAlone,
    /// <summary>The same, about to meet the air.</summary>
    ReentryAhead,
    HoldingRetrograde,
    /// <summary>Falling with a packed parachute that would tear if opened now.</summary>
    TooFastForParachute,
    ParachuteSafe, ParachuteOpen,
    /// <summary>A burn is planned and there is somewhere to go.</summary>
    CourseSet,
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

    public void On(FlightEvent e) => _staged |= e.Kind is FlightEventKind.StageSeparated or FlightEventKind.StageActivated;
    public void Dismiss() { if (Current is { } hint) Learn(hint); Current = null; }

    public void Update(FlightSession flight, bool mapOpen)
    {
        foreach (var hint in _hints)
        {
            if (learned.Contains(hint.Id)) continue;
            if (_seen.Contains(hint.Id) && Holds(hint.Until, flight, mapOpen)) Learn(hint);
            else if (Holds(hint.When, flight, mapOpen)) _seen.Add(hint.Id);
        }
        _staged = false; bool teach = Enabled && flight.Active.Condition != HullCondition.Destroyed;
        Current = teach ? _hints.FirstOrDefault(h => !learned.Contains(h.Id) && Holds(h.When, flight, mapOpen)) : null;
    }
    private void Learn(CoachHint hint) { if (learned.Contains(hint.Id)) return; learned.Add(hint.Id); Learned?.Invoke(hint.Id); }

    internal bool Holds(CoachCue cue, FlightSession flight, bool mapOpen)
    {
        var t = flight.Telemetry; bool flying = t.Mode != VesselMode.Landed;
        return cue switch
        {
            CoachCue.OnPad => t.Situation == FlightSituation.Prelaunch && t.ThrustNewtons <= 0 && CanLeave(flight),
            CoachCue.IgnitionNext => t.Situation == FlightSituation.Prelaunch && t.MaxThrustNewtons <= 0 && CanLeave(flight),
            CoachCue.EnginesRunning => t.ThrustNewtons > 0,
            CoachCue.Landed => !flying && t.Situation != FlightSituation.Prelaunch,
            CoachCue.ThrottleOpen => t.Throttle > .5, CoachCue.ThrottleClosed => t.Throttle <= 0,
            CoachCue.StageEmpty => flying && flight.StageSpent, CoachCue.Staged => _staged,
            CoachCue.Warping => flight.RequestedWarp > 1, CoachCue.MapOpen => mapOpen, CoachCue.BurnPlanned => flight.Plan.Next is not null,
            CoachCue.CourseSet => flight.Plan.Next is not null && flight.Target is not null,
            _ => flying && InFlight(cue, flight, t, mapOpen),
        };
    }

    /// <summary>Whether the engines lit now, or by the next press, can lift the craft.</summary>
    private static bool CanLeave(FlightSession flight)
    {
        var t = flight.Telemetry; if (t.MaxThrustNewtons > 0) return t.ThrustToWeight > 1;
        return flight.Stages.Skip(1).FirstOrDefault() is { ThrustNewtons: > 0 } next && next.ThrustNewtons > t.MassKg * 9.8;
    }

    private static bool InFlight(CoachCue cue, FlightSession flight, FlightTelemetry t, bool mapOpen)
    {
        var body = flight.Vessel.Parent; double space = body.AtmosphereTopRadius - body.Radius; bool air = body.Atmosphere is not null;
        bool orbit = t.Orbit is { } o && o.PeriapsisAltitude > Math.Max(space, 0) && double.IsFinite(o.ApoapsisAltitude), falling = t.VerticalSpeed < -20;
        // Coming back rather than still on the way up: it has been above the air and will be in it again.
        bool returning = air && !orbit && flight.History.Stats.MaxAltitude > space && t.VerticalSpeed < 0 && t.AltitudeDatum < space * 1.6
            && t.Orbit is { }
        r && r.PeriapsisAltitude < space;
        var next = StageAnalysis.CommandOf(StageAnalysis.NextSteps(flight.Active.Loadout)); bool packed = flight.Parachutes is { Packed: > 0, Open: 0 };
        return cue switch
        {
            CoachCue.ClimbingStraightUp => air && t.VerticalSpeed > 40 && t.AltitudeTerrain > 700 && t.AltitudeDatum < space * .5
                && t.PitchDegrees > 78 && t.ThrustNewtons > 0,
            CoachCue.LeaningEast => t.PitchDegrees < 75 && t.HeadingDegrees is > 30 and < 150,
            CoachCue.ApoapsisInSpace => air && !orbit && t.Throttle > 0 && t.VerticalSpeed > 0 && t.Orbit is { }
            a && a.ApoapsisAltitude > space * 1.1 && a.PeriapsisAltitude < 0 && t.AltitudeDatum < space * 1.1,
            CoachCue.NearApoapsis => !orbit && t.MaxThrustNewtons > 0 && t.AltitudeDatum > space * .7 && t.Orbit is { }
            n && n.ApoapsisAltitude > space && n.TimeToApoapsis < 75,
            CoachCue.InOrbit => orbit, CoachCue.OrbitOnMap => orbit && mapOpen,
            CoachCue.ComingInToLand => t.VerticalSpeed < -5 && t.AltitudeTerrain < 4000 && flight.MissionSeconds > 60 && t.MaxThrustNewtons > 0
            && flight.Parachutes is not { Open: > 0 },
            CoachCue.ReturningWithStages => returning && t.AblatorKg > 0 && next == StageCommand.Separate && t.ThrustNewtons <= 0,
            CoachCue.CapsuleAlone => next != StageCommand.Separate,
            CoachCue.ReentryAhead => returning && t.AblatorKg > 0 && next != StageCommand.Separate && t.AltitudeDatum > space * .25,
            CoachCue.HoldingRetrograde => flight.Controls.Sas == SasMode.Retrograde,
            CoachCue.TooFastForParachute => packed && falling && t.Chutes is ChuteSafety.Unsafe or ChuteSafety.Risky && t.AltitudeTerrain < 15000,
            CoachCue.ParachuteSafe => packed && falling && t.Chutes == ChuteSafety.Safe && t.AltitudeTerrain < 9000,
            CoachCue.ParachuteOpen => flight.Parachutes is { Open: > 0 },
            _ => false,
        };
    }
}
