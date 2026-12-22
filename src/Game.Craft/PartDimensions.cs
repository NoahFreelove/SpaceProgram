using System;

namespace Game.Craft;

// Shared physical envelope for ports, mass approximation and procedural models.
/// <summary>Shared physical envelope for ports, mass approximation and models.</summary>
public static class PartDimensions
{
    public static double Height(PartDefinition part)
    {
        double diameter = Math.Max(PartRules.Diameter(part.Top), PartRules.Diameter(part.Bottom));
        return diameter * (part.Kind switch {
            PartKind.Command => .9, PartKind.Tank => 1.6,
            PartKind.Engine => part.Role switch { EngineRole.Vacuum => 1.25, EngineRole.HeavyLift => .85, _ => .9 },
            PartKind.Decoupler or PartKind.RadialDecoupler => .18, PartKind.Adapter => .6, PartKind.LandingGear => .6,
            _ => throw new ArgumentOutOfRangeException(nameof(part)) });
    }
}
