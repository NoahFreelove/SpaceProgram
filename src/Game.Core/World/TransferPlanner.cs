using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>One good moment to leave for another world.</summary>
/// <param name="DepartureSeconds">When to burn.</param>
/// <param name="EjectionDeltaV">Burn that leaves the parking orbit, m/s.</param>
/// <param name="CaptureDeltaV">Burn into a low orbit on arrival, m/s. Much of it can be left to the air where there is any. Zero for
/// something that only comes by (<see cref="Passage"/>), where nobody stops.</param>
/// <param name="EjectionAngle">Where on the parking orbit to burn, degrees round from the direction in which the home world
/// itself is travelling, counted the way the craft goes. A burn started there climbs away along the right line.</param>
/// <param name="PhaseAngle">How far the target is ahead of the home world at departure, degrees; negative when it is behind.</param>
/// <param name="ArrivalSpeed">Speed relative to the target before its gravity adds any, m/s.</param>
/// <param name="Excess">Velocity left over after escaping the home world, inertial axes, m/s.</param>
public sealed record TransferWindow(string From, string To, double DepartureSeconds, double FlightSeconds, double EjectionDeltaV, double CaptureDeltaV,
    double EjectionAngle, double PhaseAngle, double ArrivalSpeed, Vec3d Excess)
{
    public double ArrivalSeconds => DepartureSeconds + FlightSeconds;
    public double TotalDeltaV => EjectionDeltaV + CaptureDeltaV;
}

/// <summary>A burn worth making next, ready to go into <see cref="ManeuverPlan"/>.</summary>
/// <param name="Purpose">What it does, in a few plain words.</param>
/// <param name="AtSeconds">Time of the node.</param>
/// <param name="ArrivalSeconds">When the craft reaches the target, if this burn sends it there.</param>
public sealed record PlannedBurn(PlannedManeuver Node, string Purpose, double DeltaV, double AtSeconds, double? ArrivalSeconds = null);

/// <summary>Finds departure dates and works out burns between worlds, so that nobody has to do it by dragging handles.</summary>
/// <remarks>Dates come from the orbit through both worlds (<see cref="Lambert"/>). Burns are then corrected against
/// <see cref="TrajectoryPredictor"/>, which is what the craft will really follow, until they arrive.</remarks>
public static partial class TransferPlanner
{
    // ---- dates ----------------------------------------------------------

    /// <summary>The next good departure from orbit round one world to another going round the same star or planet.</summary>
    /// <param name="parkingRadius">Radius of the orbit being left; a comfortable low one unless given.</param>
    /// <param name="horizonSeconds">How far ahead to look; until the two worlds stand as they do now unless given.</param>
    /// <param name="parkingNormal">Which way up the orbit being left is; over the equator unless given. Leaving at a slant to it is dear.</param>
    /// <param name="arriveBy">Latest useful arrival. Something that crosses our own path is cheapest to meet there, which may be too late.</param>
    public static TransferWindow? NextWindow(CelestialBody from, CelestialBody to, double now, double? parkingRadius = null, double? horizonSeconds = null, Vec3d? parkingNormal = null, double? arriveBy = null)
    {
        ArgumentNullException.ThrowIfNull(from); ArgumentNullException.ThrowIfNull(to);
        if (from == to || from.Parent is not { } centre || to.Parent != centre || from.Orbit is not { } home || to.Orbit is not { } away) return null;
        double parking = parkingRadius ?? TransferEstimates.LowOrbitRadius(from), mu = centre.GravitationalParameter; Vec3d up = parkingNormal ?? Vec3d.UnitY;
        // A visitor on a long orbit comes by once: look over the time until it does, not over its whole year.
        bool comet = Passage.IsPassing(to); double span = horizonSeconds ?? (comet ? home.Period : 1 / Math.Abs(1 / home.Period - 1 / away.Period));
        // Far worlds line up about once a year and lie in other planes, so the year after may be a better one.
        int cycles = comet || horizonSeconds is not null || span > 1.5 * home.Period ? 1 : 2; double r1 = home.SemiMajorAxis, r2 = comet ? r1 : away.SemiMajorAxis, hohmann = Math.PI * Math.Sqrt(Math.Pow((r1 + r2) / 2, 3) / mu);
        double shortest = comet ? .01 * hohmann : .35 * hohmann, longest = (comet ? 2.4 : 1.6) * hohmann, latest = arriveBy ?? double.PositiveInfinity, weight = to.Atmosphere is null ? 1 : .4;
        (double Cost, double Leave, double Flight) best = (double.PositiveInfinity, 0, 0);
        double Cost(double leave, double flight)
        {
            if (leave < now || flight < shortest || leave + flight > latest || Excess(from, to, leave, flight) is not { } x) return double.PositiveInfinity;
            // Waiting has a price too, so a window that is nearly open beats a slightly better one years away.
            return Leaving(from, parking, x.Out, up) + (comet ? 0 : weight * Stopping(to, x.In.Length)) + 250 * (leave - now) / span;
        }
        const int days = 150, lengths = 36;
        for (int i = 0; i <= days * cycles; i++)
            for (int k = 0; k <= lengths; k++)
            { double leave = now + span * i / days, flight = shortest * Math.Pow(longest / shortest, k / (double)lengths), cost = Cost(leave, flight); if (cost < best.Cost) best = (cost, leave, flight); }
        if (!double.IsFinite(best.Cost)) return null;
        for (double step = 1; step > 1e-4; )
        {
            var last = best; double a = span / days * step, b = best.Flight * .08 * step;
            foreach (var (x, y) in ((double, double)[])[(a, 0), (-a, 0), (0, b), (0, -b), (a, -b), (-a, b)])
            { double cost = Cost(last.Leave + x, last.Flight + y); if (cost < best.Cost) best = (cost, last.Leave + x, last.Flight + y); }
            if (best == last) step /= 2;
        }
        return Describe(from, to, best.Leave, best.Flight, parking, up);
    }

    /// <summary>Everything about leaving on a chosen date and taking a chosen time, or null where no such orbit exists.</summary>
    public static TransferWindow? Describe(CelestialBody from, CelestialBody to, double departure, double flight, double? parkingRadius = null, Vec3d? parkingNormal = null)
    {
        if (Excess(from, to, departure, flight) is not { } x) return null;
        double parking = parkingRadius ?? TransferEstimates.LowOrbitRadius(from), mu = from.GravitationalParameter, v = x.Out.Length;
        var home = from.ParentRelativeState(departure); Vec3d normal = Vec3d.Cross(home.Position, home.Velocity).Normalized(), away = to.ParentRelativeState(departure).Position;
        // The craft leaves along the asymptote; the burn is made this far before it, whichever way it goes round.
        double turn = Math.Acos(-1 / (1 + parking * v * v / mu));
        double heading = Angle(home.Velocity, x.Out, parkingNormal is { } up && Vec3d.Dot(up, normal) < 0 ? -normal : normal);
        return new(from.Name, to.Name, departure, flight, Leaving(from, parking, x.Out, parkingNormal ?? Vec3d.UnitY), Passage.IsPassing(to) ? 0 : Stopping(to, x.In.Length),
            Wrap((heading - turn) * 180 / Math.PI), Wrap(Angle(home.Position, away, normal) * 180 / Math.PI), x.In.Length, x.Out);
        static double Wrap(double degrees) => Math.IEEERemainder(degrees, 360);
    }

    private static double Angle(Vec3d a, Vec3d b, Vec3d normal) => Math.Atan2(Vec3d.Dot(Vec3d.Cross(a, b), normal), Vec3d.Dot(a, b));
    private static double Leaving(CelestialBody body, double radius, double excess) =>
        Math.Sqrt(excess * excess + 2 * body.GravitationalParameter / radius) - Math.Sqrt(body.GravitationalParameter / radius);
    /// <summary>The same with a turn thrown in, for a parking orbit that the way out does not lie in.</summary>
    internal static double Leaving(CelestialBody body, double radius, in Vec3d excess, in Vec3d up)
    {
        double mu = body.GravitationalParameter, fast = Math.Sqrt(excess.LengthSquared + 2 * mu / radius), slow = Math.Sqrt(mu / radius), slant = Vec3d.Dot(excess, up) / excess.Length;
        return Math.Sqrt(Math.Max(0, fast * fast + slow * slow - 2 * fast * slow * Math.Sqrt(Math.Max(0, 1 - slant * slant))));
    }
    private static double Stopping(CelestialBody body, double excess) => Leaving(body, TransferEstimates.LowOrbitRadius(body), excess);
    private static (Vec3d Out, Vec3d In)? Excess(CelestialBody from, CelestialBody to, double leave, double flight)
    {
        if (Facing(from, to)) return Crossing(from, to, leave, flight);
        var a = from.ParentRelativeState(leave); var b = to.ParentRelativeState(leave + flight);
        return Lambert.Solve(a.Position, b.Position, flight, from.Parent!.GravitationalParameter, Vec3d.Cross(a.Position, a.Velocity)) is { } path
            ? (path.Departure - a.Velocity, path.Arrival - b.Velocity) : null;
    }

    // ---- burns ----------------------------------------------------------

    /// <summary>Height above the ground (or the air) at which to pass unless told otherwise.</summary>
    public static double PassingAltitude(CelestialBody body) => TransferEstimates.LowOrbitRadius(body) - body.Radius;

    /// <summary>The burn that leaves the present orbit for another world at a chosen window.</summary>
    /// <returns>Null when the orbit is not a closed one round <see cref="TransferWindow.From"/>, or the path cannot be found.</returns>
    public static PlannedBurn? Eject(CelestialBody parent, in OrbitalElements orbit, SimClock clock, CelestialBody target, TransferWindow window, double? passAltitude = null, Swing? swing = null)
    {
        ArgumentNullException.ThrowIfNull(parent); ArgumentNullException.ThrowIfNull(clock); ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(window);
        if (parent.Name != window.From || orbit.IsHyperbolic || parent.Parent is not { } centre) return null;
        double period = orbit.Period, first = Math.Max(window.DepartureSeconds, clock.CurrentSeconds + period / 2 + 60); var path = orbit;
        PlannedBurn? cheapest = null;
        foreach (double day in ArrivalDays(window, target))
            // A moon in the way spoils a departure; the next time round it has moved on.
            for (int lap = 0; lap < 12; lap++)
            {
                double around = first + lap * period; var aim = new Homing(window.Excess); PlannedManeuver? node = null; bool arrived = false;
                for (int round = 0; round < 16; round++)
                {
                    if (Escape(parent, path, around, aim.Excess, clock) is not { } burn) break;
                    node = burn; if (Handover(parent, After(parent, path, burn, clock), clock, burn.Tick) is not { } away || away.Body != centre) { node = null; break; }
                    if (arrived) break;
                    if (Missing(target, away.Orbit, clock.ToSeconds(new(away.Tick)), day, centre, passAltitude, swing) is not { } missing) { node = null; break; }
                    arrived = missing.Length < .5; aim.Learn(missing);
                }
                if (node is null || !arrived) continue;
                if (cheapest is null || node.DeltaVPnr.Length < cheapest.DeltaV) cheapest = Burn(node, $"Leave {parent.Name} for {target.Name}", clock, day);
                if (cheapest.DeltaV < Fair * window.EjectionDeltaV) return cheapest;
            }
        return cheapest;
    }

    /// <summary>The burn that leaves the present orbit, and the sun with it, for a star.</summary>
    /// <param name="excess">Roughly how to leave this world, against it.</param>
    internal static PlannedBurn? EjectFor(CelestialBody parent, in OrbitalElements orbit, SimClock clock, FarStar star, double at, in Vec3d excess)
    {
        double period = orbit.Period, first = Math.Max(at, clock.CurrentSeconds + period / 2 + 60), mu = parent.Parent!.GravitationalParameter;
        for (int lap = 0; lap < 12; lap++)
        {
            var aim = new Homing(excess);
            for (int round = 0; round < 16; round++)
            {
                if (Escape(parent, orbit, first + lap * period, aim.Excess, clock) is not { } burn || Handover(parent, After(parent, orbit, burn, clock), clock, burn.Tick) is not { } away || away.Body != parent.Parent) break;
                var s = OrbitalMechanics.ToStateVectors(away.Orbit, clock.ToSeconds(new(away.Tick))); if (Swing.Toward(mu, s.Position, star.Way.Normalized(), star.Wanted) is not { } needed) break;
                Vec3d missing = needed - s.Velocity; if (missing.Length < .5) return Burn(burn, $"Leave for {star.Name}", clock, null); aim.Learn(missing);
            }
        }
        return null;
    }

    /// <summary>The cheapest point in one turn, centred on a moment, from which one push escapes with a given velocity.</summary>
    private static PlannedManeuver? Escape(CelestialBody parent, in OrbitalElements orbit, double around, Vec3d excess, SimClock clock)
    {
        double period = orbit.Period, best = double.PositiveInfinity, at = around, v = excess.Length; Vec3d way = excess / v, push = default; var path = orbit;
        double Cost(double t, out Vec3d kick)
        {
            var s = OrbitalMechanics.ToStateVectors(path, t); double r = s.Position.Length; Vec3d up = s.Position / r; kick = default;
            double along = 1 + Vec3d.Dot(up, way); if (along < 1e-6) return double.PositiveInfinity;
            // Battin: the only velocity here whose escape ends along the wanted line.
            double d = Math.Sqrt(1 + 4 * parent.GravitationalParameter / (r * v * v * along)); Vec3d needed = (way * (d + 1) + up * (d - 1)) * (v / 2);
            kick = needed - s.Velocity;
            // Falling back past the planet on the way out is allowed only when it misses.
            double climb = Vec3d.Dot(needed, up);
            if (climb < 0)
            {
                double h = Vec3d.Cross(s.Position, needed).Length, e = Math.Sqrt(1 + v * v * h * h / (parent.GravitationalParameter * parent.GravitationalParameter));
                if (h * h / parent.GravitationalParameter / (1 + e) < parent.PhysicsEntryRadius) return double.PositiveInfinity;
            }
            return kick.Length;
        }
        for (int i = 0; i < 360; i++) { double t = around + period * (i / 360.0 - .5), cost = Cost(t, out var kick); if (cost < best) (best, at, push) = (cost, t, kick); }
        for (double step = period / 360; step > clock.FixedDeltaTime; step /= 2)
            foreach (double t in (double[])[at - step, at + step]) { double cost = Cost(t, out var kick); if (cost < best) (best, at, push) = (cost, t, kick); }
        if (!double.IsFinite(best)) return null;
        long tick = Tick(clock, at); if (tick <= clock.TickCount) return null; Cost(clock.ToSeconds(new(tick)), out push);
        return Node(orbit, clock, tick, push);
    }

    /// <summary>A change of course on the way, so as to pass a world at a chosen height. Good for a moon as well, from orbit round its planet.</summary>
    /// <param name="atSeconds">When to burn. Early is cheap; late is accurate.</param>
    /// <param name="arrivalSeconds">When to arrive; the cheapest time near the present one unless given.</param>
    /// <param name="speedMatters">How much a slow arrival is worth, as a share of the push: 0 for a pass, 1 for a craft that has to stop there.</param>
    /// <param name="arriveBy">Latest useful arrival. Also how far ahead to look, for something that comes by once.</param>
    /// <param name="swing">What the pass is for, which then settles its height and side.</param>
    public static PlannedBurn? Correct(CelestialBody parent, in OrbitalElements orbit, SimClock clock, CelestialBody target, double atSeconds, double? passAltitude = null, double? arrivalSeconds = null,
        double speedMatters = 0, double? arriveBy = null, Swing? swing = null)
    {
        ArgumentNullException.ThrowIfNull(parent); ArgumentNullException.ThrowIfNull(clock); ArgumentNullException.ThrowIfNull(target);
        if (target.Parent != parent || target.Orbit is not { } away) return null;
        long tick = Tick(clock, atSeconds); if (tick <= clock.TickCount) return null;
        double at = clock.ToSeconds(new(tick)); var path = orbit; var here = OrbitalMechanics.ToStateVectors(path, at); Vec3d side = Vec3d.Cross(here.Position, here.Velocity);
        (Vec3d Push, double Meeting)? Reach(double arrival, double height, double most = double.PositiveInfinity) => arrival - at < 60 || Aim(target, here, at, arrival, parent, height, most, swing) is not { } spot ? null
            : Lambert.Solve(here.Position, spot, arrival - at, parent.GravitationalParameter, side) is { } p
            ? (p.Departure - here.Velocity, (p.Arrival - target.ParentRelativeState(arrival).Velocity).Length) : null;
        double pass = passAltitude ?? PassingAltitude(target), when = arrivalSeconds ?? 0;
        if (arrivalSeconds is null)
        {
            double cycle = arriveBy is { } last && Passage.IsPassing(target) ? last - at : TimeAhead(orbit, away, at), best = double.PositiveInfinity; if (cycle < 60) return null;
            var near = TrajectoryPlan.Closest(parent, path, t => target.ParentRelativeState(t), at, at + cycle);
            double reach = near.TimeSeconds - at is > 600 and var ahead ? ahead : .02 * cycle; // already drifting apart: any time soon
            double Price(double t) => !(t > arriveBy) && Reach(t, pass) is { } way && !Dives(parent, here, way.Push, at, t) ? way.Push.Length + speedMatters * way.Meeting : double.PositiveInfinity;
            for (int i = -60; i <= 60; i++) if (Price(at + reach * (1 + i * .008)) is var c && c < best) { best = c; when = at + reach * (1 + i * .008); }
            if (!double.IsFinite(best)) return null;
            for (double step = reach * .008; step > 1; step /= 2) foreach (double t in (double[])[when - step, when + step]) if (Price(t) is var c && c < best) { best = c; when = t; }
        }
        // The aim allows for the target's pull but not for the star's across its neighbourhood, so shift it until the prediction agrees.
        double aim = pass; PlannedManeuver? node = null;
        for (int i = 0; i < 8; i++)
        {
            if (Reach(when, aim) is not { } way) break;
            node = Node(path, clock, tick, way.Push);
            if (Handover(parent, After(parent, path, node, clock), clock, tick) is not { } there || there.Body != target) { node = swing is null ? Inside() ?? node : i == 0 ? null : node; break; }
            if (swing is not null)
            {
                if (Handover(target, there.Orbit, clock, there.Tick) is not { } gone || swing.Learn(target, there.Orbit, Swing.Beyond(gone.Orbit, swing.Star)) is not { } better) break;
                swing = better; continue;
            }
            double error = there.Orbit.PeriapsisRadius - target.Radius - pass; if (Math.Abs(error) < 500) break;
            aim = Math.Max(aim - error, OfPair(target) ? -.9 * target.Radius : pass - 5 * target.Radius); if (aim < -.95 * target.Radius) break;
        }
        return node is null ? null : Burn(node, $"Aim for {target.Name}", clock, when);

        // On a slow approach the point to steer for lies beyond the reach of the target's pull, where nothing bends the path towards it. Then look for the right one within.
        PlannedManeuver? Inside()
        {
            PlannedManeuver? best = null; double low = 0, high = target.SoiRadius, off = double.PositiveInfinity;
            for (int i = 0; i < 9 && Reach(when, pass, i == 0 ? .9 * high : (low + high) / 2) is { } way; i++)
            {
                double tried = i == 0 ? .9 * high : (low + high) / 2; var push = Node(path, clock, tick, way.Push);
                bool meets = Handover(parent, After(parent, path, push, clock), clock, tick) is var there && there?.Body == target; double error = meets ? there!.Value.Orbit.PeriapsisRadius - target.Radius - pass : double.PositiveInfinity;
                if (Math.Abs(error) < off) { off = Math.Abs(error); best = push; }
                if (off < 500) break; if (error > 0) high = tried; else low = tried;
            }
            return best;
        }
    }

    /// <summary>Whether a push leads through the ground or the air of the world in the middle before it leads anywhere else.</summary>
    private static bool Dives(CelestialBody parent, in OrbitalState here, in Vec3d push, double at, double arrival)
    {
        var way = OrbitalMechanics.FromStateVectors(here.Position, here.Velocity + push, parent.GravitationalParameter, at); if (way.PeriapsisRadius >= parent.PhysicsEntryRadius) return false;
        double mean = way.MeanAnomalyAt(at); return at + (way.IsHyperbolic ? mean < 0 ? -mean : double.PositiveInfinity : OrbitalMechanics.Wrap2Pi(-mean)) / Math.Abs(way.MeanMotion) < arrival;
    }

    /// <summary>How far ahead to look for a meeting: until the orbit has been through everything it goes through. On a very long one that
    /// means past its lowest point if that is still to come, and otherwise a few turns of the target.</summary>
    internal static double TimeAhead(in OrbitalElements orbit, in OrbitalElements away, double at)
    {
        double n = orbit.MeanMotion, mean = orbit.MeanAnomalyAt(at), turn = 2 * Math.PI / away.MeanMotion; if (orbit.IsHyperbolic) return Math.Max(turn, 2.2 * -mean / n);
        double period = orbit.Period, low = (2 * Math.PI - OrbitalMechanics.Wrap2Pi(mean)) / n; if (period <= 6 * turn) return period;
        return low < period / 2 ? Math.Max(turn, 2.2 * low) : 3 * turn;
    }

    /// <summary>From orbit round a planet to one of its moons: the cheapest departure in the next few turns.</summary>
    public static PlannedBurn? ToMoon(CelestialBody parent, in OrbitalElements orbit, SimClock clock, CelestialBody moon, double? passAltitude = null, int turns = 4)
    {
        ArgumentNullException.ThrowIfNull(parent); ArgumentNullException.ThrowIfNull(clock); ArgumentNullException.ThrowIfNull(moon);
        if (moon.Parent != parent || orbit.IsHyperbolic || moon.Orbit is not { } away) return null;
        double mu = parent.GravitationalParameter, start = clock.CurrentSeconds + 90, period = orbit.Period, half = Math.PI * Math.Sqrt(Math.Pow((orbit.SemiMajorAxis + away.SemiMajorAxis) / 2, 3) / mu);
        (double Cost, double At, double Flight) best = (double.PositiveInfinity, 0, 0); var path = orbit;
        double Cost(double t, double flight)
        {
            if (t < start) return double.PositiveInfinity; var s = OrbitalMechanics.ToStateVectors(path, t); var there = moon.ParentRelativeState(t + flight);
            return Lambert.Solve(s.Position, there.Position, flight, mu, Vec3d.Cross(s.Position, s.Velocity)) is { } p && !Dives(parent, s, p.Departure - s.Velocity, t, t + flight) ? (p.Departure - s.Velocity).Length + .5 * (p.Arrival - there.Velocity).Length : double.PositiveInfinity;
        }
        for (int i = 0; i < 90 * turns; i++) for (int k = 0; k < 16; k++) { double t = start + period * i / 90, f = half * (.55 + .04 * k), c = Cost(t, f); if (c < best.Cost) best = (c, t, f); }
        for (double step = 1; step > 1e-3; )
        {
            var last = best; double a = period / 90 * step, b = half * .04 * step;
            foreach (var (x, y) in ((double, double)[])[(a, 0), (-a, 0), (0, b), (0, -b), (a, -b), (-a, b)]) { double c = Cost(last.At + x, last.Flight + y); if (c < best.Cost) best = (c, last.At + x, last.Flight + y); }
            if (best == last) step /= 2;
        }
        return double.IsFinite(best.Cost) && Correct(parent, orbit, clock, moon, best.At, passAltitude, best.At + best.Flight) is { } burn ? burn with { Purpose = $"Leave for {moon.Name}" } : null;
    }

    /// <summary>From orbit round a moon back to the planet it circles, passing it at a chosen height. For a craft with a heat shield that means a little inside the air.</summary>
    public static PlannedBurn? FromMoon(CelestialBody moon, in OrbitalElements orbit, SimClock clock, double passAltitude)
    {
        ArgumentNullException.ThrowIfNull(moon); ArgumentNullException.ThrowIfNull(clock); if (moon.Parent is not { IsCentre: false } planet || orbit.IsHyperbolic) return null;
        PlannedManeuver? best = null; double least = double.PositiveInfinity, near = planet.Radius + passAltitude, mu = planet.GravitationalParameter; var path = orbit;
        for (int lap = 0; lap < 2; lap++)
        {
            double around = clock.CurrentSeconds + orbit.Period * (.55 + lap) + 60, aim = near; PlannedManeuver? node = null;
            for (int round = 0; round < 25; round++)
            {
                var m = moon.ParentRelativeState(around); double r = m.Position.Length; Vec3d ahead = (m.Velocity - m.Position * (Vec3d.Dot(m.Velocity, m.Position) / (r * r))).Normalized();
                if (aim <= 0 || Escape(moon, path, around, ahead * Math.Sqrt(2 * mu * (1 / r - 1 / (r + aim))) - m.Velocity, clock) is not { } burn) break;
                if (Handover(moon, After(moon, path, burn, clock), clock, burn.Tick) is not { } home || home.Body != planet) break;
                node = burn; double error = home.Orbit.PeriapsisRadius - near; if (Math.Abs(error) < 300) break; aim -= error * .8;
            }
            if (node is not null && node.DeltaVPnr.Length < least) { least = node.DeltaVPnr.Length; best = node; }
        }
        return best is null ? null : Burn(best, $"Leave {moon.Name} for {planet.Name}", clock, null);
    }

    /// <summary>Moves the lowest point of a pass by pushing sideways, which far out costs next to nothing.</summary>
    public static PlannedBurn? SetPeriapsis(CelestialBody parent, in OrbitalElements orbit, SimClock clock, double atSeconds, double altitude)
    {
        ArgumentNullException.ThrowIfNull(parent); ArgumentNullException.ThrowIfNull(clock); long tick = Tick(clock, atSeconds); if (tick <= clock.TickCount) return null;
        var s = OrbitalMechanics.ToStateVectors(orbit, clock.ToSeconds(new(tick))); double r = s.Position.Length, wanted = parent.Radius + altitude, mu = parent.GravitationalParameter;
        if (wanted <= 0 || wanted >= r) return null;
        Vec3d up = s.Position / r; double climb = Vec3d.Dot(s.Velocity, up); Vec3d across = s.Velocity - up * climb; double speed = across.Length; if (speed < 1e-9) return null;
        // Energy and angular momentum at the wanted lowest point give the sideways speed needed here.
        double square = (climb * climb + 2 * mu * (1 / wanted - 1 / r)) / (r * r / (wanted * wanted) - 1);
        return Burn(Node(orbit, clock, tick, across * (Math.Sqrt(square) / speed - 1)), $"Pass {parent.Name} at {altitude / 1000:N0} km", clock, null);
    }

    /// <summary>One push that sets how high an open path passes and also when, to come by after somebody else.</summary>
    /// <param name="when">Time at the lowest point, seconds.</param>
    /// <returns>Null when that is later than anything open could be there, or the craft is not coming in.</returns>
    internal static PlannedBurn? SetPass(CelestialBody parent, in OrbitalElements orbit, SimClock clock, double atSeconds, double altitude, double when)
    {
        long tick = Tick(clock, atSeconds); if (tick <= clock.TickCount) return null; double at = clock.ToSeconds(new(tick)), left = when - at, mu = parent.GravitationalParameter, low = parent.Radius + altitude;
        var s = OrbitalMechanics.ToStateVectors(orbit, at); double r = s.Position.Length; if (left <= 0 || low <= 0 || low >= r) return null; Vec3d up = s.Position / r, across = s.Velocity - up * Vec3d.Dot(s.Velocity, up); if (across.Length < 1e-9) return null;
        // The less speed there is far out, the longer it takes from here to the lowest point.
        double Takes(double excess)
        { double a = mu / (excess * excess), e = 1 + low / a, cosh = (1 + r / a) / e, f = Math.Acosh(Math.Max(1, cosh)); return (e * Math.Sinh(f) - f) * Math.Sqrt(a * a * a / mu); }
        double slow = 30, fast = 60000; if (Takes(slow) < left || Takes(fast) > left) return null;
        for (int i = 0; i < 100; i++) { double middle = (slow + fast) / 2; if (Takes(middle) > left) slow = middle; else fast = middle; }
        double square = slow * slow, sideways = low * Math.Sqrt(square + 2 * mu / low) / r, falling = Math.Sqrt(Math.Max(0, square + 2 * mu / r - sideways * sideways));
        return Burn(Node(orbit, clock, tick, across.Normalized() * sideways - up * falling - s.Velocity), $"Pass {parent.Name} at {altitude / 1000:N0} km", clock, null);
    }

    /// <summary>Slows at the lowest point into an orbit reaching up to a chosen height; a circle unless given.</summary>
    public static PlannedBurn? Capture(CelestialBody parent, in OrbitalElements orbit, SimClock clock, double? apoapsisAltitude = null)
    {
        ArgumentNullException.ThrowIfNull(parent); ArgumentNullException.ThrowIfNull(clock); double n = orbit.MeanMotion, at = orbit.EpochSeconds - orbit.MeanAnomalyAtEpoch / n;
        if (!orbit.IsHyperbolic) while (at <= clock.CurrentSeconds) at += orbit.Period;
        long tick = Tick(clock, at); if (tick <= clock.TickCount) return null;
        double low = orbit.PeriapsisRadius, high = Math.Max(low, apoapsisAltitude is { } a ? a + parent.Radius : low), mu = parent.GravitationalParameter;
        double push = Math.Sqrt(mu * (2 / low - 2 / (low + high))) - OrbitalMechanics.ToStateVectors(orbit, at).Velocity.Length;
        return Burn(new(tick, new(push, 0, 0)), $"Stay at {parent.Name}", clock, null);
    }

    /// <summary>The next burn towards a target from wherever the craft is, or null with nothing useful to suggest.
    /// Covers a planet's moon, another planet, the way back from a moon, a correction on the way, and staying on arrival.</summary>
    /// <param name="passAltitude">Height at which to pass the target.</param>
    /// <param name="arriveBy">Latest useful arrival, when leaving for another world.</param>
    public static PlannedBurn? Next(FlightSession flight, string target, double? passAltitude = null, double? arriveBy = null)
    {
        ArgumentNullException.ThrowIfNull(flight); var to = flight.System.Bodies.FirstOrDefault(b => b.Name == target); var here = flight.Vessel.Parent; double now = flight.Clock.CurrentSeconds;
        if (to is null || flight.Vessel.Mode == VesselMode.Landed || flight.Telemetry.Orbit is not { } reading) return null;
        var orbit = reading.Elements; bool settled = !orbit.IsHyperbolic && orbit.ApoapsisRadius < here.SoiRadius;
        if (to == here)
        {
            if (settled && orbit.Eccentricity < .2) return null;
            double pass = passAltitude ?? PassingAltitude(here), low = orbit.PeriapsisRadius - here.Radius;
            return reading.TimeToPeriapsis is > 1800 and var left && Math.Abs(low - pass) > Math.Max(2000, .1 * pass) ? SetPeriapsis(here, orbit, flight.Clock, now + Math.Min(300, left / 10), pass) : Capture(here, orbit, flight.Clock);
        }
        if (to.Parent == here)
        {
            var fix = here.IsCentre || !settled || orbit.Eccentricity > .5 ? Correct(here, orbit, flight.Clock, to, now + 600, passAltitude) : null;
            // From a long orbit the next few minutes may be the worst moment there is.
            return here.IsCentre || !settled || fix is { DeltaV: < 50 } || ToMoon(here, orbit, flight.Clock, to, passAltitude) is not { } leave || fix is not null && fix.DeltaV <= leave.DeltaV ? fix : leave;
        }
        if (!settled) return null;
        if (to == here.Parent) return FromMoon(here, orbit, flight.Clock, passAltitude ?? (to.Atmosphere is { } air ? air.TopAltitude * .5 : PassingAltitude(to)));
        var planet = to.Parent == here.Parent ? to : to.Parent; // a moon elsewhere is reached by way of its planet
        return planet is not null && planet.Parent == here.Parent && NextWindow(here, planet, now, orbit.SemiMajorAxis, null, Normal(orbit, now), arriveBy) is { } window ? Eject(here, orbit, flight.Clock, planet, window, passAltitude) : null;
    }

    // ---- shared ---------------------------------------------------------

    /// <summary>Point to steer for so that gravity bends the path to the wanted height, passing on the side that goes round eastwards.</summary>
    /// <param name="most">Furthest from the target that this point may be.</param>
    /// <param name="swing">What the pass is for. Null comes back when a craft that arrives like this cannot have it.</param>
    private static Vec3d? Aim(CelestialBody target, in OrbitalState from, double leaves, double arrives, CelestialBody centre, double? passAltitude, double most = double.PositiveInfinity, Swing? swing = null)
    {
        var there = target.ParentRelativeState(arrives); double low = target.Radius + (passAltitude ?? PassingAltitude(target));
        if (Lambert.Solve(from.Position, there.Position, arrives - leaves, centre.GravitationalParameter, Vec3d.Cross(from.Position, from.Velocity)) is not { } path) return there.Position;
        Vec3d approach = path.Arrival - there.Velocity; double v = approach.Length; if (v < 1e-6) return there.Position;
        if (swing is not null) return swing.Pass(target, arrives, approach) is { } turn ? there.Position + Swing.Miss(target, approach, turn) : null;
        double miss = Math.Min(low * Math.Sqrt(1 + 2 * target.GravitationalParameter / (Math.Abs(low) * v * v)), most); Vec3d side = Vec3d.Cross(approach, Vec3d.UnitY);
        return side.Length < 1e-9 ? there.Position : there.Position + side.Normalized() * miss;
    }

    internal static Vec3d Normal(in OrbitalElements orbit, double t) { var s = OrbitalMechanics.ToStateVectors(orbit, t); return Vec3d.Cross(s.Position, s.Velocity).Normalized(); }
    internal static long Tick(SimClock clock, double seconds) => (long)Math.Round((seconds - clock.EpochSeconds) / clock.FixedDeltaTime);
    internal static PlannedManeuver Node(in OrbitalElements orbit, SimClock clock, long tick, in Vec3d push)
    { var (p, n, r) = ManeuverFrame.FromState(OrbitalMechanics.ToStateVectors(orbit, clock.ToSeconds(new(tick)))); return new(tick, new(Vec3d.Dot(push, p), Vec3d.Dot(push, n), Vec3d.Dot(push, r))); }
    internal static PlannedBurn Burn(PlannedManeuver node, string purpose, SimClock clock, double? arrival) => new(node, purpose, node.DeltaVPnr.Length, clock.ToSeconds(new(node.Tick)), arrival);
    internal static OrbitalElements After(CelestialBody parent, in OrbitalElements orbit, PlannedManeuver node, SimClock clock)
    { double t = clock.ToSeconds(new(node.Tick)); var s = OrbitalMechanics.ToStateVectors(orbit, t); return OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + ManeuverFrame.ToInertial(node.DeltaVPnr, s), parent.GravitationalParameter, t); }
    /// <summary>The next body to take over and the orbit round it from then on: one step of <see cref="TrajectoryPredictor.Predict"/>, without looking further.</summary>
    internal static (CelestialBody Body, OrbitalElements Orbit, long Tick)? Handover(CelestialBody parent, in OrbitalElements orbit, SimClock clock, long tick)
    {
        try
        {
            if (TrajectoryPredictor.NextSoiTransition(parent, orbit, clock, new(tick), out var next) is not { } at || next is null) return null;
            double t = clock.ToSeconds(at); var own = OrbitalMechanics.ToStateVectors(orbit, t); var here = parent.AbsoluteState(t); var there = next.AbsoluteState(t);
            return (next, OrbitalMechanics.FromStateVectors(here.Position + own.Position - there.Position, here.Velocity + own.Velocity - there.Velocity, next.GravitationalParameter, t), at.Ticks);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
    }
}
