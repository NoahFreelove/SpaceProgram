using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>What there is to do next on the way up to an orbit or down to a surface without air.</summary>
public enum GuideStep { Climb, Stage, Cut, Coast, Burn, Fall, Brake, Ease, Settle }

/// <summary>One thing to do, for the instruments to point at.</summary>
/// <param name="Direction">Where the nose belongs, a parent-relative unit vector.</param>
/// <param name="Throttle">Where the throttle belongs, 0 to 1.</param>
/// <param name="Seconds">Until the engine is wanted, or for how much longer it is; NaN when that says nothing.</param>
/// <param name="Text">The step in a few words.</param>
public sealed record GuideCue(GuideStep Step, Vec3d Direction, double Throttle, double Seconds, string Text);

// A flight director: it points and never touches anything. PRECISION.md §83.
public sealed partial class FlightSession
{
    /// <summary>The gravity turn starts this high above the pad and lies flat at this share of the air's depth.</summary>
    private const double TurnStart = 500, TurnShare = .64;
    /// <summary>Last metres of a landing, and the speeds they are flown at, m/s.</summary>
    private const double Doorstep = 100, StepSpeed = 1.2, StepSlowing = .1, SlideSeconds = 6;
    /// <summary>On the way up where there is no air: share of the lowest comfortable orbit that is high enough, seconds the whole burn should last at least so that
    /// one can follow it, seconds in which the climbing speed is brought to where it belongs, and how much of the orbital speed that is, at the least.</summary>
    private const double SafeShare = .8, ShortestBurn = 25, ClimbSeconds = 8, ClimbShare = .15;
    private bool _circling, _settling, _rising;

    /// <summary>The next step, or null where the instruments have no advice: on the pad, in orbit, on the way back into air,
    /// or for a craft that can do neither.</summary>
    public GuideCue? Guide
    {
        get
        {
            var t = Telemetry; if (t.Mode == VesselMode.Landed || t.Condition == HullCondition.Destroyed || !t.HasControl)
            { _circling = _settling = false; _rising = t.Mode == VesselMode.Landed; return null; }
            if (Vessel.Parent.Atmosphere is { } air) return Up(t, air);
            if (Rising(t) && UpWithoutAir(t) is { } up) return up;
            _circling = false; return Down(t);
        }
    }

    private GuideCue? Up(FlightTelemetry t, AtmosphereModel air)
    {
        double top = air.TopAltitude, orbital = Math.Sqrt(Vessel.Parent.GravitationalParameter / t.Position.Length), periapsis = t.Orbit?.PeriapsisAltitude ?? double.NegativeInfinity;
        bool lit = t.ThrustNewtons > 0; Vec3d level = (t.Velocity - t.Up * Vec3d.Dot(t.Velocity, t.Up)).Normalized();
        if (_circling && periapsis > top + 1500 || Active.ReachedOrbit && !_circling)
        {
            if (_circling && lit) return new(GuideStep.Cut, level, 0, double.NaN, "Engine off");
            _circling = false; return null;
        }
        // Sounding rockets, craft with nothing left to burn, and whatever is on its way back down.
        if (t.TotalDeltaV + t.OrbitalSpeed < orbital || t.VerticalSpeed < -5 && t.AltitudeDatum < top * .75 || t.AltitudeTerrain < 60 && t.VerticalSpeed < 1)
        { _circling = false; return null; }
        if (Dry) return new(GuideStep.Stage, level, 1, double.NaN, "Next stage");

        double apoapsis = t.Orbit?.ApoapsisAltitude ?? 0, eta = t.VerticalSpeed > 0 ? t.Orbit?.TimeToApoapsis ?? 0 : 0;
        double burn = Vehicles.StageAnalysis.BurnSeconds(StagesForBurn, Math.Max(0, orbital - t.HorizontalSpeed)); if (!double.IsFinite(burn)) burn = 60;
        bool solid = Active.Engines.Count > 0 && Active.Engines.All(e => e.Part.Definition.IsSolid);
        _circling |= t.AltitudeDatum > top * .85 && apoapsis > top && eta < burn * .55 + 2;
        if (_circling)
        {
            // A little nose up once it sinks holds the height while the speed is still building, a little down keeps the far side low.
            double lift = Math.Clamp(-t.VerticalSpeed / 150, 0, .5); if (t.VerticalSpeed > 0) lift = -Math.Clamp((apoapsis / top - 1.2) * 1.5, 0, .35);
            return new(GuideStep.Burn, (level + t.Up * lift).Normalized(), 1, burn, lit ? $"Burn {burn:0} s" : "Burn now");
        }
        if (apoapsis > top * 1.15 || !lit && apoapsis > top * 1.03)
            return lit && !solid ? new(GuideStep.Cut, level, 0, double.NaN, "Engine off")
                : new(GuideStep.Coast, level, 0, Math.Max(0, eta - burn * .55), $"Burn in {Math.Max(0, eta - burn * .55):0} s");

        double height = Math.Min(t.AltitudeDatum, t.AltitudeTerrain), flat = Math.Clamp((height - TurnStart) / (TurnShare * top), 0, 1),
            pitch = height < TurnStart ? 90 : Math.Max(3, 90 - 87 * Math.Sqrt(flat)), throttle = 1;
        // Through air much thicker than at home nothing but straight up and gently will do.
        if (Flight.Climb.Careful(air, Vessel.Parent.GravitationalParameter / (Vessel.Parent.Radius * Vessel.Parent.Radius), Active.Loadout.Slenderness) is { } careful) (pitch, throttle) = (careful.Pitch(t.AltitudeDatum), careful.Throttle(t.DynamicPressure));
        // An upper stage too weak for the plain turn must not sink back while it gathers speed.
        if (t.AltitudeDatum > top * .35 && eta < 45) pitch = Math.Min(60, pitch + (45 - eta) * .7);
        double rad = pitch * Math.PI / 180; Vec3d wanted = t.Up * Math.Sin(rad) + t.East * Math.Cos(rad);
        if (t.DynamicPressure > 3000 && t.SurfaceSpeed > 60)
        {
            // Never far out of the wind while it is strong.
            Vec3d along = t.SurfaceVelocity.Normalized();
            double limit = Math.Min(.35, 1500 / t.DynamicPressure), off = Math.Acos(Math.Clamp(Vec3d.Dot(along, wanted), -1, 1));
            if (off > limit) wanted = (along + (wanted - along) * (limit / off)).Normalized();
        }
        double shown = Math.Asin(Math.Clamp(Vec3d.Dot(wanted, t.Up), -1, 1)) * 180 / Math.PI;
        return new(GuideStep.Climb, wanted, throttle, double.NaN, throttle < .7 && !solid ? "Ease off" : shown > 88 ? "Straight up" : $"Lean to {shown:0}°");
    }

    /// <summary>Whether a craft over a world without air is on its way into orbit. It is from the moment it leaves the ground until it is up there or sinks again.</summary>
    private bool Rising(FlightTelemetry t)
    {
        double orbital = Math.Sqrt(Vessel.Parent.GravitationalParameter / t.Position.Length), top = SafeShare * FlightStart.LowestAltitude(Vessel.Parent); if (t.Orbit is not { } orbit) return _rising = false;
        // Nobody saw it leave: a flight that was loaded, or marks that were switched on just now.
        _rising |= t.VerticalSpeed > .05 * orbital && orbit.PeriapsisAltitude < 0 && (t.ThrustNewtons > 0 || orbit.ApoapsisAltitude > top);
        // Whoever goes much higher has somewhere else in mind.
        if (!(orbit.ApoapsisAltitude < 5 * top) || !_circling && t.VerticalSpeed < (t.AltitudeTerrain < 4 * Doorstep ? -.5 : -.01 * orbital) || t.TotalDeltaV + t.OrbitalSpeed < orbital) _rising = false;
        return _rising;
    }

    /// <summary>With no air in the way speed is best gathered low: hardly higher than the mountains, at a steady climb, leaning over as soon as that is reached.</summary>
    private GuideCue? UpWithoutAir(FlightTelemetry t)
    {
        double radius = t.Position.Length, orbital = Math.Sqrt(Vessel.Parent.GravitationalParameter / radius), top = SafeShare * FlightStart.LowestAltitude(Vessel.Parent), push = t.MaxThrustNewtons / t.MassKg;
        // East, until there is a way worth following: at the top of a jump on a small world a craft all but stands still.
        bool lit = t.ThrustNewtons > 0; Vec3d level = t.HorizontalSpeed > .3 * orbital ? (t.Velocity - t.Up * Vec3d.Dot(t.Velocity, t.Up)).Normalized() : t.East; double periapsis = t.Orbit!.PeriapsisAltitude, apoapsis = t.Orbit.ApoapsisAltitude;
        if (periapsis > top) { if (lit) return new(GuideStep.Cut, level, 0, double.NaN, "Engine off"); _rising = false; return null; }
        if (Dry) return new(GuideStep.Stage, level, 1, double.NaN, "Next stage");

        double weight = Vessel.Parent.GravitationalParameter / (radius * radius), wanted = Math.Max(2.5 * weight, orbital / ShortestBurn), throttle = push > 0 ? Math.Clamp(wanted / push, .01, 1) : 1;
        double eta = t.VerticalSpeed > 0 ? t.Orbit.TimeToApoapsis : 0, burn = Vehicles.StageAnalysis.BurnSeconds(StagesForBurn, Math.Max(0, orbital - t.HorizontalSpeed)) / throttle; if (!double.IsFinite(burn)) burn = 60;
        _circling |= t.AltitudeDatum > top * .85 && apoapsis > top && eta < burn * .55 + 2;
        if (_circling)
        {
            double lift = Math.Clamp(-t.VerticalSpeed / (.06 * orbital), 0, .5); if (t.VerticalSpeed > 0) lift = -Math.Clamp((apoapsis / top - 1.2) * 1.5, 0, .35);
            return new(GuideStep.Burn, (level + t.Up * lift).Normalized(), throttle, burn, lit ? $"Burn {burn:0} s" : "Burn now");
        }
        if (apoapsis > top * 1.15 || !lit && apoapsis > top * 1.03)
            return lit ? new(GuideStep.Cut, level, 0, double.NaN, "Engine off") : new(GuideStep.Coast, level, 0, Math.Max(0, eta - burn * .55), $"Burn in {Math.Max(0, eta - burn * .55):0} s");

        // Steeper on the smallest worlds, whose hills are high for their size.
        double climb = orbital * Math.Clamp(1.5 * top / Vessel.Parent.Radius, ClimbShare, .5), carried = t.HorizontalSpeed * t.HorizontalSpeed / radius, up = (weight - carried + (climb - t.VerticalSpeed) / ClimbSeconds) / Math.Max(1e-6, push * throttle);
        if (t.AltitudeTerrain < Doorstep && t.VerticalSpeed < climb) up = 1;
        double pitch = Math.Asin(Math.Clamp(up, .05, 1)); Vec3d nose = pitch > 1.5 ? t.Up : t.Up * Math.Sin(pitch) + level * Math.Cos(pitch); pitch *= 180 / Math.PI;
        return new(GuideStep.Climb, nose, throttle, double.NaN, pitch > 85 ? "Straight up" : $"Lean to {pitch:0}°");
    }

    /// <summary>Close to the ground with the engine holding the craft and strength to spare. The landing prediction lets it fall,
    /// so what that says about braking is then no reason to shout.</summary>
    public bool ComesDownWell =>
        Telemetry.ThrustNewtons > 0 && Landing?.Burn is { Enough: true } && Guide is { Step: GuideStep.Settle, Throttle: < 1 };

    /// <summary>Nothing left to burn before the next press, and something after it.</summary>
    private bool Dry => StageSpent || Telemetry.MaxThrustNewtons <= 0 && !EnginesOff && Stages.Skip(1).Any(s => s.DeltaV > 0);

    private GuideCue? Down(FlightTelemetry t)
    {
        double push = t.MaxThrustNewtons / t.MassKg, weight = Vessel.Parent.GravitationalParameter / t.Position.LengthSquared, height = t.AltitudeTerrain;
        var landing = Landing;
        // Whoever came down this far and stopped short is still landing, until they climb away.
        _settling = height < 4 * Doorstep && push > 0 && t.VerticalSpeed < 5
            && (_settling || landing is not null && (height < Doorstep || t.SurfaceSpeed < 8));
        if (_settling)
        {
            // Slower the lower, and leaning no more than it takes to lose the sideways slide by the time a heavy craft has turned.
            double wanted = StepSpeed + Math.Min(height, Doorstep) * StepSlowing, lift = weight + (-t.VerticalSpeed - wanted) * 1.2;
            Vec3d slide = t.SurfaceVelocity - t.Up * t.VerticalSpeed, thrust = t.Up * Math.Max(.6 * weight, lift) - slide / SlideSeconds;
            return new(GuideStep.Settle, thrust.Normalized(), lift <= 0 ? 0 : Math.Clamp(thrust.Length / push, 0, 1), double.NaN, $"Down at {wanted:0} m/s");
        }
        Vec3d back = -t.SurfaceVelocity.Normalized(); if (landing is not null && Dry) return new(GuideStep.Stage, back, 1, double.NaN, "Next stage");
        if (landing?.Burn is not { } burn) return null;
        if (!burn.Enough) return new(GuideStep.Brake, back, 1, 0, "Brake now");
        if (t.ThrustNewtons > 0)
        {
            double early = Math.Clamp((burn.SecondsToIgnition - .5) / 2, 0, 1);
            return early > .5 ? new(GuideStep.Ease, back, 1 - early, burn.SecondsToIgnition, "Early: ease off")
                : new(GuideStep.Brake, back, 1 - early, burn.BurnSeconds, $"Brake {burn.BurnSeconds:0} s");
        }
        return burn.SecondsToIgnition < .5 ? new(GuideStep.Brake, back, 1, 0, "Brake now")
            : new(GuideStep.Fall, back, 0, burn.SecondsToIgnition, $"Brake in {burn.SecondsToIgnition:0} s");
    }
}
