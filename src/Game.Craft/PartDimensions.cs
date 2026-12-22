using System;

namespace Game.Craft;

/// <summary>Shared physical envelope for ports, mass approximation, drag and procedural models.</summary>
/// <remarks>
/// Local frame: +Y is the stack axis, y = 0 the bottom port and y = Height the top port.
/// A stack part is centred on the axis. A side-mounted part has x = 0 on its parent's skin,
/// +X pointing outward and +Z along the parent's circumference.
/// </remarks>
public static class PartDimensions
{
    public static double Radius(PartDefinition part) => Math.Max(PartRules.Diameter(part.Top), PartRules.Diameter(part.Bottom)) / 2;

    public static double Height(PartDefinition part)
    {
        if (part.LengthMeters is { } length) return length;
        double diameter = 2 * Radius(part);
        return diameter * (part.Kind switch {
            PartKind.Command => .9, PartKind.Tank => 1.6,
            PartKind.Engine => part.Role switch { EngineRole.Vacuum => 1.25, EngineRole.HeavyLift => .85, _ => .9 },
            PartKind.Decoupler or PartKind.RadialDecoupler => .18, PartKind.Adapter => .6, PartKind.LandingGear => .6,
            PartKind.NoseCone => 1.1, PartKind.Fins => .9, PartKind.Parachute => .35, PartKind.HeatShield => .12, PartKind.Rcs => .2,
            PartKind.ReactionWheel or PartKind.Battery => .18, PartKind.SolarPanel => .5, PartKind.Light => .12, PartKind.Antenna => .6,
            PartKind.Science => .3, PartKind.SolidBooster => 5, PartKind.Fairing => .2, PartKind.LandingLeg => .8, PartKind.Structural => 1,
            PartKind.DockingPort => .24,
            _ => throw new ArgumentOutOfRangeException(nameof(part)) });
    }

    /// <summary>True for parts drawn and weighed as something stuck to a wall rather than a body on the axis.</summary>
    public static bool IsSurfacePart(PartDefinition part) => part.Kind != PartKind.RadialDecoupler && PartRules.MountOf(part) == PartMount.Side;

    /// <summary>Outward extent of a side-mounted part.</summary>
    public static double Depth(PartDefinition part) => part.DepthMeters ?? part.Fin?.SpanMeters
        ?? 2 * Radius(part) * (part.Kind switch { PartKind.SolarPanel => 2, PartKind.LandingLeg => .5, PartKind.Parachute => .3, _ => .15 });

    /// <summary>Outward extent of a side-mounted part before it opens.</summary>
    public static double FoldedDepth(PartDefinition part) => part.FoldedDepthMeters ?? Depth(part);

    /// <summary>Inner and outer radius of a closed fairing's shell; it may bulge beyond its base.</summary>
    public static double ShellRadius(PartDefinition part) => Math.Max(Radius(part), part.Fairing?.RadiusMeters ?? 0);

    /// <summary>Gap between a parent's skin and the axis of a part mounted on it.</summary>
    public static double StandOff(PartDefinition part) =>
        part.Kind == PartKind.RadialDecoupler ? .05 : IsSurfacePart(part) ? 0 : Radius(part);

    /// <summary>Skin radius at a height above the bottom port; bodies taper linearly between ports.</summary>
    public static double SkinRadius(PartDefinition part, double y)
    {
        double bottom = PartRules.Diameter(part.Bottom) / 2, top = PartRules.Diameter(part.Top) / 2;
        // Capsules and nose cones narrow although both ports carry the nominal size; probe cores are flat discs.
        if (part.Kind == PartKind.Command && Height(part) > .6 * bottom * 2) top = bottom * .4;
        if (part.Kind == PartKind.NoseCone) top = bottom * .1;
        return bottom + (top - bottom) * Math.Clamp(y / Height(part), 0, 1);
    }
}
