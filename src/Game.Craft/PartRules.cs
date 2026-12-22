using System;
using System.IO;
namespace Game.Craft;
/// <summary>Size-class diameters and definition validation.</summary>
public static class PartRules
{
    public static double Diameter(PartSize size) => size switch { PartSize.XS => .625, PartSize.S => 1.25, PartSize.M => 2.5, PartSize.L => 3.75, PartSize.XL => 5, _ => throw new InvalidDataException("Unknown size.") };
    public static void Validate(PartDefinition p)
    {
        if (p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name) || !Enum.IsDefined(p.Kind) ||
            !Enum.IsDefined(p.Top) || !Enum.IsDefined(p.Bottom) || !Enum.IsDefined(p.Role) || !double.IsFinite(p.DryMassKg) || p.DryMassKg <= 0 ||
            !double.IsFinite(p.FuelKg) || p.FuelKg < 0 || !double.IsFinite(p.ThrustNewtons) || p.ThrustNewtons < 0 || !double.IsFinite(p.ExhaustVelocity) || p.ExhaustVelocity < 0)
            throw new InvalidDataException("Invalid part definition.");
        if (!double.IsFinite(p.SeaLevelThrustFactor) || p.SeaLevelThrustFactor <= 0 || p.SeaLevelThrustFactor > 1 ||
            !double.IsFinite(p.SeaLevelExhaustFactor) || p.SeaLevelExhaustFactor <= 0 || p.SeaLevelExhaustFactor > 1)
            throw new InvalidDataException("Engine pressure factors must lie in (0, 1].");
        if ((p.Kind == PartKind.Engine) != (p.Role != EngineRole.None && p.ThrustNewtons > 0 && p.ExhaustVelocity > 0) ||
            (p.Kind != PartKind.Engine && (p.Role != EngineRole.None || p.ThrustNewtons != 0 || p.ExhaustVelocity != 0)) ||
            (p.Kind == PartKind.Tank ? p.FuelKg <= 0 : p.FuelKg != 0) ||
            (p.Kind == PartKind.Adapter ? p.Top == p.Bottom : p.Top != p.Bottom)) throw new InvalidDataException($"Invalid capabilities: {p.Id}.");
    }
}
