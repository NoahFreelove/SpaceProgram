using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

public enum AdvisoryLevel { Note, Caution, Alert }

/// <summary>Everything the cockpit can warn about, most urgent first.</summary>
public enum AdvisoryKind
{
    CraftLost, NoControl, Overheating, Overstressed, Spinning, ParachuteUnsafe, BrakeNow, GroundAhead, Flameout, Unstable, OutOfPropellant,
        StageEmpty, ThrustBelowWeight,
    GearUp, PowerLow, ParachutesPacked, Damaged, TippedOver,
}

/// <param name="Title">Two or three words for the lamp.</param>
/// <param name="Detail">What is happening and what to do about it. <c>{ActionName}</c> stands for the bound key.</param>
public sealed record Advisory(AdvisoryKind Kind, AdvisoryLevel Level, string Title, string Detail);

/// <summary>Turns telemetry into at most a few warnings that say why. Conditions must last a moment before they show and
/// linger a little after they clear, so nothing flickers.</summary>
public sealed class FlightAdvisor
{
    private const double Settle = .3, Linger = 1.2;
    private sealed class Entry { internal Advisory Latest = null!; internal double Held, Gone; internal bool Shown; }
    private readonly SortedDictionary<AdvisoryKind, Entry> _entries = [];
    private readonly List<Advisory> _found = [];

    /// <summary>What to show now, most urgent first.</summary>
    public IReadOnlyList<Advisory> Current { get; private set; } = [];
    public void Reset() { _entries.Clear(); Current = []; }

    /// <param name="seconds">Real time since the last call; the flight's own clock may be running a million times faster.</param>
    public void Update(FlightSession flight, double seconds)
    {
        _found.Clear(); Examine(flight, _found);
        foreach (var a in _found)
        {
            if (!_entries.TryGetValue(a.Kind, out var e)) _entries[a.Kind] = e = new();
            e.Latest = a; e.Gone = 0; e.Held += seconds; e.Shown |= e.Held >= (a.Level == AdvisoryLevel.Alert ? 0 : Settle);
        }
        foreach (var (kind, e) in _entries.ToArray())
        {
            if (_found.Any(a => a.Kind == kind)) continue;
            e.Gone += seconds; if (!e.Shown || e.Gone > Linger) _entries.Remove(kind);
        }
        Current = _entries.Values.Where(e => e.Shown).Select(e => e.Latest).OrderByDescending(a => a.Level).ThenBy(a => a.Kind).ToArray();
    }

    // ---- conditions -----------------------------------------------------

    /// <summary>Every condition that holds at this instant, without any smoothing.</summary>
    internal static void Examine(FlightSession flight, List<Advisory> into)
    {
        var t = flight.Telemetry; void Say(AdvisoryKind kind, AdvisoryLevel level, string title, string detail) => into.Add(new(kind, level, title, detail));
        if (t.Condition == HullCondition.Destroyed)
        {
            Say(AdvisoryKind.CraftLost, AdvisoryLevel.Alert, "Craft lost", "{FlightLog} shows what happened."); return;
        }
        if (!t.HasControl) Say(AdvisoryKind.NoControl, AdvisoryLevel.Alert, "No control", NoControl(flight, t));
        if (t.Condition == HullCondition.Damaged)
            Say(AdvisoryKind.Damaged, AdvisoryLevel.Note, "Damaged", flight.History.Troubles.LastOrDefault()?.Message ?? "Something has broken.");
        Structure(flight, t, Say); Parachutes(flight, t, Say); Power(flight, t, Say);
        if (t.Mode == VesselMode.Landed) OnTheGround(flight, t, Say); else { Engines(flight, t, Say); Descent(flight, t, Say); }
    }

    private delegate void Report(AdvisoryKind kind, AdvisoryLevel level, string title, string detail);

    private static string NoControl(FlightSession flight, FlightTelemetry t)
    {
        if (!flight.Active.Loadout.HasCommand) return "There is no capsule or probe core on this part of the craft.";
        if (t.ChargeCapacityJoules <= 0) return "The probe core has no battery to run on.";
        if (t.PowerWatts > 0) return "The batteries are flat but charging. Give it a moment."; var (folded, open, _) = Panels(flight, t);
        return !open ? folded ? "The batteries are flat and the solar panels are folded." : "The batteries are flat, and nothing aboard can charge them." : t.Sunlight > 0
            ? "The batteries are flat and no panel is catching the sun."
            : "The batteries are flat. Panels will bring it back when the sun rises.";
    }

    /// <summary>Whether there are working panels that could be opened, that are open, and that do not follow the sun by themselves.</summary>
    private static (bool Folded, bool Open, bool Fixed) Panels(FlightSession flight, FlightTelemetry t)
    {
        var loadout = flight.Active.Loadout; bool folded = false, open = false, still = false;
        foreach (int i in loadout.PowerParts)
        {
            if (loadout.Parts[i].Definition.Solar is not { } panel || loadout.Status[i] is not { Broken: false, Phase: not PartPhase.Lost } s) continue;
            // The wind would tear it off.
            if (panel.Deployable && s.Phase != PartPhase.Deployed) { folded |= t.DynamicPressure < panel.MaxDynamicPressure; continue; }
            open = true; still |= !panel.Tracking;
        }
        return (folded, open, still);
    }

    private static void Structure(FlightSession flight, FlightTelemetry t, Report say)
    {
        if (t.HeatLoad > .6 && t.AirDensity > 0)
        {
            string how = t.AblatorKg > 0 ? "Keep the heat shield facing the airflow." : t.ThrustNewtons > 0 && t.VerticalSpeed > 0
                ? "Ease off the throttle until the air is thinner." : "Climb or slow down.";
            say(AdvisoryKind.Overheating, t.HeatLoad > .85 ? AdvisoryLevel.Alert : AdvisoryLevel.Caution, t.HeatLoad > .85 ? "Overheating" : "Getting hot",
                $"{t.HottestPart} is at {t.HeatLoad * 100:0}% of what it can take, {t.HottestTemperatureK:N0} K. {how}");
        }
        if (t.SpinLoad > .2 * FlightSession.SpinLimit(flight.Active.Loadout)) { Spin(flight, t, say); return; }
        bool sideways = t.DynamicPressure > 2000 && t.AngleOfAttackDegrees > 4;
        if (t.Stress > .45 && !sideways)
            say(AdvisoryKind.Overstressed, t.Stress > .75 ? AdvisoryLevel.Alert : AdvisoryLevel.Caution, "High g",
                $"{t.GForce:0.0} g, {t.Stress * 100:0}% of what the joints hold.");
        else if (t.Stress > .4)
            say(AdvisoryKind.Overstressed, t.Stress > .65 ? AdvisoryLevel.Alert : AdvisoryLevel.Caution, t.Stress > .65 ? "Breaking up"
                : "Airframe bending",
            $"The nose is {t.AngleOfAttackDegrees:0}° off the airflow at {t.DynamicPressure / 1000:0} kPa. Steer back to prograde.");
        else if (AboutToFlip(flight, t))
            say(AdvisoryKind.Unstable, AdvisoryLevel.Caution, "About to tumble",
            $"The nose is {t.AngleOfAttackDegrees:0}° off the airflow, and thicker air will throw the craft around. Set SAS to {(t.StabilityMargin > 0 ? "prograde" : "retrograde")}.");
        // An unstable stack is harmless as long as it points straight into the wind.
        else if (t.StabilityMargin < -.3 && t.DynamicPressure > 3000 && t.AngleOfAttackDegrees > 5 && t.Chutes != ChuteSafety.Unsafe)
            say(AdvisoryKind.Unstable, AdvisoryLevel.Caution, "Unstable",
            $"Lift acts {-t.StabilityMargin:0.0} m ahead of the centre of mass, so the air wants to turn it around. Stay on prograde.");
    }

    /// <summary>Coming back into the air pointing the way it does not want to fly. Above a few kPa it is too late to turn.</summary>
    private static bool AboutToFlip(FlightSession flight, FlightTelemetry t)
    {
        if (t.VerticalSpeed > -50 || t.SurfaceSpeed < 500 || t.DynamicPressure is < 60 or > 3000 || !t.HasControl) return false;
        double a = t.AngleOfAttackDegrees; bool held = flight.Controls.Sas switch { SasMode.Prograde => a < 25, SasMode.Retrograde => a > 155, _ => false };
        return !held && (t.StabilityMargin > 0 ? a : 180 - a) > 25;
    }

    private static void Spin(FlightSession flight, FlightTelemetry t, Report say)
    {
        double limit = FlightSession.SpinLimit(flight.Active.Loadout), share = t.SpinLoad / limit; bool soon = share > .5;
        string cure = !t.HasControl ? "Nothing aboard can stop it." : flight.Controls.Sas == SasMode.Off
            ? "Let go of the stick and press {ToggleSas}." : "Let go of the stick; SAS is slowing it down.";
        say(AdvisoryKind.Spinning, soon ? AdvisoryLevel.Alert : AdvisoryLevel.Caution, soon ? "Spinning apart" : "Spinning fast",
            $"One turn every {2 * Math.PI / Math.Max(.1, t.AngularVelocityBody.Length):0.0} s flings the ends out at {t.SpinLoad:N0} g; the joints hold {limit:N0}. {cure}");
    }

    private static void Parachutes(FlightSession flight, FlightTelemetry t, Report say)
    {
        if (flight.Parachutes is not { Packed: > 0 } chutes || t.VerticalSpeed > -10 || t.Mode == VesselMode.Landed || t.AirDensity <= 0) return;
        bool armed = false;
        foreach (var part in flight.Active.Loadout.Parts)
            armed |= part.Definition.Parachute is not null && flight.Active.Loadout.Status[part.Index].Phase == PartPhase.Armed;
        if (armed && t.SurfaceSpeed > chutes.OpeningSpeed)
            say(AdvisoryKind.ParachuteUnsafe, t.Chutes == ChuteSafety.Waiting && t.PressureAtm < .3 * chutes.OpeningPressure ? AdvisoryLevel.Caution
            : AdvisoryLevel.Alert, "Parachute will tear",
                $"It opens by itself once the air is thick enough, and only survives that below {chutes.OpeningSpeed:N0} m/s. This is {t.SurfaceSpeed:N0}.");
        else if (!armed && chutes.Open == 0 && t.Chutes == ChuteSafety.Safe && t.ThrustNewtons <= 0
            && t.AltitudeTerrain < Math.Max(Math.Max(2500, chutes.FullOpenHeight * 2.5), -t.VerticalSpeed * 15))
            say(AdvisoryKind.ParachutesPacked, AdvisoryLevel.Caution, "Parachute still packed", "It is slow enough to open. Press {DeployParachutes}.");
    }

    private static void Power(FlightSession flight, FlightTelemetry t, Report say)
    {
        if (!t.HasControl || t.ChargeCapacityJoules <= 0 || t.PowerWatts >= 0 || t.ChargeJoules > .2 * t.ChargeCapacityJoules) return;
        // Flat batteries are only a nuisance with somebody aboard.
        double minutes = t.ChargeJoules / -t.PowerWatts / 60; bool crewed = flight.Active.Loadout.CrewCapacity > 0;
        var (folded, open, still) = Panels(flight, t); string cure = t.Sunlight <= 0 ? folded || open ? "No sun here; switch something off." : "Switch something off."
            : folded ? "Open the solar panels with {ToggleSolarPanels}, or switch something off." : still ? "Turn a panel to the sun, or switch something off." : "Switch something off.";
        say(AdvisoryKind.PowerLow, crewed || minutes > 5 ? AdvisoryLevel.Note : AdvisoryLevel.Caution, "Battery low",
            $"{(minutes < 1 ? "Less than a minute" : $"About {minutes:0} min")} left. {cure}");
    }

    private static void OnTheGround(FlightSession flight, FlightTelemetry t, Report say)
    {
        if (t.Situation == FlightSituation.Landed && t.PitchDegrees < 30 && flight.Active.Loadout.HeightMeters > 3 * flight.Active.Loadout.RadiusMeters)
            say(AdvisoryKind.TippedOver, AdvisoryLevel.Note, "On its side", "It came to rest lying down.");
        var next = flight.Stages.FirstOrDefault(s => s.ThrustNewtons > 0); double weight = t.MassKg * Gravity(flight, t);
        bool waiting = t.MaxThrustNewtons <= 0 && next is not null && t.Situation == FlightSituation.Prelaunch;
        double thrust = waiting ? next!.ThrustNewtons * SeaLevelShare(next, t.PressureAtm) : t.MaxThrustNewtons;
        if (thrust <= 0 || thrust >= weight * 1.0001) return;
        if (waiting)
        {
            say(AdvisoryKind.ThrustBelowWeight, AdvisoryLevel.Caution, "Too heavy to lift",
                $"The first engines give {thrust / weight:0.00} of its weight. It will not leave the pad.");
            return;
        }
        if (t.ThrustNewtons <= 0 || t.Throttle < .9) return;
        double excess = (weight - thrust) / Gravity(flight, t);
        say(AdvisoryKind.ThrustBelowWeight, AdvisoryLevel.Caution, "Thrust below weight",
            $"Thrust is {thrust / weight:0.00} of the weight. It has to burn off {(excess < 1000 ? $"{excess:N0} kg" : $"{excess / 1000:0.0} t")} before it can rise.");
    }
    private static double Gravity(FlightSession flight, FlightTelemetry t) => flight.Vessel.Parent.GravitationalParameter / t.Position.LengthSquared;
    /// <summary>Rated in vacuum by the stage list; this is what the air leaves of it.</summary>
    private static double SeaLevelShare(StageReadout stage, double pressure)
    {
        double vacuum = 0, here = 0;
        foreach (var e in stage.Engines)
        {
            vacuum += e.Definition.ThrustNewtons; here += Game.Craft.CraftAssembly.Performance(e.Definition, pressure).Thrust;
        }
        return vacuum > 0 ? here / vacuum : 1;
    }

    private static void Engines(FlightSession flight, FlightTelemetry t, Report say)
    {
        var loadout = flight.Active.Loadout; bool pushing = t.Throttle > 0 && t.ThrustNewtons <= 0;
        if (flight.StageSpent)
        {
            say(pushing ? AdvisoryKind.Flameout : AdvisoryKind.StageEmpty, pushing ? AdvisoryLevel.Caution : AdvisoryLevel.Note, pushing ? "Flameout"
                : "Stage empty", pushing || t.StageFuelKg <= 1e-3 ? "This stage is dry. Press {Stage} for the next one."
                : "The side boosters are dry. Press {Stage} to drop them.");
            return;
        }
        // A flight that began in orbit has nothing lit yet, and an open throttle does nothing to show for it.
        if (pushing && flight.EnginesCold) { say(AdvisoryKind.Flameout, AdvisoryLevel.Caution, "No engine is lit", "Press {Stage} to light the next one."); return; }
        // A capsule under its parachute has nothing to light and does not need to hear about it.
        if (t.StageFuelCapacityKg <= 0 || t.StageFuelKg > 1e-3) return;
        if (t.Mode == VesselMode.Landed || t.VerticalSpeed < 0 && flight.Parachutes is not null) return;
        if (pushing || t.VerticalSpeed < -20)
            say(AdvisoryKind.OutOfPropellant, AdvisoryLevel.Caution, "Out of propellant", loadout.HasNextStage
            ? "No engine has fuel left. {Stage} still works for the rest." : "No engine has fuel left.");
    }

    /// <summary>Height below which the engines have to do the braking even in an atmosphere, m.</summary>
    public const double AirBrakes = 4000;

    private static void Descent(FlightSession flight, FlightTelemetry t, Report say)
    {
        if (t.VerticalSpeed > -3 || flight.Landing is not { } landing) return;
        bool canopy = flight.Parachutes is { Open: > 0 };
        if (flight.Active.Loadout.HasLandingGear && !flight.Active.GearDeployed && landing.SecondsToGround < 20 && t.AltitudeTerrain < 1000)
            say(AdvisoryKind.GearUp, AdvisoryLevel.Caution, "Gear is up", "Press {ToggleGear} to lower it.");
        if (canopy || landing.ImpactSpeed < 12 || flight.ComesDownWell) return;
        // On the way back through the air it is the air that brakes, and then the parachute.
        bool engines = t.AirDensity <= 0 || t.AltitudeTerrain < AirBrakes && flight.Parachutes is not { Packed: > 0 };
        if (engines && landing.Burn is { } burn && landing.SecondsToGround < 90)
        {
            if (t.ThrustNewtons > .5 * t.MaxThrustNewtons) return;
            if (!burn.Enough)
            {
                say(AdvisoryKind.BrakeNow, AdvisoryLevel.Alert, "Brake now",
                    "Full throttle on retrograde. It may already be too late to stop completely.");
                return;
            }
            if (burn.SecondsToIgnition < 3)
            {
                string when = burn.SecondsToIgnition < .5 ? "Brake now" : $"Brake in {burn.SecondsToIgnition:0} s";
                say(AdvisoryKind.BrakeNow, AdvisoryLevel.Alert, when, "Full throttle on retrograde stops you just above the ground."); return;
            }
        }
        if (landing.SecondsToGround < 15)
            say(AdvisoryKind.GroundAhead, landing.SecondsToGround < 7 ? AdvisoryLevel.Alert : AdvisoryLevel.Caution,
                $"Ground in {landing.SecondsToGround:0} s", $"At {landing.ImpactSpeed:N0} m/s. Most parts take less than 10.");
    }
}
