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
        PartKind.Rcs or PartKind.ReactionWheel or PartKind.DockingPort => PartCategory.Control,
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
        PartKind.Structural or PartKind.Decoupler or PartKind.Adapter or PartKind.DockingPort => 7,
        PartKind.SolidBooster => 7, PartKind.Engine => 5, PartKind.SolarPanel or PartKind.Science or PartKind.Antenna => 4, _ => 5,
    };

    /// <summary>Mass with everything but main propellant aboard: monopropellant, ablator and fairing shells included.</summary>
    public static double LoadedMass(PartDefinition d) => d.DryMassKg + d.MonopropellantKg + (d.Ablator?.MassKg ?? 0) + (d.Fairing?.ShellMassKg ?? 0);
    public static int Crew(PartDefinition p) => p.Command?.Crew ?? 0;

    public static void Validate(PartDefinition p)
    {
        if (p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name) || !Enum.IsDefined(p.Kind) ||
            !Enum.IsDefined(p.Top) || !Enum.IsDefined(p.Bottom) || !Enum.IsDefined(p.Role))
            throw new InvalidDataException("Invalid part definition.");
        // Every number has a ceiling far above anything sensible: sizes end up in loops and meshes, the rest in sums that must stay finite.
        Positive(p, "dryMassKg", p.DryMassKg, 1e7); Check(p, "fuelKg", p.FuelKg, 1e8); Check(p, "thrustNewtons", p.ThrustNewtons, 1e10);
        Check(p, "exhaustVelocity", p.ExhaustVelocity, 3e8);
        if (!double.IsFinite(p.SeaLevelThrustFactor) || p.SeaLevelThrustFactor <= 0 || p.SeaLevelThrustFactor > 1 ||
            !double.IsFinite(p.SeaLevelExhaustFactor) || p.SeaLevelExhaustFactor <= 0 || p.SeaLevelExhaustFactor > 1)
            throw new InvalidDataException("Engine pressure factors must lie in (0, 1].");
        bool thrusts = p.ThrustNewtons > 0 && p.ExhaustVelocity > 0;
        if ((p.Kind == PartKind.Engine) != (p.Role != EngineRole.None && thrusts) ||
            (p.Kind == PartKind.SolidBooster ? !thrusts : p.Kind != PartKind.Engine && (p.Role != EngineRole.None || p.ThrustNewtons != 0 || p.ExhaustVelocity != 0)) ||
            (p.Kind is PartKind.Tank or PartKind.SolidBooster ? p.FuelKg <= 0 : p.FuelKg != 0) ||
            (p.Kind == PartKind.Adapter ? p.Top == p.Bottom : p.Top != p.Bottom)) throw new InvalidDataException($"Invalid capabilities: {p.Id}.");
        Check(p, "cost", p.Cost, Money); Check(p, "monopropellantKg", p.MonopropellantKg, 1e7); Check(p, "chargeJoules", p.ChargeJoules, Energy);
        Check(p, "generatorWatts", p.GeneratorWatts, Power);
        Check(p, "topDrag", p.TopDrag, 100); Check(p, "bottomDrag", p.BottomDrag, 100); Size(p, "lengthMeters", p.LengthMeters);
        Size(p, "depthMeters", p.DepthMeters); Size(p, "foldedDepthMeters", p.FoldedDepthMeters);
        Positive(p, "maxTemperatureK", p.MaxTemperatureK, 1e5); Positive(p, "impactSpeed", p.ImpactSpeed, 1e4);
        if (p.Command is { } c)
        {
            Check(p, "command.crew", c.Crew, 1000); Check(p, "command.idleWatts", c.IdleWatts, Power);
            if (p.Kind != PartKind.Command) Fail(p, "only a Command part can have \"command\"");
        }
        if (p.Wheel is { } w) { Positive(p, "wheel.torqueNewtonMeters", w.TorqueNewtonMeters, 1e10); Check(p, "wheel.watts", w.Watts, Power); }
        if (p.Rcs is { } r) { Positive(p, "rcs.thrustNewtons", r.ThrustNewtons, 1e9); Positive(p, "rcs.exhaustVelocity", r.ExhaustVelocity, 3e8); }
        if (p.Parachute is { } u)
        {
            Positive(p, "parachute.dragArea", u.DragArea, 1e6); Positive(p, "parachute.reefedArea", u.ReefedArea, 1e6);
            Check(p, "parachute.fullAltitude", u.FullAltitude, 1e7);
            Check(p, "parachute.minPressure", u.MinPressure, 1e9); Positive(p, "parachute.maxReefedPressure", u.MaxReefedPressure, 1e9);
            Positive(p, "parachute.maxFullPressure", u.MaxFullPressure, 1e9);
            if (u.ReefedArea > u.DragArea) Fail(p, "parachute.reefedArea cannot exceed dragArea");
        }
        if (p.Ablator is { } a)
        {
            Positive(p, "ablator.massKg", a.MassKg, 1e7); Positive(p, "ablator.joulesPerKg", a.JoulesPerKg, 1e12);
            Positive(p, "ablator.temperatureK", a.TemperatureK, 1e5);
        }
        if (p.Fin is { } f)
        {
            Positive(p, "fin.areaSquareMeters", f.AreaSquareMeters, 1e5); Size(p, "fin.spanMeters", f.SpanMeters);
            Check(p, "fin.controlRadians", f.ControlRadians, Math.PI / 2); Positive(p, "fin.liftSlope", f.LiftSlope, 100);
        }
        if (p.Solar is { } s) { Positive(p, "solar.watts", s.Watts, Power); Positive(p, "solar.maxDynamicPressure", s.MaxDynamicPressure, 1e9); }
        if (p.Light is { } l)
        {
            Positive(p, "light.rangeMeters", l.RangeMeters, 1e5); Check(p, "light.watts", l.Watts, Power);
            if (l.Color is { Length: < 3 or > 4 }) Fail(p, "light.color needs three numbers: red, green and blue");
            foreach (double v in l.Color ?? []) Check(p, "light.color", v, 1000);
        }
        if (p.Antenna is { } n) { Positive(p, "antenna.rangeMeters", n.RangeMeters, 1e18); Check(p, "antenna.watts", n.Watts, Power); }
        if (p.Science is { } e)
        {
            Check(p, "science.watts", e.Watts, Power); if (string.IsNullOrWhiteSpace(e.Experiment)) Fail(p, "science.experiment is missing");
        }
        if (p.Fairing is { } g)
        {
            Size(p, "fairing.lengthMeters", g.LengthMeters); Positive(p, "fairing.shellMassKg", g.ShellMassKg, 1e7);
            Check(p, "fairing.radiusMeters", g.RadiusMeters, Largest);
        }
        if (p.Leg is { } j) { Size(p, "leg.reachMeters", j.ReachMeters); Size(p, "leg.dropMeters", j.DropMeters); }
        if (p.Docking is { } o)
        {
            Size(p, "docking.reachMeters", o.ReachMeters); Positive(p, "docking.captureSpeed", o.CaptureSpeed, 1e3);
            if (p.Kind != PartKind.DockingPort) Fail(p, "only a DockingPort part can have \"docking\"");
        }
        if (p.Kind == PartKind.DockingPort && p.Docking is null) Fail(p, "a DockingPort part needs \"docking\"");
        if (p.Kind == PartKind.LandingLeg && p.Leg is null) Fail(p, "a LandingLeg part needs \"leg\"");
        if (p.Kind == PartKind.Fins && p.Fin is null) Fail(p, "a Fins part needs \"fin\"");
        if (p.Kind == PartKind.Parachute && p.Parachute is null) Fail(p, "a Parachute part needs \"parachute\"");
        if (p.Kind == PartKind.Fairing && p.Fairing is null) Fail(p, "a Fairing part needs \"fairing\"");
    }

    /// <summary>Longest a part may be in any direction, metres.</summary>
    public const double Largest = 200;
    private const double Money = 1e12, Energy = 1e15, Power = 1e15;

    private static void Fail(PartDefinition p, string message) => throw new InvalidDataException($"Invalid part {p.Id}: {message}.");
    private static void Check(PartDefinition p, string name, double? value, double most)
    {
        if (value is { } v && !(v >= 0 && v <= most)) Fail(p, $"{name} must be zero or more and at most {most:0.###e0}, not {v:G6}");
    }
    private static void Positive(PartDefinition p, string name, double? value, double most)
    {
        if (value is { } v && !(v > 0 && v <= most)) Fail(p, $"{name} must be greater than zero and at most {most:0.###e0}, not {v:G6}");
    }
    private static void Size(PartDefinition p, string name, double? value)
    {
        if (value is { } v && !(v is >= .001 and <= Largest)) Fail(p, $"{name} must lie between 1 mm and {Largest:0} m, not {v:G6}");
    }
}
