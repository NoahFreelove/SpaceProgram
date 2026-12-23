using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

/// <summary>Where a new flight begins.</summary>
public enum LaunchKind { Pad, Orbit, Descent }

/// <summary>What the stability system is trying to do with the craft's nose (+Y).</summary>
public enum SasMode { Off, Hold, Prograde, Retrograde, Normal, AntiNormal, RadialOut, RadialIn, Maneuver, Target, AntiTarget,
    /// <summary>Turns the chosen docking port to face the one it is meant for, square and level.</summary>
    Dock,
    /// <summary>Keeps the nose at an angle above the horizon and a course on the compass, for the programs on the craft's computer.</summary>
    Course }

/// <summary>Velocity frame shown on the navball and used by the prograde family of SAS modes.</summary>
public enum SpeedFrame { Surface, Orbit, Target }

/// <summary>Damaged craft have lost something but still fly; destroyed ones have lost everything that could fly them.</summary>
public enum HullCondition { Intact, Damaged, Destroyed }

/// <summary>What the craft is doing, in the terms missions and science use.</summary>
public enum FlightSituation { Prelaunch, Landed, Splashed, Flying, SubOrbital, Orbiting, Escaping }

/// <summary>Whether opening the parachutes now is wise.</summary>
public enum ChuteSafety
{
    None,
    /// <summary>Too thin to inflate; it will wait.</summary>
    Waiting,
    Safe,
    /// <summary>Close to the cloth's limit.</summary>
    Risky,
    /// <summary>It would tear off.</summary>
    Unsafe,
}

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
    /// <summary>For <see cref="SasMode.Course"/>: degrees above the horizon, and on the compass.</summary>
    public double CoursePitch { get; set; }
    public double CourseHeading { get; set; }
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
    PartFailed, Message,
    Splashdown, ChuteTorn, WarpLimited, PowerLost, PowerRestored, StageActivated, CraftSwitched, DebrisRemoved,
    TippedOver, StructuralFailure, FairingJettisoned, PanelsDeployed, PanelsRetracted, PropellantLow, CraftRemoved, Overstressed,
    Collision, PortsCaught, Docked, Undocked, StoresMoved, Blast, WorldsClosing, WorldsCollided
}

/// <param name="Magnitude">Kind-specific strength, e.g. touchdown m/s, stage mass in kg, or the m/s at which a craft was lost.</param>
/// <param name="Position">Parent-relative position in metres when known.</param>
/// <param name="Data">Machine-readable detail: a part id, a body name or an experiment id, depending on the kind.</param>
public sealed record FlightEvent(FlightEventKind Kind, double TimeSeconds, string Subject, string Message,
    double Magnitude = 0, Vec3d? Position = null, string? Data = null);

/// <summary>Live output of one engine, for plumes, light and sound.</summary>
/// <param name="Position">Nozzle-part origin in craft-local metres.</param>
/// <param name="Direction">Thrust direction in craft-local axes (exhaust goes the other way).</param>
public readonly record struct EngineReadout(InstalledPart Part, Vec3d Position, Vec3d Direction, double Throttle, double ThrustNewtons);

/// <summary>One firing thruster jet, for puffs and hiss.</summary>
/// <param name="Position">Jet origin in craft-local metres.</param>
/// <param name="Direction">Push on the craft in craft-local axes (gas goes the other way).</param>
/// <param name="Strength">[0, 1].</param>
public readonly record struct RcsReadout(InstalledPart Part, Vec3d Position, Vec3d Direction, double Strength);

/// <summary>A flyable or discarded vehicle in the session.</summary>
public sealed class FlightCraft(string vesselName, CraftLoadout loadout, bool isDebris)
{
    public string VesselName { get; internal set; } = vesselName;
    internal Vessel Vessel { get; init; } = null!;
    public CraftLoadout Loadout { get; internal set; } = loadout;
    public bool IsDebris { get; internal set; } = isDebris;
    public HullCondition Condition { get; internal set; }
    public bool GearDeployed { get; internal set; } = true;
    /// <summary>Refreshed every powered tick; empty when nothing is burning.</summary>
    public IReadOnlyList<EngineReadout> Engines { get; internal set; } = [];
    /// <summary>Refreshed every steered tick; empty when no thruster is firing.</summary>
    public IReadOnlyList<RcsReadout> Jets { get; internal set; } = [];
    /// <summary>Whether anything aboard can act on commands: a crew, or a probe core with power.</summary>
    public bool HasControl { get; internal set; } = true;
    /// <summary>Held down on the pad; released by the first thrust that can lift it.</summary>
    public bool Clamped { get; internal set; }
    /// <summary>Resting in water.</summary>
    public bool Afloat { get; internal set; }

    // Rule state carried between ticks and through saves.
    internal bool Settled, WasInAir, ReachedOrbit, HotWarned, StressWarned, Ignited; internal int SettleTicks;
    /// <summary>Touching a craft that stands on the ground: slow since, lying still since and last touched at (ticks), and the hardest knock, m/s.</summary>
    internal Contact? Touch; internal sealed record Contact(long Slow, long Still, long Last, double Speed);
    /// <summary>Topple rate as a rotation vector in the ground's rotating frame, rad/s.</summary>
    internal Vec3d Topple;
    /// <summary>Unit direction to the star in inertial axes and the light reaching the craft, 1 = full sun at the home world.</summary>
    internal Vec3d SunDirection = Vec3d.UnitX; internal double Sunlight;
    /// <summary>The same for every further sun that can be seen, where there are several.</summary>
    internal SunSeen[] MoreSuns = [];
    internal IReadOnlyList<PlannedManeuver> StoredPlan = [];
}

/// <summary>A sun as a craft sees it: unit direction in inertial axes, and its light, 1 being what solar panels are rated for.</summary>
public readonly record struct SunSeen(Vec3d Direction, double Light);

/// <summary>The target as seen from the craft; everything needed to steer an approach.</summary>
/// <param name="RelativePosition">Target minus craft, inertial axes, metres.</param>
/// <param name="RelativeVelocity">Craft minus target, inertial axes, m/s: point against it to stop.</param>
/// <param name="OffsetBody">Target position in the craft's own axes (nose +Y).</param>
/// <param name="DriftBody">Craft velocity relative to the target in the craft's own axes.</param>
/// <param name="ClosingSpeed">Positive while getting nearer.</param>
/// <param name="ClosestApproachSeconds">When a straight-line drift passes closest; zero if it already has.</param>
public sealed record ApproachReadout(string Name, bool IsCraft, Vec3d RelativePosition, Vec3d RelativeVelocity, Vec3d OffsetBody, Vec3d DriftBody,
    double Distance, double ClosingSpeed, double ClosestApproachSeconds, double ClosestApproachDistance, QuatD? Orientation);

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
    /// <summary>Radar height: from the lowest point of the craft down to the ground or water directly below, so it reads zero at touchdown.</summary>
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
    /// <summary>Compass bearing of the nose, 90 is east. For a craft standing upright, the bearing it leans to when it is steered right.</summary>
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

    public FlightSituation Situation { get; init; }
    public bool HasControl { get; init; } = true;
    /// <summary>Angle between the nose and the airflow, degrees; zero without air.</summary>
    public double AngleOfAttackDegrees { get; init; }
    /// <summary>How far the centre of pressure trails the centre of mass, metres. Negative wants to flip.</summary>
    public double StabilityMargin { get; init; }
    /// <summary>Aerodynamic and g load as a share of what the joints take; 1 breaks something.</summary>
    public double Stress { get; init; }
    /// <summary>Outward pull at the ends of a spinning craft, g. Part of <see cref="Stress"/>.</summary>
    public double SpinLoad { get; init; }
    /// <summary>Hottest part and its temperature as a share of its limit; 1 destroys it.</summary>
    public double HottestTemperatureK { get; init; }
    public double HeatLoad { get; init; }
    public string HottestPart { get; init; } = "";
    public double AblatorKg { get; init; }
    public double AblatorCapacityKg { get; init; }
    public double ChargeJoules { get; init; }
    public double ChargeCapacityJoules { get; init; }
    /// <summary>Net electrical balance, watts; negative while the batteries drain.</summary>
    public double PowerWatts { get; init; }
    /// <summary>Light on the craft: 1 in full sun at the home world, 0 in shadow.</summary>
    public double Sunlight { get; init; }
    public bool LightsOn { get; init; }
    /// <summary>Whether an antenna aboard reaches the home world.</summary>
    public bool Connected { get; init; }
    public double MonopropellantKg { get; init; }
    public double MonopropellantCapacityKg { get; init; }
    public ChuteSafety Chutes { get; init; }
    /// <summary>Seconds of burn left in the current stage at full throttle.</summary>
    public double StageBurnSeconds { get; init; }
    /// <summary>Whatever is burning now followed by every stage still to come.</summary>
    public IReadOnlyList<StageStats> Stages { get; init; } = [];
    public ApproachReadout? Target { get; init; }
    /// <summary>Set while a craft within 10 km is targeted and both have a port that fits.</summary>
    public DockingReadout? Docking { get; init; }
}
