using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>What there is to do next on the way up to a first orbit or down to a surface without air.</summary>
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
    private bool _circling, _settling;

    /// <summary>The next step, or null where the instruments have no advice: on the pad, in orbit, on the way back into air,
    /// or for a craft that can do neither.</summary>
    public GuideCue? Guide
    {
        get
        {
            var t = Telemetry; if (t.Mode == VesselMode.Landed || t.Condition == HullCondition.Destroyed || !t.HasControl)
            { _circling = _settling = false; return null; }
            if (Vessel.Parent.Atmosphere is { } air) return Up(t, air.TopAltitude);
            _circling = false; return Down(t);
        }
    }

    private GuideCue? Up(FlightTelemetry t, double top)
    {
        double orbital = Math.Sqrt(Vessel.Parent.GravitationalParameter / t.Position.Length), periapsis = t.Orbit?.PeriapsisAltitude ?? double.NegativeInfinity;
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
            pitch = height < TurnStart ? 90 : Math.Max(3, 90 - 87 * Math.Sqrt(flat));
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
        return new(GuideStep.Climb, wanted, 1, double.NaN, shown > 88 ? "Straight up" : $"Lean to {shown:0}°");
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
