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
    /// <summary>A flight that began on the way down, with its engine still to be lit.</summary>
    EngineCold,
    EngineReady,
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
    /// <summary>Drifting or down somewhere the instruments aboard have not been used yet.</summary>
    ReadingToTake,
    ReadingTaken,
    /// <summary>A burn is planned and there is somewhere to go.</summary>
    CourseSet,
    /// <summary>The player has opened an instrument that had stepped back, or has them all open anyway.</summary>
    InstrumentsOpened,
}

/// <summary>One lesson from the <c>hints</c> category. Lower order wins when several apply.</summary>
public sealed record CoachHint(string Id, string Title, string Text, CoachCue When, CoachCue Until, int Order = 100);

/// <summary>Teaches by doing: shows the hint that fits the moment and retires it once the player has
/// done what it asks, whether or not they needed telling.</summary>
public sealed class FlightCoach(ContentDatabase content, ICollection<string> learned)
{
    private readonly CoachHint[] _hints = content.All<CoachHint>("hints").OrderBy(h => h.Order).ThenBy(h => h.Id, StringComparer.Ordinal).ToArray();
    private const string TurnHeight = "[TurnHeight]";
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private bool _staged, _measured;

    public CoachHint? Current { get; internal set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Whether a reading taken now would be worth something. Only the campaign can tell.</summary>
    public bool Measurable { get; set; }
    /// <summary>Whether the player knows how to get at an instrument that has stepped back. Only the cockpit can tell.</summary>
    public bool OpensInstruments { get; set; }
    /// <summary>Raised with the hint id so the caller can store it.</summary>
    public event Action<string>? Learned;

    public void On(FlightEvent e)
    { _staged |= e.Kind is FlightEventKind.StageSeparated or FlightEventKind.StageActivated; _measured |= e.Kind == FlightEventKind.ScienceCollected; }
    /// <summary>A reading was taken from the science panel, which works the instruments without the craft hearing of it.</summary>
    public void Took() => _measured = true;
    public void Dismiss() { if (Current is { } hint) Learn(hint); Current = null; }

    public void Update(FlightSession flight, bool mapOpen)
    {
        foreach (var hint in _hints)
        {
            if (learned.Contains(hint.Id)) continue;
            if (_seen.Contains(hint.Id) && Holds(hint.Until, flight, mapOpen)) Learn(hint);
            else if (Holds(hint.When, flight, mapOpen)) _seen.Add(hint.Id);
        }
        _staged = _measured = false; bool teach = Enabled && flight.Active.Condition != HullCondition.Destroyed;
        Current = teach ? _hints.FirstOrDefault(h => !learned.Contains(h.Id) && Holds(h.When, flight, mapOpen)) : null;
        // The air is deeper over some worlds than over others.
        if (Current is { } now && now.Text.Contains(TurnHeight, StringComparison.Ordinal)) Current = now with { Text = now.Text.Replace(TurnHeight, $"{Math.Max(1, (flight.Vessel.Parent.Atmosphere?.TopAltitude ?? 0) / 7000):0} km", StringComparison.Ordinal) };
    }
    private void Learn(CoachHint hint) { if (learned.Contains(hint.Id)) return; learned.Add(hint.Id); Learned?.Invoke(hint.Id); }

    internal bool Holds(CoachCue cue, FlightSession flight, bool mapOpen)
    {
        var t = flight.Telemetry; bool flying = t.Mode != VesselMode.Landed;
        return cue switch
        {
            // A rocket of nothing but fireworks has no use for a throttle.
            CoachCue.OnPad => Waiting(flight) && t.ThrustNewtons <= 0 && CanLeave(flight)
                && flight.Active.Loadout.Parts.Any(p => p.Definition is { HasEngine: true, IsSolid: false }),
            CoachCue.IgnitionNext => Waiting(flight) && t.MaxThrustNewtons <= 0 && CanLeave(flight),
            CoachCue.EnginesRunning => t.ThrustNewtons > 0,
            CoachCue.EngineCold => flying && flight.Start?.Way == StartWay.Descent && EngineCold(flight), CoachCue.EngineReady => t.MaxThrustNewtons > 0,
            CoachCue.Landed => !flying && !Waiting(flight),
            CoachCue.ThrottleOpen => t.Throttle > .5, CoachCue.ThrottleClosed => t.Throttle <= 0,
            CoachCue.StageEmpty => flying && flight.StageSpent && !UnderAPackedParachute(flight, 20000), CoachCue.Staged => _staged,
            CoachCue.ReadingToTake => Measurable && t.ThrustNewtons <= 0 && t.Situation != FlightSituation.Prelaunch, CoachCue.ReadingTaken => _measured,
            CoachCue.Warping => flight.RequestedWarp > 1, CoachCue.MapOpen => mapOpen, CoachCue.BurnPlanned => flight.Plan.Next is not null,
            CoachCue.InstrumentsOpened => OpensInstruments, CoachCue.CourseSet => flight.Plan.Next is not null && flight.Target is not null,
            _ => flying && InFlight(cue, flight, t, mapOpen),
        };
    }

    /// <summary>Whether the engines lit now, or by the next press, can lift the craft.</summary>
    private static bool CanLeave(FlightSession flight)
    {
        var t = flight.Telemetry; if (t.MaxThrustNewtons > 0) return t.ThrustToWeight > 1;
        return flight.Stages.Skip(1).FirstOrDefault() is { ThrustNewtons: > 0 } next && next.ThrustNewtons > t.MassKg * World.BodyInfo.SurfaceGravity(flight.Vessel.Parent);
    }
    /// <summary>On the pad, or standing where a flight of the sandbox was put down and has not left yet.</summary>
    private static bool Waiting(FlightSession flight) => flight.Telemetry.Situation == FlightSituation.Prelaunch
        || flight.Start?.Way == StartWay.Ground && flight.Telemetry.Situation == FlightSituation.Landed && flight.Climb < flight.Active.Loadout.HeightMeters + 5;
    /// <summary>Nothing has been lit since the start, and there is an engine to light.</summary>
    private static bool EngineCold(FlightSession flight) => flight.Telemetry.MaxThrustNewtons <= 0 && flight.Stages.Count > 1 && flight.Stages[1].ThrustNewtons > 0 && flight.History.Stats.StagesFired == 0;

    /// <summary>Falling, low, with a parachute to open: no time for the next engine.</summary>
    private static bool UnderAPackedParachute(FlightSession flight, double below)
    { var t = flight.Telemetry; return t.VerticalSpeed < -20 && t.AltitudeTerrain < below && flight.Vessel.Parent.Atmosphere is not null && flight.Parachutes is { Packed: > 0, Open: 0 }; }

    /// <summary>Whether what is left in the tanks could take the craft round. A sounding rocket is not told how to reach orbit.</summary>
    private static bool CouldOrbit(FlightTelemetry t, CelestialBody body, double spare) =>
        t.TotalDeltaV + t.OrbitalSpeed > spare * Math.Sqrt(body.GravitationalParameter / Math.Max(body.AtmosphereTopRadius, body.Radius));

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
                && t.PitchDegrees > 78 && t.ThrustNewtons > 0 && CouldOrbit(t, body, 1.2),
            CoachCue.LeaningEast => t.PitchDegrees < 75 && t.HeadingDegrees is > 30 and < 150,
            CoachCue.ApoapsisInSpace => air && !orbit && t.Throttle > 0 && flight.Active.Engines.Any(e => !e.Part.Definition.IsSolid) && t.VerticalSpeed > 0 && t.Orbit is { }
            a && a.ApoapsisAltitude > space * 1.15 && a.PeriapsisAltitude < 0 && t.AltitudeDatum < space * 1.1,
            CoachCue.NearApoapsis => !orbit && t.MaxThrustNewtons > 0 && CouldOrbit(t, body, 1) && t.AltitudeDatum > space * .7 && t.Orbit is { }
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
