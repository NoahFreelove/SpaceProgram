using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.Client.Ui;
using Game.Craft;

namespace Game.Client.Screens.Hangar;

/// <summary>What there is to say about a part, in words and numbers for its card.</summary>
internal static class PartFacts
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private const double StandardGravity = 9.80665;

    internal static string Name(PartCategory category) => category switch
    {
        PartCategory.Command => "Command", PartCategory.Tanks => "Fuel tanks", PartCategory.Engines => "Engines", PartCategory.Staging => "Separation",
        PartCategory.Aerodynamics => "Aerodynamics", PartCategory.Control => "Steering", PartCategory.Power => "Power", PartCategory.Recovery => "Landing",
        PartCategory.Science => "Science and radio", _ => "Structure",
    };

    internal static double SpecificImpulse(double exhaustVelocity) => exhaustVelocity / StandardGravity;
    internal static string Force(double newtons) => newtons >= 999_500 ? (newtons / 1e6).ToString("0.00", Culture) + " MN"
        : (newtons / 1000).ToString(newtons < 9950 ? "0.0" : "N0", Culture) + " kN";
    internal static string Energy(double joules) => joules >= 999_500 ? (joules / 1e6).ToString("0.#", Culture) + " MJ"
        : (joules / 1000).ToString("N0", Culture) + " kJ";
    internal static string Power(double watts) => watts >= 999.5 ? (watts / 1000).ToString("0.#", Culture) + " kW" : watts.ToString("0.#", Culture) + " W";
    internal static string Money(double amount) => amount.ToString("N0", Culture);
    internal static string Metres(double m) => m.ToString(m < 9.995 ? "0.0#" : "0.0", Culture) + " m";
    internal static double WetMass(PartDefinition p) => PartRules.LoadedMass(p) + p.FuelKg;
    internal static PartSize Size(PartDefinition p) => p.Bottom > p.Top ? p.Bottom : p.Top;

    /// <summary>The one number that decides whether this is the part you want.</summary>
    internal static string KeyFigure(PartDefinition p)
    {
        if (p.HasEngine) return $"{Force(p.ThrustNewtons)}, {SpecificImpulse(p.ExhaustVelocity):N0} s";
        if (p.Command is { } command) return command.Crew switch { 0 => "Flies itself", 1 => "1 seat", _ => $"{command.Crew} seats" };
        if (p.Kind == PartKind.Tank) return Format.Mass(p.FuelKg) + " of fuel";
        if (p.Parachute is { } chute) return $"{chute.DragArea:N0} m² open";
        if (p.Fairing is { } fairing) return $"{Metres(fairing.LengthMeters)} of room";
        if (p.Fin is { } fin) return $"{fin.AreaSquareMeters:0.##} m²";
        if (p.Rcs is { } rcs) return Force(rcs.ThrustNewtons) + " jets";
        if (p.Wheel is { } wheel) return $"{wheel.TorqueNewtonMeter() / 1000:0.#} kN·m";
        if (p.MonopropellantKg > 0) return Format.Mass(p.MonopropellantKg) + " for jets";
        if (p.Solar is { } solar) return Power(solar.Watts);
        if (p.GeneratorWatts > 0) return Power(p.GeneratorWatts) + ", always";
        if (p.ChargeJoules > 0) return Energy(p.ChargeJoules);
        if (p.Ablator is { } ablator) return Format.Mass(ablator.MassKg) + " ablator";
        if (p.Antenna is { } antenna) return "Reaches " + Format.Distance(antenna.RangeMeters);
        if (p.Light is { } light) return "Lights " + Metres(light.RangeMeters);
        if (p.Docking is not null) return $"Takes size {p.Top}";
        if (p.Kind == PartKind.Adapter) return $"{p.Top} to {p.Bottom}";
        if (p.IsSeparator) return p.Kind == PartKind.RadialDecoupler ? "Drops sideways" : "Splits the stack";
        if (p.Kind is PartKind.LandingLeg or PartKind.LandingGear) return $"Lands at {PartRules.ImpactSpeed(p):0} m/s";
        return p.Science is not null ? "Experiment" : Metres(PartDimensions.Height(p)) + " long";
    }
    private static double TorqueNewtonMeter(this WheelSpec w) => w.TorqueNewtonMeters;

    /// <summary>Everything else, for the detail card.</summary>
    internal static IReadOnlyList<(string Label, string Value)> Details(PartDefinition p)
    {
        var rows = new List<(string, string)>(); void Add(string label, string value) => rows.Add((label, value));
        double wet = WetMass(p); Add("Mass", wet - p.DryMassKg > 1 ? $"{Format.Mass(wet)} full, {Format.Mass(p.DryMassKg)} empty" : Format.Mass(wet));
        bool side = PartDimensions.IsSurfacePart(p); double height = PartDimensions.Height(p), width = PartDimensions.Radius(p) * 2;
        Add("Size", side ? $"{Metres(height)} tall, sticks out {Metres(PartDimensions.FoldedDepth(p))}" : p.Top == p.Bottom
            ? $"{Metres(height)} by {Metres(width)}, size {p.Top}" : $"{Metres(height)}, {p.Top} on top and {p.Bottom} below");
        if (p.HasEngine)
        {
            Add("Thrust", $"{Force(p.ThrustNewtons * p.SeaLevelThrustFactor)} at sea level, {Force(p.ThrustNewtons)} in vacuum");
            Add("Efficiency", $"{SpecificImpulse(p.ExhaustVelocity * p.SeaLevelExhaustFactor):N0} s at sea level, {SpecificImpulse(p.ExhaustVelocity):N0} s in vacuum");
            double flow = p.ThrustNewtons / Math.Max(1, p.ExhaustVelocity);
            Add(p.IsSolid ? "Burns for" : "Fuel flow", p.IsSolid ? $"{p.FuelKg / flow:N0} s, and cannot be stopped" : $"{flow:N0} kg/s");
        }
        if (p.Command is { } command)
        {
            Add("Seats", command.Crew == 0 ? "None" : command.Crew.ToString(Culture));
            if (command.IdleWatts > 0) Add("Needs", Power(command.IdleWatts) + " to stay awake");
        }
        if (p.Wheel is { } wheel) Add("Turning force", $"{wheel.TorqueNewtonMeters / 1000:0.##} kN·m");
        if (p.Rcs is { } rcs) Add("Jets", $"{Force(rcs.ThrustNewtons)}, {SpecificImpulse(rcs.ExhaustVelocity):N0} s");
        if (p.MonopropellantKg > 0) Add("Monopropellant", Format.Mass(p.MonopropellantKg)); if (p.ChargeJoules > 0) Add("Battery", Energy(p.ChargeJoules));
        if (p.Solar is { } solar) Add("Makes", $"{Power(solar.Watts)} in full sun{(solar.Tracking ? ", follows it" : "")}");
        if (p.GeneratorWatts > 0) Add("Makes", Power(p.GeneratorWatts) + " day and night");
        if (p.Parachute is { } chute) Add("Opens fully", $"below {Format.Distance(chute.FullAltitude)}");
        if (p.Fin is { ControlRadians: > 0 } fin) Add("Steers", $"±{fin.ControlRadians * 180 / Math.PI:0}°");
        if (p.Fairing is { } fairing) Add("Room inside", $"{Metres(fairing.LengthMeters)} by {Metres(PartDimensions.ShellRadius(p) * 2)}");
        if (p.Antenna is { } antenna) Add("Reaches", Format.Distance(antenna.RangeMeters));
        if (p.Docking is { } door) { Add("Holds on to", $"Any port of size {p.Top}"); Add("Arrive at", $"{door.CaptureSpeed:0.0#} m/s or less"); }
        if (p.Ablator is { } ablator) Add("Ablator", Format.Mass(ablator.MassKg));
        Add("Survives", $"{PartRules.MaxTemperature(p):N0} K, and a bump of {PartRules.ImpactSpeed(p):0.#} m/s"); return rows;
    }

    /// <summary>Short words to narrow a shelf by. Only those that some but not all parts on the shelf share are offered.</summary>
    internal static IEnumerable<string> Tags(PartDefinition p)
    {
        if (p.HasEngine) yield return p.IsSolid ? "Solid" : p.Role == EngineRole.Vacuum ? "Vacuum" : "Launch";
        if (p.Role == EngineRole.HeavyLift) yield return "Heavy";
        if (p.Command is { } command) yield return command.Crew > 0 ? "Crewed" : "Robotic";
        if (p.Kind == PartKind.NoseCone) yield return "Nose"; if (p.Fin is { } fin) yield return fin.ControlRadians > 0 ? "Steers" : "Fins";
        if (p.Parachute is not null) yield return "Parachute";
        if (p.Kind == PartKind.HeatShield) yield return "Heat";
        if (p.Kind is PartKind.LandingGear or PartKind.LandingLeg) yield return "Legs";
        if (p.Kind == PartKind.Decoupler) yield return "Stack";
        if (p.Kind == PartKind.RadialDecoupler) yield return "Side";
        if (p.Fairing is not null) yield return "Fairing";
        if (p.Solar is not null) yield return "Solar"; if (p.Kind == PartKind.Battery) yield return "Battery";
        if (p.Rcs is not null) yield return "Jets";
        if (p.Kind == PartKind.ReactionWheel) yield return "Wheel";
        if (p.Docking is not null) yield return "Docking";
        if (p.MonopropellantKg > 0 && p.Command is null) yield return "Monoprop";
        if (p.Science is not null) yield return "Experiment";
        if (p.Antenna is not null) yield return "Radio";
        if (p.Kind == PartKind.Adapter) yield return "Adapter";
        if (p.Kind == PartKind.Structural && p.MonopropellantKg == 0 && p.GeneratorWatts == 0) yield return "Truss";
    }

    /// <summary>Words people type that are printed nowhere on the part.</summary>
    internal static string Synonyms(PartDefinition p) => p.Kind switch
    {
        PartKind.Command => p.Command?.Crew > 0 ? "pod cockpit capsule crew" : "probe core computer unmanned", PartKind.Tank => "fuel propellant",
            PartKind.Engine => "rocket motor engine", PartKind.SolidBooster => "booster srb strap-on",
        PartKind.Decoupler or PartKind.RadialDecoupler => "decoupler separator stage staging", PartKind.Fairing => "shroud payload",
            PartKind.NoseCone => "cone aero", PartKind.Fins => "wing stability aero",
        PartKind.LandingGear or PartKind.LandingLeg => "leg gear lander", PartKind.Parachute => "chute recovery drogue", PartKind.HeatShield =>
            "ablator reentry entry shield", PartKind.SolarPanel => "electricity charge panel",
        PartKind.Battery => "electricity charge", PartKind.Rcs => "thruster monopropellant attitude", PartKind.ReactionWheel => "gyro sas torque",
            PartKind.Antenna => "communication signal", PartKind.Adapter => "coupler size change", PartKind.Light => "lamp",
            PartKind.DockingPort => "dock port rendezvous station join", _ => "",
    };
}
