using System;
using System.Text.Json.Serialization;
namespace Game.Craft;

/// <summary>Nominal attachment diameter class, XS through XL.</summary>
public enum PartSize { XS, S, M, L, XL }
/// <summary>What a part looks like and which envelope it has; persisted values are append-only.
/// What it can do comes from its capability records, so a mod part may mix them freely.</summary>
public enum PartKind
{
    Command, Tank, Engine, Decoupler, Adapter, LandingGear, RadialDecoupler,
    NoseCone, Fins, Parachute, HeatShield, Rcs, ReactionWheel, Battery, SolarPanel,
    Light, Antenna, Science, SolidBooster, Fairing, LandingLeg, Structural, DockingPort
}
/// <summary>Engine specialization independent of attachment size.</summary>
public enum EngineRole { None, Starter, Vacuum, HeavyLift }
/// <summary>How a part joins its parent: end to end, on the side of a body, or either.</summary>
public enum PartMount { Stack, Side, Either }
/// <summary>Hangar shelf.</summary>
public enum PartCategory { Command, Tanks, Engines, Staging, Aerodynamics, Control, Power, Recovery, Science, Structure }

/// <summary>Makes a craft controllable. No crew means a probe core, which is dead without charge.</summary>
public sealed record CommandSpec(int Crew = 0, double IdleWatts = 0);
/// <summary>Reaction wheel: torque about each axis, drawing power in proportion to use.</summary>
public sealed record WheelSpec(double TorqueNewtonMeters, double Watts = 0);
/// <summary>Attitude thrusters. Each block can push up, down, sideways and inward.</summary>
public sealed record RcsSpec(double ThrustNewtons, double ExhaustVelocity = 2200);
/// <summary>Canopy. It opens reefed once the air is thick enough and fully below <paramref name="FullAltitude"/>
/// above the ground; too much dynamic pressure at either point tears it off.</summary>
/// <param name="DragArea">Cd·A fully open, m².</param>
/// <param name="ReefedArea">Cd·A while reefed, m².</param>
/// <param name="FullAltitude">Height above ground for full opening, m.</param>
/// <param name="MinPressure">Ambient pressure needed to open at all, atm.</param>
/// <param name="MaxReefedPressure">Dynamic pressure the reefed canopy survives, Pa.</param>
/// <param name="MaxFullPressure">Dynamic pressure the full canopy survives, Pa.</param>
public sealed record ParachuteSpec(double DragArea, double ReefedArea, double FullAltitude,
    double MinPressure, double MaxReefedPressure, double MaxFullPressure);
/// <summary>Sacrificial coating that boils away instead of letting the part heat up.</summary>
public sealed record AblatorSpec(double MassKg, double JoulesPerKg = 1e6, double TemperatureK = 1100);
/// <summary>Lifting surface.</summary>
/// <param name="AreaSquareMeters">Planform area of one surface.</param>
/// <param name="SpanMeters">How far it sticks out.</param>
/// <param name="ControlRadians">Largest deflection; zero for a fixed fin.</param>
/// <param name="LiftSlope">Lift coefficient per radian.</param>
public sealed record FinSpec(double AreaSquareMeters, double SpanMeters, double ControlRadians = 0, double LiftSlope = 3);
/// <summary>Photovoltaics rated at Terra's distance from its star.</summary>
public sealed record SolarSpec(double Watts, bool Tracking = false, bool Deployable = false, double MaxDynamicPressure = 2000);
public sealed record LightSpec(double RangeMeters, double Watts = 0, double[]? Color = null);
public sealed record AntennaSpec(double RangeMeters, double Watts = 0);
/// <summary>An instrument. <paramref name="Experiment"/> is the id campaign content refers to.</summary>
public sealed record ScienceSpec(string Experiment, double Watts = 0, bool SingleUse = false);
/// <summary>A side-mounted leg. The foot rests this far out from, and below, the part's bottom inner corner when deployed.</summary>
public sealed record LegSpec(double ReachMeters, double DropMeters);
/// <summary>Shroud above the part's top port, hiding what is inside from air and heat until jettisoned.</summary>
public sealed record FairingSpec(double LengthMeters, double ShellMassKg, double RadiusMeters = 0);

/// <summary>Latches that hold on to a port of the same size on another craft.</summary>
/// <param name="ReachMeters">How near the two faces must come before the latches take hold.</param>
/// <param name="CaptureSpeed">Fastest closing speed at which they still catch, m/s.</param>
public sealed record DockingSpec(double ReachMeters, double CaptureSpeed = .6);

/// <summary>Immutable catalog specifications in kilograms, newtons, metres, joules and metres per second.</summary>
/// <remarks>The positional members are the original contract; everything below them is optional so that
/// old blueprints load unchanged and content only states what a part actually has.</remarks>
public sealed record PartDefinition(string Id, string Name, PartKind Kind,
    PartSize Top, PartSize Bottom, double DryMassKg, double FuelKg = 0,
    EngineRole Role = EngineRole.None, double ThrustNewtons = 0, double ExhaustVelocity = 0,
    double SeaLevelThrustFactor = 1, double SeaLevelExhaustFactor = 1)
{
    // Catalog card.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Description { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Manufacturer { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Cost { get; init; }
    /// <summary>Hangar shelf; null uses the kind's usual one (<see cref="PartRules.CategoryOf"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public PartCategory? Category { get; init; }

    // Shape and limits. Null means "whatever is usual for this kind and size".
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public PartMount? Mount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? LengthMeters { get; init; }
    /// <summary>How far a side-mounted part sticks out.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? DepthMeters { get; init; }
    /// <summary>Outward extent while folded or under a fairing, when that is less than <see cref="DepthMeters"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? FoldedDepthMeters { get; init; }
    /// <summary>Drag coefficient of an uncovered top or bottom face.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? TopDrag { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? BottomDrag { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? MaxTemperatureK { get; init; }
    /// <summary>Fastest touchdown on this part that does no damage, m/s.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double? ImpactSpeed { get; init; }

    // Stores.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double MonopropellantKg { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double ChargeJoules { get; init; }
    /// <summary>Electricity produced whatever the weather, e.g. by a radioisotope generator.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double GeneratorWatts { get; init; }

    // Capabilities.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public CommandSpec? Command { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public WheelSpec? Wheel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public RcsSpec? Rcs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public ParachuteSpec? Parachute { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public AblatorSpec? Ablator { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public FinSpec? Fin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public SolarSpec? Solar { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public LightSpec? Light { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public AntennaSpec? Antenna { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public ScienceSpec? Science { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public FairingSpec? Fairing { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public LegSpec? Leg { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public DockingSpec? Docking { get; init; }

    /// <summary>Liquid engine or solid motor.</summary>
    [JsonIgnore] public bool HasEngine => Kind is PartKind.Engine or PartKind.SolidBooster;
    [JsonIgnore] public bool IsSolid => Kind == PartKind.SolidBooster;
    [JsonIgnore] public bool IsSeparator => Kind is PartKind.Decoupler or PartKind.RadialDecoupler;
    [JsonIgnore] public bool IsCommand => Kind == PartKind.Command;

    // Definitions key mesh caches every frame; the id alone is a good enough hash.
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
}
