using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Craft;

namespace Game.Core.Flight;

/// <summary>How a climb through air is flown: straight up to a height, over towards the horizon until another, and never pressed harder by the air than this.</summary>
/// <param name="TurnStart">Metres above the datum at which the nose begins to lean east.</param>
/// <param name="TurnEnd">Metres above the datum at which it lies nearly flat.</param>
/// <param name="MostPressure">Pascals of dynamic pressure at which the engines are throttled back.</param>
public readonly record struct ClimbProfile(double TurnStart, double TurnEnd, double MostPressure)
{
    /// <summary>Degrees above the horizon at a height, before the wind and a sinking craft have their say.</summary>
    public double Pitch(double altitude) => altitude <= TurnStart ? 90 : Math.Max(3, 90 - 87 * Math.Sqrt(Math.Min(1, (altitude - TurnStart) / (TurnEnd - TurnStart))));
    /// <summary>Share of full throttle that keeps the air from pressing harder than it may.</summary>
    public double Throttle(double pressure) => Math.Clamp((MostPressure - pressure) / (.2 * MostPressure), .05, 1);
}

/// <summary>What became of a climb into the lowest orbit, flown on paper.</summary>
/// <param name="Reaches">Whether it got there in one piece.</param>
/// <param name="SpareDeltaV">m/s left in the tanks once there. Below zero, what was still missing, at least, when they ran dry.</param>
/// <param name="Profile">The way up that served this craft best.</param>
/// <param name="Burned">The first part that the heat takes on the way, if any.</param>
/// <param name="Lost">Whether the air took the nose out of the pilot's hands on the way, for good or for a while.</param>
public sealed record Climb(bool Reaches, double SpareDeltaV, ClimbProfile Profile, PartDefinition? Burned = null, bool Lost = false)
{
    /// <summary>Highest point aimed at and lowest that counts as an orbit, as shares of the air's depth; and how far the nose may stray from the wind, radians, for each pascal.</summary>
    internal const double Aim = 1.12; private const double Above = 1500, SlipPressure = 1500, MostSlip = .35;
    /// <summary>Bending load that ordinary flying leaves a craft well inside of, Pa, for a nose that lags this many radians behind.</summary>
    private const double Bending = 3e5, Lag = .05;
    /// <summary>Stick for each radian the nose is off, and against each radian a second that it turns.</summary>
    private const double Stick = 3, Brake = 5;
    /// <summary>Radians out of the wind that nobody flies at on purpose.</summary>
    private const double MostLean = .6;

    /// <summary>Flies the craft up in a few ways and keeps the best. Null where there is no air, or no engine. Takes some milliseconds and touches nothing: fit for another thread.</summary>
    /// <param name="ground">Height of the pad above the datum, metres.</param>
    /// <param name="latitude">Degrees; the turning ground helps most at the equator.</param>
    public static Climb? Of(CraftAssembly craft, CelestialBody body, double ground = 0, double latitude = 0)
    {
        ArgumentNullException.ThrowIfNull(craft); ArgumentNullException.ThrowIfNull(body); if (body.Atmosphere is not { } air || !craft.Blueprint.Definitions.Any(d => d.HasEngine)) return null;
        double most = Bearable(new PaperCraft(craft).Slenderness); Climb? best = null;
        foreach (var profile in Profiles(air, most)) if (Fly(craft, body, air, ground, latitude, profile) is var one && (best is null || (one.Rank, one.SpareDeltaV).CompareTo((best.Rank, best.SpareDeltaV)) > 0)) best = one;
        return best;
    }

    private int Rank => Reaches ? Lost ? 2 : 3 : SpareDeltaV > 0 ? 1 : 0;

    /// <summary>Metres above the datum at which the air is as thin as on the ground at home; 0 where it never is thicker.</summary>
    private static double Thin(AtmosphereModel air) => Math.Max(0, air.ScaleHeight * Math.Log(air.SeaLevelDensity / 1.225));
    /// <summary>Pascals that a craft of this shape stands with room to spare.</summary>
    private static double Bearable(double slenderness) => Math.Clamp(Bending / (slenderness * slenderness * Lag), 12000, 40000);
    /// <summary>One way up through thick air that suits most craft, for marks that cannot try them all; null where the air is no thicker than at home. The harder a world pulls, the more a slow climb costs.</summary>
    internal static ClimbProfile? Careful(AtmosphereModel air, double gravity, double slenderness) =>
        Thin(air) is > 1000 and var thin ? new(thin * .5 + air.ScaleHeight * 2.4, air.TopAltitude * .95, Math.Min(Bearable(slenderness), 1800 * gravity)) : null;

    /// <summary>The thicker the air, the higher the turn begins; where it is as thin as five hundred metres up at home there is no reason to wait.</summary>
    private static IEnumerable<ClimbProfile> Profiles(AtmosphereModel air, double most)
    {
        double thin = Thin(air), first = Math.Max(500, thin * .5);
        foreach (double pressure in new[] { most, most * .55, most * .3 }) foreach (double wait in thin > 0 ? [0, .6, 1.4, 2.4] : new[] { 0, .6, 1.4 })
            foreach (double end in new[] { .5, .64, .8, .95 }) yield return new(first + air.ScaleHeight * wait, Math.Max((first + air.ScaleHeight * wait) * 1.5, air.TopAltitude * end), pressure);
    }

    private static Climb Fly(CraftAssembly craft, CelestialBody body, AtmosphereModel air, double ground, double latitude, ClimbProfile profile)
    {
        var paper = new PaperCraft(craft); double mu = body.GravitationalParameter, turning = Turning(body) * Math.Cos(latitude * Math.PI / 180), top = air.TopAltitude, gravity = mu / (body.Radius * body.Radius);
        // In the plane of the orbit: outwards from the middle of the world, and eastwards round it.
        double r = body.Radius + ground, up = 0, east = turning * r; bool circling = false, coasting = false, lost = false; PartDefinition? burned = null; int parts = craft.Blueprint.Parts.Count; var hot = new double[parts]; Array.Fill(hot, FlightSession.AmbientTemperature); (double Steering, double Lift, double Broadside, double Drag) balance = default; double heading = Math.PI / 2; int beat = 0, fired = -1; const double airStep = .25;
        for (double t = 0; t < 4000;)
        {
            while (!paper.Burning() && paper.HasMoreStages) paper.Fire();
            double altitude = r - body.Radius, density = air.DensityAt(altitude), pressure = density / 1.225, mass = paper.MassKg; bool dry = !paper.Burning();
            var (throttled, solid) = dry ? (0, 0) : paper.Thrust(pressure); double side = east - turning * r, speed = Math.Sqrt(up * up + side * side), q = .5 * density * speed * speed, orbital = Math.Sqrt(mu / r);
            var (peri, apo, eta) = Orbit(mu, r, up, east); peri -= body.Radius; apo -= body.Radius;
            if (peri > top + Above) return new(burned is null, paper.DeltaVLeft(gravity), profile, burned, lost);
            Climb Short() => new(false, -Missing(mu, body.Radius + top + Above, r, up, east), profile, burned, lost);
            if (dry || up < 0 && altitude < ground + 1 && t > 30) return Short();

            double full = throttled + solid, burn = Math.Max(0, orbital - east) * mass / full; if (up <= 0) eta = 0;
            circling |= altitude > top * .85 && apo > top && eta < burn * .55 + 2; coasting = !circling && (apo > top * Aim || coasting && apo > top * 1.03);
            double nose, share;
            double half = .5 * density, course = speed < 1 ? Math.PI / 2 : Math.Atan2(up, side), mach = speed / FlightSession.SpeedOfSound;
            if (circling) { double lift = up > 0 ? -Math.Clamp((apo / top - 1.2) * 1.5, 0, .35) : Math.Clamp(-up / 150, 0, .5); nose = Math.Atan(lift); share = 1; }
            else if (coasting) { nose = 0; share = 0; }
            else
            {
                double pitch = profile.Pitch(altitude); if (altitude > top * .35 && eta < 45) pitch = Math.Min(60, pitch + (45 - eta) * .7); nose = pitch * Math.PI / 180; share = profile.Throttle(q);
                if (q > 3000 && speed > 60) { double slip = Math.Min(MostSlip, SlipPressure / q); nose = course + Math.Clamp(nose - course, -slip, slip); }
            }
            if (q > 500)
            {
                // The stick answers to how far the nose is off, and the air has its own opinion of where it belongs.
                if (beat++ % 4 == 0 || fired != paper.Stage) balance = paper.Balance(pressure, share, q, mach); fired = paper.Stage;
                double slip = Turned(heading - course, nose - course, balance, half * speed, airStep); lost |= Math.Abs(slip) > MostLean; if (q * Math.Abs(Math.Sin(slip)) * paper.Slenderness * paper.Slenderness > .9 * FlightSession.BendingLimit) { lost = true; return Short(); }
                nose = course + slip;
            }
            heading = nose;
            double force = throttled * share + solid, sin = Math.Sin(nose), cos = Math.Cos(nose), alongNose = up * sin + side * cos, across = up * cos - side * sin; var shape = paper.Aero;
            double rise = AscentStability.DragRise(mach), axial = half * alongNose * Math.Abs(alongNose) * shape.ForwardArea * rise, normal = half * across * (Math.Abs(across) * shape.CrossflowArea * rise + Math.Abs(alongNose) * shape.LiftSlopeX * AscentStability.LiftRise(mach));
            double flux = FlightSession.HeatingScale * AtmospherePhysics.HeatFluxProxy(density, speed), wind = nose - course; var from = new Vec3d(Math.Sin(wind), Math.Cos(wind), 0);
            // A step small enough for the air and the engines, and longer where only the pull of the world is left.
            double dt = share == 0 && solid <= 0 && density < 1e-4 ? 1 : airStep, before = r;
            for (int i = 0; flux > 200 && i < parts; i++) if (!paper.IsGone(i) && craft.DefinitionAt(i) is { Ablator: null } part && (hot[i] += FlightSession.Warming(hot[i], flux * shape.Exposure(i, from)) * dt) > PartRules.MaxTemperature(part)) burned ??= part;
            double outward = ((force - axial) * sin - normal * cos) / mass - mu / (r * r) + east * east / r, round = ((force - axial) * cos + normal * sin) / mass - up * east / r;
            up += outward * dt; r += up * dt; east += round * dt; t += dt; paper.Drain(share, pressure, dt);
            if (r < body.Radius + ground && up < 0) { r = before; up = 0; }
        }
        return new(false, -Missing(mu, body.Radius + top + Above, r, up, east), profile, burned, lost);
    }

    /// <summary>Radians a second at which the ground carries a craft along towards the east; below zero where the world turns the other way.</summary>
    private static double Turning(CelestialBody body) => body.Rotation?.AngularVelocity.Y ?? 0;

    /// <summary>Where the nose is a moment later, as an angle out of the wind, while the pilot pulls it towards another and the air has its own opinion.
    /// The craft's own weight against turning is left out; the stick also brakes, and that is slower.</summary>
    private static double Turned(double from, double wanted, in (double Steering, double Lift, double Broadside, double Drag) by, double flow, double seconds)
    {
        double at = Math.IEEERemainder(from, 2 * Math.PI), brake = Brake * by.Steering + flow * by.Drag; if (brake <= 0) return at;
        double Push(double a, in (double Steering, double Lift, double Broadside, double Drag) b)
        { double sin = Math.Sin(a); return b.Lift * sin * Math.Abs(Math.Cos(a)) + b.Broadside * sin * Math.Abs(sin) - b.Steering * Math.Clamp(Stick * Math.Sin(a - wanted), -1, 1); }
        // Exact for a push that grows in proportion, so that a stiff craft in thick air settles instead of swinging from step to step.
        double push = Push(at, by) / brake, grows = (Push(at + 1e-4, by) / brake - push) / 1e-4 * seconds;
        return at + push * seconds * (Math.Abs(grows) < 1e-6 ? 1 : (Math.Exp(Math.Min(grows, 2)) - 1) / grows);
    }

    /// <summary>Lowest and highest point of the path from the centre, and seconds until the highest.</summary>
    private static (double Low, double High, double Seconds) Orbit(double mu, double r, double up, double east)
    {
        double energy = (up * up + east * east) / 2 - mu / r, h = r * east; if (energy >= 0) return (r, double.PositiveInfinity, double.PositiveInfinity);
        double a = -mu / (2 * energy), e = Math.Sqrt(Math.Max(0, 1 - h * h / (mu * a))), cosE = e < 1e-9 ? 1 : Math.Clamp((1 - r / a) / e, -1, 1), anomaly = up >= 0 ? Math.Acos(cosE) : 2 * Math.PI - Math.Acos(cosE);
        return (a * (1 - e), a * (1 + e), (Math.PI - (anomaly - e * Math.Sin(anomaly))) / Math.Sqrt(mu / (a * a * a)));
    }

    /// <summary>Speed that is missing for a round orbit of a radius, given all at once and with no more air in the way.</summary>
    private static double Missing(double mu, double goal, double r, double up, double east)
    {
        if (r >= goal) return Math.Sqrt(up * up + Math.Pow(Math.Sqrt(mu / r) - east, 2));
        double a = (r + goal) / 2, here = Math.Sqrt(mu * (2 / r - 1 / a)), there = Math.Sqrt(mu * (2 / goal - 1 / a)); return Math.Sqrt(up * up + Math.Pow(here - east, 2)) + Math.Sqrt(mu / goal) - there;
    }
}
