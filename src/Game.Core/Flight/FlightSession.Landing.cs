using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Core.Flight;

/// <summary>Latest moment to light the engines and still stop above the surface, flying retrograde at full thrust. Leaves
/// room for a pilot who presses a little late.</summary>
/// <param name="SecondsToIgnition">Zero once it is time, or past it.</param>
/// <param name="IgnitionHeight">Height above the landing site at that moment, metres.</param>
/// <param name="BurnSeconds">How long the stop takes.</param>
/// <param name="Enough">False when even an immediate burn hits the ground: too fast, too little thrust or too little fuel.</param>
public sealed record BrakingBurn(double SecondsToIgnition, double IgnitionHeight, double BurnSeconds, bool Enough);

/// <summary>Where and how the craft will meet the ground if nothing is done.</summary>
/// <param name="SiteDirection">Unit body-fixed direction of the spot.</param>
/// <param name="SiteRadius">Distance of its surface from the body's centre, metres.</param>
/// <param name="DriftBody">Speed over the ground in the craft's own axes: +X is yaw right, +Z is pitch up.</param>
/// <param name="Burn">Null without a lit or armed engine.</param>
public sealed record LandingReadout(double SecondsToGround, double ImpactSpeed, Vec3d SiteDirection, double SiteRadius, double SlopeDegrees, bool Water,
    Vec3d DriftBody, BrakingBurn? Burn);

/// <summary>The parachutes aboard and what the air around the craft would do to them.</summary>
/// <param name="Packed">Still folded or waiting to open.</param>
/// <param name="SafeSpeed">Fastest a packed canopy survives opening here, m/s; infinite without air.</param>
/// <param name="FullOpenHeight">Height above the ground at which a reefed canopy opens all the way; 0 when none will.</param>
/// <param name="OpeningPressure">Pressure at which an armed canopy opens by itself, atm.</param>
/// <param name="OpeningSpeed">Fastest it survives at that moment, m/s.</param>
public sealed record ParachuteReadout(ChuteSafety State, int Packed, int Open, double SafeSpeed, double FullOpenHeight, double OpeningPressure,
    double OpeningSpeed);

// What is about to happen between the craft and the ground.
public sealed partial class FlightSession
{
    private const double LandingHorizon = 900, StagePause = 1.5; private const int LandingRefresh = 10; private const double Reaction = .4;
    /// <summary>Height kept in hand after stopping, m. Less for a craft that is slow already, or creeping down would count as too fast.</summary>
    private static double Clearance(double speed) => Math.Min(45, 2 * speed);
    private LandingReadout? _landing; private long _landingTick = long.MinValue; private FlightCraft? _landingOf;

    /// <summary>Prediction for the coming touchdown, or null when the craft is not heading for the ground. Refreshed five times a second.</summary>
    public LandingReadout? Landing
    {
        get
        {
            long age = Clock.TickCount - _landingTick;
            if (_landingOf != Active || age is < 0 or >= LandingRefresh)
            {
                _landingTick = Clock.TickCount; _landingOf = Active; _landing = PredictLanding(); age = 0;
            }
            if (age == 0 || _landing is not { } l) return _landing;
            double passed = age * TickSeconds; var burn = l.Burn is { } b ? b with { SecondsToIgnition = Math.Max(0, b.SecondsToIgnition - passed) } : null;
            return l with { SecondsToGround = Math.Max(0, l.SecondsToGround - passed), Burn = burn };
        }
    }

    private readonly record struct Fall(double Time, Vec3d Position, Vec3d Velocity);

    private LandingReadout? PredictLanding()
    {
        var t = Telemetry; if (t.Mode == VesselMode.Landed || t.Condition == HullCondition.Destroyed) return null;
        // Climbing or safely in orbit: there is nothing to predict.
        if (t.VerticalSpeed > -.5 || t.Orbit is { PeriapsisAltitude: > 0 } o && o.PeriapsisAltitude > (Vessel.Parent.Atmosphere?.TopAltitude ?? 0)) return null;
        var path = FallPath(t.Position, t.SurfaceVelocity, out double floor); if (path is null) return null;
        var end = path[^1]; double time = Clock.CurrentSeconds; Vec3d site = Fixed(end.Position, time); var (slope, water) = SlopeAt(site);
        Vec3d drift = t.Orientation.Conjugate().Rotate(t.SurfaceVelocity - t.Up * t.VerticalSpeed);
        return new(end.Time, end.Velocity.Length, site, floor, slope, water, drift, PlanBraking(path, floor));
    }

    private Vec3d Fixed(in Vec3d position, double time) => (Vessel.Parent.Rotation?.ToBodyFixed(position, time) ?? position).Normalized();

    /// <summary>Follows an unpowered fall to the terrain in the frame of the ground. Null when it takes too long to be worth showing.</summary>
    private List<Fall>? FallPath(Vec3d position, Vec3d velocity, out double floor)
    {
        double time = Clock.CurrentSeconds, feet = LowestPoint(Vessel, Telemetry.Up), drag = DragPerMass(), elapsed = 0; floor = 0; var body = Vessel.Parent;
        var path = new List<Fall> { new(0, position, velocity) };
        while (elapsed < LandingHorizon)
        {
            floor = body.SurfaceRadiusAt(Fixed(position, time));
            double height = position.Length - feet - floor, descent = Math.Max(1, -Vec3d.Dot(velocity, position.Normalized()));
            if (height <= .5) return path;
            double dt = Math.Clamp(height / descent / 12, .05, 6);
            Move(ref position, ref velocity, dt, drag, 0); elapsed += dt; path.Add(new(elapsed, position, velocity));
        }
        return null;
    }

    /// <summary>One midpoint step under gravity, drag and a push against the motion, as seen from the turning ground.</summary>
    private void Move(ref Vec3d position, ref Vec3d velocity, double dt, double drag, double braking)
    {
        Vec3d spin = Vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
        Vec3d Acceleration(in Vec3d p, in Vec3d v)
        {
            double r = p.Length, speed = v.Length; Vec3d g = p * (-Vessel.Parent.GravitationalParameter / (r * r * r)) - Vec3d.Cross(spin, v * 2 + Vec3d.Cross(spin, p));
            double density = drag > 0 ? Vessel.Parent.Atmosphere?.DensityAt(r - Vessel.Parent.Radius) ?? 0 : 0;
            // Never more than would stop the craft within the step.
            double slow = speed > 1e-6 ? Math.Min(drag * density * speed + braking / speed, 1 / dt) : 0; return g - v * slow;
        }
        Vec3d a = Acceleration(position, velocity), middle = velocity + a * (dt / 2);
        Vec3d b = Acceleration(position + velocity * (dt / 2), middle); position += middle * dt; velocity += b * dt;
    }

    /// <summary>Drag deceleration per unit of density and speed squared, for the way the craft is pointing now or for falling tail first.</summary>
    private double DragPerMass(bool tailFirst = false)
    {
        if (Vessel.Parent.Atmosphere is null || Vessel.Aerodynamics is not { } shape || Telemetry.SurfaceSpeed < 1) return 0;
        double speed = Telemetry.SurfaceSpeed; Vec3d flow = tailFirst ? -Vec3d.UnitY * speed : Telemetry.Orientation.Conjugate().Rotate(Telemetry.SurfaceVelocity);
        return Math.Max(0, -Vec3d.Dot(shape.Evaluate(1, flow, Vec3d.Zero, Vessel.CenterOfMass).Force, flow) / (speed * speed * speed) / Vessel.MassKg);
    }

    private BrakingBurn? PlanBraking(List<Fall> path, double floor)
    {
        var loadout = Active.Loadout; double thrust = Telemetry.MaxThrustNewtons; if (thrust <= 0) return null;
        // The air helps, by a little less than it does now: a craft is never quite straight, and below the speed of sound there is less of it.
        // It also holds the engines back, the more the lower they get.
        double weight = Vessel.MassKg, air = .8 * DragPerMass(tailFirst: true), thin = loadout.ThrustAt(1, 0), thick = loadout.ThrustAt(1, 1);
        double Push(Vec3d p) => Vessel.Parent.Atmosphere is { } a ? thin + (thick - thin) * Math.Min(1, a.DensityAt(p.Length - Vessel.Parent.Radius) / SeaLevelDensity) : thin;
        double feet = LowestPoint(Vessel, Telemetry.Up), peaks = Vessel.Parent.HighestSurfaceRadius + feet, now = Clock.CurrentSeconds;
        // What is lit now, then every stage behind it: a lander often arrives with the last of another one below it.
        var stages = new List<(double Mass, double Fuel, double Thrust, double Flow)> { (Vessel.MassKg, loadout.ActiveFuelKg, thrust, loadout.FlowAt(Telemetry.PressureAtm)) };
        foreach (var s in Stages) if (s != Stages[0] && s is { DeltaV: > 0, ThrustNewtons: > 0 })
            stages.Add((s.StartMassKg, s.StartMassKg - s.EndMassKg, s.ThrustNewtons, s.FlowKgPerSecond));
        // Height left over after stopping when the burn starts at a point of the fall; negative means it does not work out, for want of fuel or for want of room.
        (double Left, double Seconds, bool Dry) Stop(Fall from)
        {
            Vec3d p = from.Position, v = from.Velocity;
            int stage = 0, step = 0; var (mass, fuel, push, flow) = stages[0];
            double longest = Math.Clamp(v.Length / (push / mass) / 60, .05, 2), seconds = 0, least = double.PositiveInfinity;
            double Above() => p.Length < peaks + 100 ? p.Length - feet - Vessel.Parent.SurfaceRadiusAt(Fixed(p, now)) : double.PositiveInfinity;
            while (v.Length > 1.5 && Vec3d.Dot(v, p) < 0)
            {
                if (fuel <= 0)
                {
                    if (++stage >= stages.Count) return (double.NegativeInfinity, seconds, true);
                    Move(ref p, ref v, StagePause, air * weight / mass, 0); seconds += StagePause; (mass, fuel, push, flow) = stages[stage]; continue;
                }
                // It comes down short of where the fall would have ended, and there may be a hill on the way.
                if (++step % 8 == 0 && (least = Math.Min(least, Above())) < 0 || seconds > LandingHorizon) return (double.NegativeInfinity, seconds, false);
                // Shorter as it slows. Over a long step gravity gives back more speed than counts as stopped,
                // and a weak engine would hang there until the tank is dry.
                if (stage == 0) push = Push(p);
                double dt = Math.Clamp(v.Length / (push / mass) / 8, .05, longest); Move(ref p, ref v, dt, air * weight / mass, push / mass); mass -= flow * dt; fuel -= flow * dt; seconds += dt;
            }
            double end = Above(); if (double.IsInfinity(end)) end = p.Length - feet - floor;
            return (Math.Min(least, end) - Clearance(from.Velocity.Length) - from.Velocity.Length * Reaction, seconds, false);
        }
        var first = Stop(path[0]);
        if (first.Left < 0)
            return new(0, path[0].Position.Length - feet - floor, first.Seconds, first.Left > -Clearance(path[0].Velocity.Length) - path[0].Velocity.Length * Reaction);
        int low = 0, high = path.Count - 1; double burn = first.Seconds, left = first.Left; bool dry = Stop(path[high]).Dry;
        while (high - low > 1)
        {
            int middle = (low + high) / 2; var s = Stop(path[middle]); if (s.Left >= 0) { low = middle; burn = s.Seconds; left = s.Left; } else { high = middle; dry = s.Dry; }
        }
        var (sooner, later) = (path[low], path[high]); double at = 0;
        // The samples of the fall can be seconds apart, so finish between two of them.
        for (double step = .5; step > .02; step /= 2)
        {
            double f = at + step;
            var s = Stop(new(0, sooner.Position + (later.Position - sooner.Position) * f, sooner.Velocity + (later.Velocity - sooner.Velocity) * f));
            if (s.Left >= 0) { at = f; burn = s.Seconds; left = s.Left; }
        }
        double height = (sooner.Position + (later.Position - sooner.Position) * at).Length - feet - floor;
        // If it is the fuel that sets the moment, the craft stops high up with an empty tank and falls again.
        return new(sooner.Time + (later.Time - sooner.Time) * at, height, burn, !dry || left < 100 + .1 * height);
    }

    /// <summary>Steepness of the ground across the width of a lander, degrees.</summary>
    private (double Degrees, bool Water) SlopeAt(in Vec3d site)
    {
        var body = Vessel.Parent; double span = Math.Max(5, Active.Loadout.RadiusMeters * 3), here = body.SurfaceRadiusAt(site);
        if (body.SeaLevelAltitude is { } sea && here <= body.Radius + sea) return (0, true);
        Vec3d east = Vec3d.Cross(Math.Abs(site.Y) < .99 ? Vec3d.UnitY : Vec3d.UnitX, site).Normalized(), north = Vec3d.Cross(site, east), centre = site;
        double Height(in Vec3d side) => body.SurfaceRadiusAt((centre * here + side * span).Normalized());
        double x = (Height(east) - Height(-east)) / (2 * span), y = (Height(north) - Height(-north)) / (2 * span);
        return (Math.Atan(Math.Sqrt(x * x + y * y)) * 180 / Math.PI, false);
    }

    /// <summary>State of the parachutes aboard, or null when there are none.</summary>
    public ParachuteReadout? Parachutes
    {
        get
        {
            var loadout = Active.Loadout; if (loadout.ChuteParts.Length == 0) return null;
            int packed = 0, open = 0; double weakest = double.PositiveInfinity, full = 0, thin = 0;
            foreach (int i in loadout.ChuteParts)
            {
                var c = loadout.Parts[i].Definition.Parachute!; var s = loadout.Status[i]; if (s.Broken) continue;
                if (s.Phase is PartPhase.Reefed or PartPhase.Deployed) { open++; full = Math.Max(full, s.Phase == PartPhase.Reefed ? c.FullAltitude : 0); }
                if (s.Phase is not (PartPhase.Stowed or PartPhase.Armed)) continue;
                packed++; weakest = Math.Min(weakest, c.MaxReefedPressure); thin = Math.Max(thin, c.MinPressure); full = Math.Max(full, c.FullAltitude);
            }
            double safe = Telemetry.AirDensity > 0 && packed > 0 ? Math.Sqrt(2 * weakest / Telemetry.AirDensity) : double.PositiveInfinity;
            double opening = packed > 0 ? Math.Sqrt(2 * weakest / (SeaLevelDensity * Math.Max(thin, Telemetry.AirDensity / SeaLevelDensity)))
                : double.PositiveInfinity;
            return new(Telemetry.Chutes, packed, open, safe, full, thin, opening);
        }
    }
}
