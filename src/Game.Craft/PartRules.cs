using System;
using System.IO;
namespace Game.Craft;
/// <summary>Size-class diameters, per-kind defaults and definition validation.</summary>
public static class PartRules
{
    public static double Diameter(PartSize size) => size switch { PartSize.XS => .625, PartSize.S => 1.25, PartSize.M => 2.5, PartSize.L => 3.75, PartSize.XL => 5, _ => throw new InvalidDataException("Unknown size.") };

    public static PartMount MountOf(PartDefinition p) => p.Mount ?? p.Kind switch
    {
        PartKind.RadialDecoupler or PartKind.Fins or PartKind.Rcs or PartKind.SolarPanel or PartKind.Light
            or PartKind.Antenna or PartKind.Science or PartKind.LandingLeg => PartMount.Side,
        PartKind.Tank or PartKind.SolidBooster or PartKind.Structural => PartMount.Either,
        _ => PartMount.Stack,
    };
    public static bool CanStack(PartDefinition p) => MountOf(p) != PartMount.Side;
    public static bool CanMountOnSide(PartDefinition p) => MountOf(p) != PartMount.Stack;

    /// <summary>Whether something can be stacked on this port.</summary>
    public static bool HasPort(PartDefinition p, bool top) => CanStack(p) && (top
        ? p.Kind is not (PartKind.NoseCone or PartKind.Parachute)
        : true);

    /// <summary>Whether other parts can be fixed to this part's side.</summary>
    public static bool AcceptsSideParts(PartDefinition p) => p.Kind == PartKind.RadialDecoupler || (CanStack(p) &&
        p.Kind is not (PartKind.Engine or PartKind.Decoupler or PartKind.Parachute or PartKind.HeatShield or PartKind.Fairing));

    public static PartCategory CategoryOf(PartDefinition p) => p.Category ?? p.Kind switch
    {
        PartKind.Command => PartCategory.Command, PartKind.Tank => PartCategory.Tanks,
        PartKind.Engine or PartKind.SolidBooster => PartCategory.Engines,
        PartKind.Decoupler or PartKind.RadialDecoupler or PartKind.Fairing => PartCategory.Staging,
        PartKind.NoseCone or PartKind.Fins => PartCategory.Aerodynamics,
        PartKind.Rcs or PartKind.ReactionWheel => PartCategory.Control,
        PartKind.Battery or PartKind.SolarPanel => PartCategory.Power,
        PartKind.Parachute or PartKind.HeatShield or PartKind.LandingGear or PartKind.LandingLeg => PartCategory.Recovery,
        PartKind.Antenna or PartKind.Science => PartCategory.Science,
        _ => PartCategory.Structure,
    };

    public static double MaxTemperature(PartDefinition p) => p.MaxTemperatureK ?? p.Kind switch
    {
        PartKind.HeatShield => 1900, PartKind.Engine or PartKind.SolidBooster => 1700, PartKind.NoseCone => 1500, PartKind.Fins => 1450,
        PartKind.Command => 1250, PartKind.SolarPanel => 1100, PartKind.Science or PartKind.Antenna or PartKind.Light => 1100,
        _ => 1300,
    };

    public static double ImpactSpeed(PartDefinition p) => p.ImpactSpeed ?? p.Kind switch
    {
        PartKind.LandingGear or PartKind.LandingLeg => 10, PartKind.Command or PartKind.HeatShield => 9,
        PartKind.Structural or PartKind.Decoupler or PartKind.Adapter => 7,
        PartKind.SolidBooster => 7, PartKind.Engine => 5, PartKind.SolarPanel or PartKind.Science or PartKind.Antenna => 4, _ => 5,
    };

    /// <summary>Mass with everything but main propellant aboard: monopropellant, ablator and fairing shells included.</summary>
    public static double LoadedMass(PartDefinition d) => d.DryMassKg + d.MonopropellantKg + (d.Ablator?.MassKg ?? 0) + (d.Fairing?.ShellMassKg ?? 0);
    public static int Crew(PartDefinition p) => p.Command?.Crew ?? 0;

    public static void Validate(PartDefinition p)
    {
        if (p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name) || !Enum.IsDefined(p.Kind) ||
            !Enum.IsDefined(p.Top) || !Enum.IsDefined(p.Bottom) || !Enum.IsDefined(p.Role) || !double.IsFinite(p.DryMassKg) || p.DryMassKg <= 0 ||
            !double.IsFinite(p.FuelKg) || p.FuelKg < 0 || !double.IsFinite(p.ThrustNewtons) || p.ThrustNewtons < 0 || !double.IsFinite(p.ExhaustVelocity) || p.ExhaustVelocity < 0)
            throw new InvalidDataException("Invalid part definition.");
        if (!double.IsFinite(p.SeaLevelThrustFactor) || p.SeaLevelThrustFactor <= 0 || p.SeaLevelThrustFactor > 1 ||
            !double.IsFinite(p.SeaLevelExhaustFactor) || p.SeaLevelExhaustFactor <= 0 || p.SeaLevelExhaustFactor > 1)
            throw new InvalidDataException("Engine pressure factors must lie in (0, 1].");
        bool thrusts = p.ThrustNewtons > 0 && p.ExhaustVelocity > 0;
        if ((p.Kind == PartKind.Engine) != (p.Role != EngineRole.None && thrusts) ||
            (p.Kind == PartKind.SolidBooster ? !thrusts : p.Kind != PartKind.Engine && (p.Role != EngineRole.None || p.ThrustNewtons != 0 || p.ExhaustVelocity != 0)) ||
            (p.Kind is PartKind.Tank or PartKind.SolidBooster ? p.FuelKg <= 0 : p.FuelKg != 0) ||
            (p.Kind == PartKind.Adapter ? p.Top == p.Bottom : p.Top != p.Bottom)) throw new InvalidDataException($"Invalid capabilities: {p.Id}.");
        Check(p, "cost", p.Cost); Check(p, "monopropellantKg", p.MonopropellantKg); Check(p, "chargeJoules", p.ChargeJoules); Check(p, "generatorWatts", p.GeneratorWatts);
        Check(p, "topDrag", p.TopDrag); Check(p, "bottomDrag", p.BottomDrag);
        Positive(p, "lengthMeters", p.LengthMeters); Positive(p, "depthMeters", p.DepthMeters); Positive(p, "foldedDepthMeters", p.FoldedDepthMeters); Positive(p, "maxTemperatureK", p.MaxTemperatureK); Positive(p, "impactSpeed", p.ImpactSpeed);
        if (p.Command is { } c) { Check(p, "command.crew", c.Crew); Check(p, "command.idleWatts", c.IdleWatts); if (p.Kind != PartKind.Command) Fail(p, "only a Command part can have \"command\""); }
        if (p.Wheel is { } w) { Positive(p, "wheel.torqueNewtonMeters", w.TorqueNewtonMeters); Check(p, "wheel.watts", w.Watts); }
        if (p.Rcs is { } r) { Positive(p, "rcs.thrustNewtons", r.ThrustNewtons); Positive(p, "rcs.exhaustVelocity", r.ExhaustVelocity); }
        if (p.Parachute is { } u)
        {
            Positive(p, "parachute.dragArea", u.DragArea); Positive(p, "parachute.reefedArea", u.ReefedArea); Check(p, "parachute.fullAltitude", u.FullAltitude);
            Check(p, "parachute.minPressure", u.MinPressure); Positive(p, "parachute.maxReefedPressure", u.MaxReefedPressure); Positive(p, "parachute.maxFullPressure", u.MaxFullPressure);
            if (u.ReefedArea > u.DragArea) Fail(p, "parachute.reefedArea cannot exceed dragArea");
        }
        if (p.Ablator is { } a) { Positive(p, "ablator.massKg", a.MassKg); Positive(p, "ablator.joulesPerKg", a.JoulesPerKg); Positive(p, "ablator.temperatureK", a.TemperatureK); }
        if (p.Fin is { } f) { Positive(p, "fin.areaSquareMeters", f.AreaSquareMeters); Positive(p, "fin.spanMeters", f.SpanMeters); Check(p, "fin.controlRadians", f.ControlRadians); Positive(p, "fin.liftSlope", f.LiftSlope); }
        if (p.Solar is { } s) { Positive(p, "solar.watts", s.Watts); Positive(p, "solar.maxDynamicPressure", s.MaxDynamicPressure); }
        if (p.Light is { } l) { Positive(p, "light.rangeMeters", l.RangeMeters); Check(p, "light.watts", l.Watts); }
        if (p.Antenna is { } n) { Positive(p, "antenna.rangeMeters", n.RangeMeters); Check(p, "antenna.watts", n.Watts); }
        if (p.Science is { } e) { Check(p, "science.watts", e.Watts); if (string.IsNullOrWhiteSpace(e.Experiment)) Fail(p, "science.experiment is missing"); }
        if (p.Fairing is { } g) { Positive(p, "fairing.lengthMeters", g.LengthMeters); Positive(p, "fairing.shellMassKg", g.ShellMassKg); Check(p, "fairing.radiusMeters", g.RadiusMeters); }
        if (p.Leg is { } j) { Positive(p, "leg.reachMeters", j.ReachMeters); Positive(p, "leg.dropMeters", j.DropMeters); }
        if (p.Kind == PartKind.LandingLeg && p.Leg is null) Fail(p, "a LandingLeg part needs \"leg\"");
        if (p.Kind == PartKind.Fins && p.Fin is null) Fail(p, "a Fins part needs \"fin\"");
        if (p.Kind == PartKind.Parachute && p.Parachute is null) Fail(p, "a Parachute part needs \"parachute\"");
        if (p.Kind == PartKind.Fairing && p.Fairing is null) Fail(p, "a Fairing part needs \"fairing\"");
    }

    private static void Fail(PartDefinition p, string message) => throw new InvalidDataException($"Invalid part {p.Id}: {message}.");
    private static void Check(PartDefinition p, string name, double? value) { if (value is { } v && (!double.IsFinite(v) || v < 0)) Fail(p, $"{name} must be zero or more"); }
    private static void Positive(PartDefinition p, string name, double? value) { if (value is { } v && (!double.IsFinite(v) || v <= 0)) Fail(p, $"{name} must be greater than zero"); }
}
