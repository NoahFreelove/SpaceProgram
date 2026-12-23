using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>What the best trip leaving at one moment costs, to leave and to stop together; infinite where there is none.</summary>
public readonly record struct DepartureCost(double DepartureSeconds, double DeltaV);

/// <summary>The dates worth leaving on, soonest first, and the cost of every date in between.</summary>
public sealed record DepartureCalendar(IReadOnlyList<TransferWindow> Windows, IReadOnlyList<DepartureCost> Costs);

// Several windows at once, for a pilot who would like to choose.
public static partial class TransferPlanner
{
    private const int DatesPerCycle = 120, FlightLengths = 60;

    /// <summary>Every good departure over the next few times the two worlds line up. Meant for another thread: it checks for
    /// cancellation at every date and reports how far it has got, from 0 to 1.</summary>
    /// <param name="cycles">How many times round to look.</param>
    /// <param name="parkingRadius">As for <see cref="NextWindow"/>, and so are the other two.</param>
    public static DepartureCalendar? Calendar(CelestialBody from, CelestialBody to, double now, int cycles = 4, double? parkingRadius = null,
        Vec3d? parkingNormal = null, double? arriveBy = null, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(from); ArgumentNullException.ThrowIfNull(to);
        if (from == to || from.Parent is not { } centre || to.Parent != centre || from.Orbit is not { } home || to.Orbit is not { } away) return null;
        double parking = parkingRadius ?? TransferEstimates.LowOrbitRadius(from); Vec3d up = parkingNormal ?? Vec3d.UnitY;
        bool comet = Passage.IsPassing(to); double cycle = comet ? home.Period : 1 / Math.Abs(1 / home.Period - 1 / away.Period);
        // Something that comes by once is worth looking for until it has: that is the end of the calendar.
        if (comet) { double ahead = arriveBy is { } end ? Math.Max(1, end - now) : cycle; cycles = (int)Math.Clamp(Math.Ceiling(ahead / cycle), 1, 4); cycle = Math.Min(cycle, ahead / cycles); }
        double r1 = home.SemiMajorAxis, r2 = comet ? r1 : away.SemiMajorAxis;
        double hohmann = Math.PI * Math.Sqrt(Math.Pow((r1 + r2) / 2, 3) / centre.GravitationalParameter);
        double shortest = comet ? .01 * hohmann : .35 * hohmann, longest = (comet ? 2.4 : 1.6) * hohmann, latest = arriveBy ?? double.PositiveInfinity;
        // Air at the far end can do most of the stopping, so it counts for less there.
        double weight = comet ? 0 : to.Atmosphere is null ? 1 : .4;
        // Standing still just outside our own reach until it comes would be cheapest, but nobody can aim a craft that barely gets away.
        double slowest = .2 * Math.Sqrt(2 * from.GravitationalParameter / parking);
        (double Weighed, double Spent) Cost(double leave, double flight)
        {
            if (leave < now || flight < shortest || leave + flight > latest || Excess(from, to, leave, flight) is not { } x)
                return (double.PositiveInfinity, double.PositiveInfinity);
            if (comet && x.Out.Length < slowest) return (double.PositiveInfinity, double.PositiveInfinity);
            double go = Leaving(from, parking, x.Out, up), stop = comet ? 0 : Stopping(to, x.In.Length); return (go + weight * stop, go + stop);
        }

        int dates = DatesPerCycle * cycles; double step = cycle / DatesPerCycle;
        var weighed = new double[dates + 1]; var length = new double[dates + 1]; var costs = new DepartureCost[dates + 1];
        for (int i = 0; i <= dates; i++)
        {
            cancel.ThrowIfCancellationRequested(); double leave = now + step * i; int best = -1; weighed[i] = double.PositiveInfinity;
            double Flight(double k) => shortest * Math.Pow(longest / shortest, k / FlightLengths);
            for (int k = 0; k <= FlightLengths; k++) if (Cost(leave, Flight(k)).Weighed is var c && c < weighed[i]) { weighed[i] = c; best = k; }
            if (best >= 0)
            {
                double at = best;
                for (double d = .5; d > .03; d /= 2)
                    foreach (double k in (double[])[at - d, at + d]) if (Cost(leave, Flight(k)).Weighed is var c && c < weighed[i]) { weighed[i] = c; at = k; }
                length[i] = Flight(at);
            }
            costs[i] = new(leave, best < 0 ? double.PositiveInfinity : Cost(leave, length[i]).Spent); progress?.Report((i + 1.0) / (dates + 2));
        }

        // A window is the cheapest date for a good while either way. One that is closing still counts if it is not much dearer than the rest.
        double cheapest = weighed.Min(); var windows = new List<TransferWindow>(); int reach = DatesPerCycle * 3 / 10;
        for (int i = 0; i <= dates && double.IsFinite(cheapest); i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (!double.IsFinite(weighed[i]) || i == 0 && weighed[0] > 1.15 * cheapest || i == dates) continue;
            bool lowest = true; for (int j = Math.Max(0, i - reach); lowest && j <= Math.Min(dates, i + reach); j++) lowest = weighed[j] > weighed[i] || j == i || weighed[j] == weighed[i] && j > i;
            if (!lowest) continue;
            // It stays between the dates on either side: from the far worlds inward the cost falls ever so slowly along a line of dates and flights that
            // has no end, and following it in small steps would take minutes.
            double date = now + step * i; (double Cost, double Leave, double Flight) best = (weighed[i], date, length[i]);
            for (double size = 1; size > 1e-4; )
            {
                cancel.ThrowIfCancellationRequested();
                var last = best; double a = step * size, b = best.Flight * .025 * size;
                foreach (var (x, y) in ((double, double)[])[(a, 0), (-a, 0), (0, b), (0, -b), (a, -b), (-a, b)])
                    if (Math.Abs(last.Leave + x - date) <= step && Cost(last.Leave + x, last.Flight + y).Weighed is var c && c < best.Cost) best = (c, last.Leave + x, last.Flight + y);
                if (best == last) size /= 2;
            }
            if (windows.Count > 0 && best.Leave - windows[^1].DepartureSeconds < .25 * cycle) continue;
            if (Describe(from, to, best.Leave, best.Flight, parking, up) is { } window) windows.Add(window);
        }
        // The chart goes through the windows themselves, which fall between its dates.
        progress?.Report(1); return new(windows, [.. costs.Concat(windows.Select(w => new DepartureCost(w.DepartureSeconds, w.TotalDeltaV))).OrderBy(c => c.DepartureSeconds)]);
    }

    // ---- straight from a moon -------------------------------------------

    /// <summary>What it takes to leave a moon's orbit straight for a neighbour of its planet, and the best moment within a turn of the
    /// moon round the date of a window. The moon's own speed helps when it happens to be going the right way.</summary>
    internal static (double DeltaV, double AtSeconds)? LeavingMoon(CelestialBody moon, double radius, in Vec3d excess, double around, double earliest)
    {
        if (moon.Parent is not { } planet || moon.Orbit is not { } own) return null;
        double least = double.PositiveInfinity, at = around; Vec3d way = excess;
        double Cost(double t) => t >= earliest && FromMoonsPlace(moon, planet, way, t) is { } extra ? Leaving(moon, radius, extra.Length) : double.PositiveInfinity;
        for (int i = -90; i <= 90; i++) { double t = around + own.Period * i / 180, cost = Cost(t); if (cost < least) { least = cost; at = t; } }
        for (double step = own.Period / 180; step > 30; step /= 2) foreach (double t in (double[])[at - step, at + step]) if (Cost(t) is var c && c < least) { least = c; at = t; }
        return double.IsFinite(least) ? (least, at) : null;
    }

    /// <summary>Speed needed beyond the moon's own, on top of escaping it, for a path that leaves its planet with a given velocity.</summary>
    private static Vec3d? FromMoonsPlace(CelestialBody moon, CelestialBody planet, in Vec3d excess, double t)
    {
        var m = moon.ParentRelativeState(t); double r = m.Position.Length, v = excess.Length; Vec3d up = m.Position / r, way = excess / v; double along = 1 + Vec3d.Dot(up, way); if (along < 1e-3) return null;
        double d = Math.Sqrt(1 + 4 * planet.GravitationalParameter / (r * v * v * along)); Vec3d needed = (way * (d + 1) + up * (d - 1)) * (v / 2);
        if (Vec3d.Dot(needed, up) < 0)
        {
            // Round the back of the planet is a fine way out as long as it misses.
            double h = Vec3d.Cross(m.Position, needed).Length, mu = planet.GravitationalParameter, e = Math.Sqrt(1 + v * v * h * h / (mu * mu)); if (h * h / mu / (1 + e) < planet.PhysicsEntryRadius) return null;
        }
        return needed - m.Velocity;
    }

    /// <summary>The burn that leaves orbit round a moon for another world altogether, without stopping at the moon's planet.</summary>
    /// <param name="window">A window from the moon's planet to the target.</param>
    public static PlannedBurn? EjectFromMoon(CelestialBody moon, in OrbitalElements orbit, SimClock clock, CelestialBody target, TransferWindow window, double? passAltitude = null)
    {
        ArgumentNullException.ThrowIfNull(moon); ArgumentNullException.ThrowIfNull(clock); ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(window);
        if (moon.Parent is not { Parent: { } centre } planet || planet.Name != window.From || orbit.IsHyperbolic) return null;
        double earliest = clock.CurrentSeconds + orbit.Period / 2 + 60; var path = orbit; if (LeavingMoon(moon, orbit.SemiMajorAxis, window.Excess, Math.Max(window.DepartureSeconds, earliest), earliest) is not { } best) return null;
        double turn = moon.Orbit!.Value.Period;
        for (int lap = 0; lap < 6; lap++)
        {
            Vec3d excess = window.Excess; PlannedManeuver? node = null; bool arrived = false; double around = best.AtSeconds + lap * turn;
            for (int round = 0; round < 16; round++)
            {
                if (FromMoonsPlace(moon, planet, excess, around) is not { } extra || Escape(moon, path, around, extra, clock) is not { } burn) break;
                node = burn; if (Handover(moon, After(moon, path, burn, clock), clock, burn.Tick) is not { } first || first.Body != planet
                    || Handover(planet, first.Orbit, clock, first.Tick) is not { } away || away.Body != centre) { node = null; break; }
                if (arrived) break;
                double left = clock.ToSeconds(new(away.Tick)), arrival = Math.Max(window.ArrivalSeconds, left + 1); var now = OrbitalMechanics.ToStateVectors(away.Orbit, left);
                if (Lambert.Solve(now.Position, Aim(target, now, left, arrival, centre, passAltitude), arrival - left, centre.GravitationalParameter, Vec3d.Cross(now.Position, now.Velocity)) is not { } wanted) { node = null; break; }
                Vec3d error = wanted.Departure - now.Velocity; excess += error * .9; arrived = error.Length < 1;
            }
            if (node is not null && arrived) return Burn(node, $"Leave {moon.Name} for {target.Name}", clock, window.ArrivalSeconds);
        }
        return null;
    }

    // ---- a departure gone wrong -----------------------------------------

    /// <summary>Puts a departure right while the craft is still close: after an engine that burned for a sixth of an orbit, or one that
    /// was shut down early. Near the planet it costs a fraction of what the same mistake costs once out of its reach.</summary>
    public static PlannedBurn? SteerOut(CelestialBody parent, in OrbitalElements orbit, SimClock clock, CelestialBody target, double atSeconds, double? passAltitude = null, double? arriveBy = null)
    {
        ArgumentNullException.ThrowIfNull(parent); ArgumentNullException.ThrowIfNull(clock); ArgumentNullException.ThrowIfNull(target);
        if (parent.Parent is not { } centre || target.Parent != centre || parent.Orbit is not { } home || target.Orbit is not { } away) return null;
        long tick = Tick(clock, atSeconds); if (tick <= clock.TickCount) return null;
        double at = clock.ToSeconds(new(tick)), mu = parent.GravitationalParameter, least = double.PositiveInfinity, flight = 0; var path = orbit; var here = OrbitalMechanics.ToStateVectors(path, at);
        double r = here.Position.Length, hohmann = Math.PI * Math.Sqrt(Math.Pow((home.SemiMajorAxis + Math.Abs(away.SemiMajorAxis)) / 2, 3) / centre.GravitationalParameter); Vec3d up = here.Position / r;
        Vec3d? Kick(Vec3d excess)
        {
            double v = excess.Length; Vec3d way = excess / v; double along = 1 + Vec3d.Dot(up, way); if (along < 1e-6) return null;
            double d = Math.Sqrt(1 + 4 * mu / (r * v * v * along)); Vec3d needed = (way * (d + 1) + up * (d - 1)) * (v / 2);
            if (Vec3d.Dot(needed, up) < 0)
            {
                double h = Vec3d.Cross(here.Position, needed).Length, e = Math.Sqrt(1 + v * v * h * h / (mu * mu)); if (h * h / mu / (1 + e) < parent.PhysicsEntryRadius) return null;
            }
            return needed - here.Velocity;
        }
        bool comet = Passage.IsPassing(target); double weight = comet ? 0 : target.Atmosphere is null ? 1 : .4, latest = arriveBy ?? double.PositiveInfinity;
        double shortest = (comet ? .01 : .35) * hohmann, longest = Math.Max(shortest, Math.Min((comet ? 2.4 : 1.8) * hohmann, latest - at));
        double Price(double time) => time > 0 && at + time <= latest && Excess(parent, target, at, time) is { } x && Kick(x.Out) is { } k ? k.Length + weight * Stopping(target, x.In.Length) : double.PositiveInfinity;
        for (int i = 0; i <= 160; i++) { double time = shortest * Math.Pow(longest / shortest, i / 160.0), cost = Price(time); if (cost < least) { least = cost; flight = time; } }
        if (!double.IsFinite(least)) return null;
        for (double step = flight * .01; step > 60; step /= 2) foreach (double time in (double[])[flight - step, flight + step]) if (Price(time) is var c && c < least) { least = c; flight = time; }
        Vec3d want = Excess(parent, target, at, flight)!.Value.Out; PlannedManeuver? node = null; bool arrived = false; double arrival = at + flight;
        for (int round = 0; round < 16; round++)
        {
            if (Kick(want) is not { } push) return null;
            node = Node(path, clock, tick, push); if (Handover(parent, After(parent, path, node, clock), clock, tick) is not { } out_ || out_.Body != centre) return null;
            if (arrived) return Burn(node, $"Steer for {target.Name}", clock, arrival);
            double left = clock.ToSeconds(new(out_.Tick)); var now = OrbitalMechanics.ToStateVectors(out_.Orbit, left); if (arrival <= left) return null;
            if (Lambert.Solve(now.Position, Aim(target, now, left, arrival, centre, passAltitude), arrival - left, centre.GravitationalParameter, Vec3d.Cross(now.Position, now.Velocity)) is not { } wanted) return null;
            Vec3d error = wanted.Departure - now.Velocity; want += error; arrived = error.Length < .5;
        }
        return null;
    }
}
