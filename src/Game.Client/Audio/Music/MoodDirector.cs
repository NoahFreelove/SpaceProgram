using System;
using Game.Client.Audio.Synth;
using Game.Core.Flight;

namespace Game.Client.Audio.Music;

/// <summary>What the score needs to know about a flight.</summary>
internal readonly record struct MoodState
{
    public bool Landed { get; init; }
    public bool Destroyed { get; init; }
    public bool Burning { get; init; }
    public bool InAir { get; init; }
    /// <summary>True when the present orbit clears the surface and the air.</summary>
    public bool SafeOrbit { get; init; }
    /// <summary>Altitude above terrain, metres.</summary>
    public double Altitude { get; init; }
    /// <summary>Altitude as a fraction of the way out of the atmosphere, or of a tenth of the body's radius without one.</summary>
    public double Climb { get; init; }
    public double VerticalSpeed { get; init; }
    /// <summary>Distance from the body in body radii.</summary>
    public double Remoteness { get; init; }

    internal static MoodState From(FlightSession session)
    {
        var t = session.Telemetry; var body = session.Vessel.Parent; double top = body.Atmosphere is null ? body.Radius * .1 : body.AtmosphereTopRadius - body.Radius;
        return new()
        {
            Landed = t.Mode == Engine.Sim.VesselMode.Landed, Destroyed = t.Condition == HullCondition.Destroyed, Burning = t.ThrustNewtons > 0, InAir = t.AirDensity > 1.5e-6,
            SafeOrbit = t.Orbit is { } o && o.PeriapsisAltitude > (body.Atmosphere is null ? body.Radius * .01 : top), Altitude = t.AltitudeTerrain, Climb = t.AltitudeDatum / top,
            VerticalSpeed = t.VerticalSpeed, Remoteness = body.IsCentre ? double.PositiveInfinity : (t.AltitudeDatum + body.Radius) / body.Radius,
        };
    }
}

/// <summary>Chooses mood, intensity and stings from the flight. Slow on purpose: music that
/// follows every twitch of the throttle says nothing.</summary>
internal sealed class MoodDirector(MusicPlayer player)
{
    private const double Patience = 2.5;
    private double _held, _dread, _flightSeconds, _intensity;
    private string? _candidate;
    private bool _flown;
    private bool _orbitCelebrated;

    internal string? Mood { get; private set; }

    internal static (string? Mood, double Intensity) Choose(in MoodState s, bool flown, bool dread)
    {
        if (s.Destroyed) return (null, 0);
        if (dread) return ("visitor", .6);
        if (s.Landed) return (flown && !s.InAir ? "deep" : null, .3);
        double climb = Math.Clamp(s.Climb, 0, 1);
        bool falling = !s.SafeOrbit && s.VerticalSpeed < -4;
        if (falling && (s.InAir || s.Altitude < 40000)) return ("landing", Math.Clamp(1 - s.Altitude / (s.InAir ? 30000 : 15000), .1, 1));
        if (s.InAir) return ("ascent", Math.Clamp(.08 + .92 * Math.Pow(climb, .55), 0, 1));
        if (s.Remoteness > 8) return ("deep", s.Burning ? .7 : .3);
        return s.SafeOrbit || !s.Burning ? ("orbit", s.Burning ? .75 : .3) : ("ascent", 1);
    }

    internal void Update(in MoodState state, double seconds)
    {
        _dread -= seconds; if (!state.Landed) { _flightSeconds += seconds; _flown |= _flightSeconds > 20; }
        var (mood, intensity) = Choose(state, _flown, _dread > 0);
        if (mood != _candidate) { _candidate = mood; _held = 0; }
        _held += seconds;
        // Silence is immediate, music waits until the situation has settled.
        if (mood != Mood && (_held > Patience || mood is null || Mood is null && mood == "ascent")) { Mood = mood; _intensity = intensity; }
        _intensity += (intensity - _intensity) * (1 - Math.Exp(-seconds / 3));
        player.Mood = Mood; player.Intensity = (float)_intensity;
    }

    internal void On(FlightEvent e, bool own, bool intact)
    {
        switch (e.Kind)
        {
            case FlightEventKind.OrbitReached when own && !_orbitCelebrated: _orbitCelebrated = true; player.Sting("sting.triumph"); break;
            case FlightEventKind.Touchdown or FlightEventKind.Splashdown when own && intact && _flown: _flown = false; _flightSeconds = 0; player.Sting("sting.triumph"); break;
            case FlightEventKind.Destroyed when own: player.Sting("sting.failure"); break;
            case FlightEventKind.BodyImpact or FlightEventKind.WorldEvent: _dread = 75; break;
            case FlightEventKind.WorldsClosing or FlightEventKind.WorldsCollided: _dread = 180; break;
        }
    }

    internal void Reset() { _held = _dread = _flightSeconds = _intensity = 0; _candidate = Mood = null; _flown = _orbitCelebrated = false; }
}
