using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

/// <summary>Where a new flight begins.</summary>
public enum LaunchKind { Pad, Orbit, Descent }

/// <summary>What the stability system is trying to do with the craft's nose (+Y).</summary>
public enum SasMode { Off, Hold, Prograde, Retrograde, Normal, AntiNormal, RadialOut, RadialIn, Maneuver, Target, AntiTarget }

/// <summary>Velocity frame shown on the navball and used by the prograde family of SAS modes.</summary>
public enum SpeedFrame { Surface, Orbit, Target }

public enum HullCondition { Intact, Damaged, Destroyed }

/// <summary>Pilot input. The client writes it; the session reads it on the next tick.</summary>
public sealed class FlightControls
{
    /// <summary>Body-axis rotation commands in [-1, 1]: pitch about +X, yaw about +Z, roll about +Y.</summary>
    public double Pitch { get; set; }
    public double Yaw { get; set; }
    public double Roll { get; set; }
    /// <summary>Main throttle in [0, 1].</summary>
    public double Throttle { get; set; }
    public SasMode Sas { get; set; } = SasMode.Hold;
    public SpeedFrame Frame { get; set; } = SpeedFrame.Surface;
    public bool Rcs { get; set; }
    /// <summary>RCS translation in body axes, [-1, 1] each.</summary>
    public Vec3d Translate { get; set; }
    public bool Gear { get; set; } = true;
    public bool Lights { get; set; }
    public bool HasRotationInput => Pitch != 0 || Yaw != 0 || Roll != 0;
}

/// <summary>Everything that happened which sound, effects, story or UI may react to.</summary>
public enum FlightEventKind
{
    Ignition, Shutdown, Flameout, StageSeparated, Liftoff, Touchdown, Damaged, Destroyed,
    GearDeployed, GearRetracted, ParachuteDeployed, Overheating, EnteredAtmosphere, LeftAtmosphere,
    BodyChanged, OrbitReached, BodyImpact, WorldEvent, ManeuverComplete, WarpChanged, ScienceCollected,
    PartFailed, Message
}

/// <param name="Magnitude">Kind-specific strength, e.g. touchdown m/s or stage mass in kg.</param>
/// <param name="Position">Parent-relative position in metres when known.</param>
public sealed record FlightEvent(FlightEventKind Kind, double TimeSeconds, string Subject, string Message,
    double Magnitude = 0, Vec3d? Position = null);

/// <summary>Live output of one engine, for plumes, light and sound.</summary>
/// <param name="Position">Nozzle-part origin in craft-local metres.</param>
/// <param name="Direction">Thrust direction in craft-local axes (exhaust goes the other way).</param>
public readonly record struct EngineReadout(InstalledPart Part, Vec3d Position, Vec3d Direction, double Throttle, double ThrustNewtons);

/// <summary>A flyable or discarded vehicle in the session.</summary>
public sealed class FlightCraft(string vesselName, CraftLoadout loadout, bool isDebris)
{
    public string VesselName { get; } = vesselName;
    public CraftLoadout Loadout { get; internal set; } = loadout;
    public bool IsDebris { get; internal set; } = isDebris;
    public HullCondition Condition { get; internal set; }
    public bool GearDeployed { get; internal set; } = true;
    /// <summary>Refreshed every powered tick; empty when nothing is burning.</summary>
    public IReadOnlyList<EngineReadout> Engines { get; internal set; } = [];
}

/// <summary>Shape of the current osculating orbit; altitudes are above the datum radius.</summary>
public sealed record OrbitSummary(OrbitalElements Elements, double PeriapsisAltitude, double ApoapsisAltitude,
    double Eccentricity, double InclinationRadians, double PeriodSeconds, double TimeToPeriapsis, double TimeToApoapsis);

/// <summary>One coherent snapshot of the active craft, rebuilt once per tick. The HUD, audio,
/// effects and missions all read this instead of each deriving their own numbers.</summary>
public sealed record FlightTelemetry
{
    public double TimeSeconds { get; init; }
    public string VesselName { get; init; } = "";
    public string BodyName { get; init; } = "";
    public VesselMode Mode { get; init; }
    public HullCondition Condition { get; init; }
    public double AltitudeDatum { get; init; }
    /// <summary>Height of the lowest hull point's origin above the terrain directly below.</summary>
    public double AltitudeTerrain { get; init; }
    public double VerticalSpeed { get; init; }
    public double HorizontalSpeed { get; init; }
    public double SurfaceSpeed { get; init; }
    public double OrbitalSpeed { get; init; }
    public double MassKg { get; init; }
    public double Throttle { get; init; }
    public double ThrustNewtons { get; init; }
    public double MaxThrustNewtons { get; init; }
    public double ThrustToWeight { get; init; }
    /// <summary>Felt acceleration in standard g (thrust, drag and ground reaction, not gravity).</summary>
    public double GForce { get; init; }
    /// <summary>Ambient pressure in Terra sea-level atmospheres.</summary>
    public double PressureAtm { get; init; }
    public double AirDensity { get; init; }
    public double Mach { get; init; }
    public double DynamicPressure { get; init; }
    public double HeatFlux { get; init; }
    public double PitchDegrees { get; init; }
    public double HeadingDegrees { get; init; }
    public double RollDegrees { get; init; }
    public double StageFuelKg { get; init; }
    public double StageFuelCapacityKg { get; init; }
    public double FuelKg { get; init; }
    public double FuelCapacityKg { get; init; }
    public double StageDeltaV { get; init; }
    public double TotalDeltaV { get; init; }
    public OrbitSummary? Orbit { get; init; }
    /// <summary>Body-to-inertial attitude; the craft's nose is +Y.</summary>
    public QuatD Orientation { get; init; } = QuatD.Identity;
    public Vec3d AngularVelocityBody { get; init; }
    /// <summary>Parent-relative state.</summary>
    public Vec3d Position { get; init; }
    public Vec3d Velocity { get; init; }
    /// <summary>Velocity relative to the rotating surface (and air).</summary>
    public Vec3d SurfaceVelocity { get; init; }
    /// <summary>Local horizon frame, inertial axes.</summary>
    public Vec3d Up { get; init; } = Vec3d.UnitY;
    public Vec3d North { get; init; } = Vec3d.UnitY;
    public Vec3d East { get; init; } = Vec3d.UnitX;
    public double LatitudeDegrees { get; init; }
    public double LongitudeDegrees { get; init; }
}
