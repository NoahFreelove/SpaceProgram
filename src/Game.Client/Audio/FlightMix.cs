using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Client.Audio.Synth;
using Game.Core.Flight;
using Game.Craft;

namespace Game.Client.Audio;

/// <summary>Everything the sound of a flight depends on in one frame.</summary>
internal readonly record struct FlightSoundState
{
    public double ThrustNewtons { get; init; }
    public int Engines { get; init; }
    /// <summary>0..1 share of the thrust that comes from solid motors.</summary>
    public double SolidShare { get; init; }
    public double Throttle { get; init; }
    public double AirDensity { get; init; }
    public double Mach { get; init; }
    public double DynamicPressure { get; init; }
    public double HeatFlux { get; init; }
    public double GForce { get; init; }
    public double AltitudeTerrain { get; init; }
    public double VerticalSpeed { get; init; }
    public double CameraDistance { get; init; }
    public double StageFuelFraction { get; init; }
    public bool RcsFiring { get; init; }
    /// <summary>Propellant is being pumped between docked craft.</summary>
    public bool Pumping { get; init; }
    public bool Landed { get; init; }
    /// <summary>Metres from trough to crest of the waves the craft lies in; null when it does not swim.</summary>
    public double? Waves { get; init; }
    public bool Interior { get; init; }
    public bool Destroyed { get; init; }
    public Vec3d Position { get; init; }
    /// <summary>World the craft is at; an impact elsewhere is not heard.</summary>
    public string? Body { get; init; }
    /// <summary>0..1 structural load; the hull complains as it approaches 1.</summary>
    public double Stress { get; init; }
    /// <summary>Whether a parachute is open; null when only events tell.</summary>
    public bool? Canopy { get; init; }

    internal static FlightSoundState From(FlightSession session, double cameraDistance, bool interior)
    {
        var t = session.Telemetry; var engines = session.Active.Engines; double solid = 0;
        foreach (var e in engines) if (e.Part.Definition.IsSolid) solid += e.ThrustNewtons;
        return new()
        {
            ThrustNewtons = t.ThrustNewtons, Engines = engines.Count, SolidShare = t.ThrustNewtons > 0 ? solid / t.ThrustNewtons : 0, Throttle = t.Throttle,
            AirDensity = t.AirDensity, Mach = t.Mach, DynamicPressure = t.DynamicPressure, HeatFlux = t.HeatFlux, GForce = t.GForce,
            AltitudeTerrain = t.AltitudeTerrain, VerticalSpeed = t.VerticalSpeed, CameraDistance = cameraDistance, Interior = interior,
            StageFuelFraction = t.StageFuelCapacityKg > 0 ? t.StageFuelKg / t.StageFuelCapacityKg : 1,
            RcsFiring = session.Active.Jets.Count > 0, Pumping = session.Transfer is not null, Stress = t.Stress, Body = t.BodyName, Canopy = session.Parachutes is { Open: > 0 },
            Landed = t.Mode == Engine.Sim.VesselMode.Landed, Waves = t.Situation == FlightSituation.Splashed ? Visuals.SeaRide.Of(session).Weather.Height : null, Destroyed = t.Condition == HullCondition.Destroyed, Position = t.Position,
        };
    }
}

/// <summary>How a sound reaches the listener.</summary>
/// <param name="Send">Amount of open-air echo.</param>
internal readonly record struct SoundPath(double Gain, double Cutoff, double Send, double DelaySeconds)
{
    internal const double SeaLevelDensity = 1.225, SpeedOfSound = 340, MutedCutoff = 420;
    private const double Near = 60;

    /// <summary>Through the air: thinner air carries less and duller sound, and no air carries none.</summary>
    internal static SoundPath Air(double density, double distance)
    {
        double air = Math.Clamp(density / SeaLevelDensity, 0, 1.5); if (air < 1e-6) return new(0, MutedCutoff, 0, 0);
        double gain = Math.Pow(air, .42) * Dsp.Smoothstep(1e-6, 1e-4, air) * Math.Pow(Near / Math.Max(Near, distance), .85);
        double cutoff = 19000 * Math.Min(1, Math.Pow(air, .22)) / (1 + Math.Max(0, distance - Near) / 900);
        return new(gain, Math.Max(90, cutoff), Math.Min(1, air) * (.1 + .35 * Math.Min(1, distance / 4000)), distance / SpeedOfSound);
    }

    /// <summary>Through the structure, as if a microphone were bolted to the hull: works in vacuum,
    /// loses all highs, and only reaches a camera that stays with the craft.</summary>
    internal static SoundPath Hull(double distance) => new(.5 * (1 - Dsp.Smoothstep(150, 1500, distance)), MutedCutoff, 0, 0);

    /// <summary>Whatever arrives from the player's own craft.</summary>
    internal static SoundPath Own(double density, double distance, bool interior)
    {
        var air = Air(density, distance); var hull = Hull(distance);
        if (interior) return new(.8, 1500, 0, 0);
        double share = air.Gain / (air.Gain + .16 * hull.Gain + 1e-9);
        return new(Math.Max(air.Gain, hull.Gain), hull.Cutoff * Math.Pow(air.Cutoff / hull.Cutoff, share), air.Send, distance < 200 ? 0 : air.DelaySeconds * share);
    }
}

/// <summary>Target of one continuous sound.</summary>
internal readonly record struct LoopLevel(float Gain, float Cutoff = 20000, float Rate = 1, float Send = 0);

/// <summary>The pure part of flight sound: state in, loop levels out.</summary>
internal static class FlightMix
{
    internal static readonly IReadOnlyList<string> Loops =
    [
        "engine.sub", "engine.roar", "engine.crackle", "engine.whine", "engine.cluster", "engine.solid", "engine.hull",
        "aero.wind", "aero.buffet", "aero.reentry", "aero.canopy", "rcs.jet", "pump.run", "ambient.breeze", "ambient.water", "ambient.cabin",
    ];

    /// <summary>Loudness of a thrust level. Real engines span 40 dB between the smallest and the largest;
    /// about half of that keeps small ones audible and big ones huge.</summary>
    internal static double EngineGain(double thrust) => thrust < 1 ? 0 : Dsp.Gain(5.5 * Math.Log10(thrust / 1e6));
    /// <summary>0 for the smallest engine in the catalog, 1 for the largest.</summary>
    internal static double EngineSize(double thrust, int engines) => Math.Clamp((Math.Log10(Math.Max(thrust, 1) / Math.Max(1, engines)) - 3.8) / 2.9, 0, 1);

    internal static Dictionary<string, LoopLevel> Compute(in FlightSoundState s, bool canopy = false)
    {
        var result = new Dictionary<string, LoopLevel>(StringComparer.Ordinal);
        var air = SoundPath.Air(s.AirDensity, s.CameraDistance); var hull = SoundPath.Hull(s.CameraDistance);
        if (s.Interior) { air = air with { Gain = air.Gain * .32, Cutoff = Math.Min(air.Cutoff, 750), Send = 0 }; hull = hull with { Gain = .85, Cutoff = 700 }; }
        double level = s.Destroyed ? 0 : EngineGain(s.ThrustNewtons), size = EngineSize(s.ThrustNewtons, s.Engines), liquid = 1 - s.SolidShare, spool = .55 + .45 * s.Throttle;
        void Set(string id, double gain, double cutoff, double rate = 1, double send = 0) => result[id] = new((float)Math.Clamp(gain, 0, 4), (float)Math.Clamp(cutoff, 40, 20000), (float)rate, (float)send);
        double Db(double a, double b) => Dsp.Gain(Dsp.Lerp(a, b, size));

        Set("engine.sub", level * air.Gain * Db(-13, 1), air.Cutoff, Dsp.Lerp(1.45, .85, size), air.Send * .4);
        Set("engine.roar", level * air.Gain * Db(-1, -3), air.Cutoff * (.55 + .45 * s.Throttle), Dsp.Lerp(1.45, .82, size), air.Send);
        Set("engine.crackle", level * air.Gain * Db(-13, -1) * s.Throttle * (1 + .5 * s.SolidShare), air.Cutoff, Dsp.Lerp(1.35, .85, size), air.Send);
        Set("engine.whine", level * air.Gain * Db(-13, -22) * liquid, air.Cutoff, spool * Dsp.Lerp(1.5, .75, size));
        // Several nozzles beat against each other; one alone is steady.
        Set("engine.cluster", level * air.Gain * (s.Engines > 1 ? Dsp.Gain(-3) * (1 - 1.0 / s.Engines) : 0), air.Cutoff, Dsp.Lerp(1.3, .85, size), air.Send);
        Set("engine.solid", level * air.Gain * Dsp.Gain(-2) * s.SolidShare, air.Cutoff, Dsp.Lerp(1.2, .85, size), air.Send);
        Set("engine.hull", level * hull.Gain * 1.7, Dsp.Lerp(hull.Cutoff, 240, .4 * size), Dsp.Lerp(1.3, .85, size));

        double pressure = Math.Max(0, s.DynamicPressure), wind = Math.Min(1.25, Math.Sqrt(pressure / 18000)), carried = Math.Max(air.Gain, .4 * hull.Gain * Dsp.Smoothstep(20, 600, pressure));
        Set("aero.wind", s.Landed ? 0 : wind * carried * Dsp.Gain(-3), Math.Min(air.Cutoff, 500 + 9000 * wind), .75 + .35 * Math.Min(1.6, s.Mach), air.Send * .5);
        double transonic = Dsp.Smoothstep(.75, .97, s.Mach) * (1 - Dsp.Smoothstep(1.08, 1.6, s.Mach));
        Set("aero.buffet", s.Landed ? 0 : transonic * Math.Min(1.2, wind * 1.3) * Math.Max(air.Gain, hull.Gain) * Dsp.Gain(-1), 2000);
        double burn = Dsp.Smoothstep(8e7, 4.5e8, s.HeatFlux);
        Set("aero.reentry", s.Landed ? 0 : Math.Pow(burn, .7) * Math.Max(Math.Sqrt(air.Gain), 1.5 * hull.Gain), 700 + 7000 * burn * Math.Sqrt(Math.Max(air.Gain, .1)), .8 + .3 * burn, air.Send);
        Set("aero.canopy", canopy && !s.Landed ? Math.Min(1, .12 + Math.Sqrt(pressure / 400)) * air.Gain * Dsp.Gain(-6) : 0, air.Cutoff, .85 + .3 * Math.Min(1, pressure / 800));

        var own = SoundPath.Own(s.AirDensity, s.CameraDistance, s.Interior);
        Set("rcs.jet", s.RcsFiring && !s.Destroyed ? own.Gain * Dsp.Gain(-8) : 0, own.Cutoff * 1.6);
        Set("pump.run", s.Pumping && !s.Destroyed ? own.Gain * Dsp.Gain(-6) : 0, own.Cutoff * 2);
        double low = Dsp.Smoothstep(1800, 30, s.AltitudeTerrain) * Math.Min(1, s.AirDensity / SoundPath.SeaLevelDensity);
        Set("ambient.breeze", s.Interior ? low * .2 : low * (1 - .8 * Math.Min(1, wind * 3)), s.Interior ? 500 : 12000);
        // Water slaps at the hull, which carries it inside as well.
        Set("ambient.water", s.Waves is { } sea && !s.Destroyed ? own.Gain * Dsp.Gain(-9 + 9 * Math.Min(1, sea / 2.5)) * (1 - Dsp.Smoothstep(40, 400, s.CameraDistance)) : 0, own.Cutoff, .92 + .1 * Math.Min(1, (s.Waves ?? 0) / 2.5));
        Set("ambient.cabin", s.Interior && !s.Destroyed ? 1 : 0, 6000);
        return result;
    }
}
