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
    /// <param name="swing">What the pass at the far end is for: only days on which it can be had count.</param>
    public static DepartureCalendar? Calendar(CelestialBody from, CelestialBody to, double now, int cycles = 4, double? parkingRadius = null,
        Vec3d? parkingNormal = null, double? arriveBy = null, IProgress<double>? progress = null, CancellationToken cancel = default, Swing? swing = null)
    {
        ArgumentNullException.ThrowIfNull(from); ArgumentNullException.ThrowIfNull(to);
        if (from == to || from.Parent is not { } centre || to.Parent != centre || from.Orbit is not { } home || to.Orbit is not { } away) return null;
        if (Facing(from, to)) return Crossings(from, to, now, parkingRadius, parkingNormal);
        double parking = parkingRadius ?? TransferEstimates.LowOrbitRadius(from); Vec3d up = parkingNormal ?? Vec3d.UnitY;
        bool comet = Passage.IsPassing(to); double cycle = comet ? home.Period : 1 / Math.Abs(1 / home.Period - 1 / away.Period);
        // Something that comes by once is worth looking for until it has: that is the end of the calendar.
        if (comet) { double ahead = arriveBy is { } end ? Math.Max(1, end - now) : cycle; cycles = (int)Math.Clamp(Math.Ceiling(ahead / cycle), 1, 4); cycle = Math.Min(cycle, ahead / cycles); }
        double r1 = home.SemiMajorAxis, r2 = comet ? r1 : away.SemiMajorAxis;
        double hohmann = Math.PI * Math.Sqrt(Math.Pow((r1 + r2) / 2, 3) / centre.GravitationalParameter);
        double shortest = swing is not null ? .5 * hohmann : comet ? .01 * hohmann : .35 * hohmann, longest = (swing is not null ? 7 : comet ? 2.4 : 1.6) * hohmann, latest = arriveBy ?? double.PositiveInfinity;
        // Air at the far end can do most of the stopping, so it counts for less there.
        double weight = comet ? 0 : to.Atmosphere is null ? 1 : .4;
        // Standing still just outside our own reach until it comes would be cheapest, but nobody can aim a craft that barely gets away.
        double slowest = .2 * Math.Sqrt(2 * from.GravitationalParameter / parking);
        // Whatever leaves at all still has this much at the edge of our reach. A trip that asks for less cannot be flown, however cheap it looks.
        double least = Math.Sqrt(3 * from.GravitationalParameter / from.SoiRadius);
        (double Weighed, double Spent) Cost(double leave, double flight)
        {
            if (leave < now || flight < shortest || leave + flight > latest || Excess(from, to, leave, flight) is not { } x)
                return (double.PositiveInfinity, double.PositiveInfinity);
            if (x.Out.Length < (comet ? Math.Max(slowest, least) : least) || swing is not null && swing.Pass(to, leave + flight, x.In) is null) return (double.PositiveInfinity, double.PositiveInfinity);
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
    /// <param name="up">Which way up the orbit being left is. The way out turns with the moon, so a slanted orbit is cheap to leave at some moments and dear at others.</param>
    /// <param name="excess">Velocity with which to leave the planet's reach, against the planet.</param>
    /// <param name="within">Looks only this far either way at first, for a moment close to one that is known.</param>
    internal static (double DeltaV, double AtSeconds)? LeavingMoon(CelestialBody moon, double radius, Vec3d up, in Vec3d excess, double around, double earliest, double within = 0)
    {
        if (moon.Parent is not { } planet || moon.Orbit is not { } own) return null;
        double least = double.PositiveInfinity, at = around; Vec3d way = FarAway(planet, excess);
        double Cost(double t) => t >= earliest && FromMoonsPlace(moon, planet, way, t) is { } extra
            ? Leaving(moon, radius, FarAway(moon, extra), up) : double.PositiveInfinity;
        if (within > 0) least = Cost(at); else for (int i = -90; i <= 90; i++) { double t = around + own.Period * i / 180, cost = Cost(t); if (cost < least) { least = cost; at = t; } }
        for (double step = within > 0 ? within : own.Period / 180; step > 30; step /= 2) foreach (double t in (double[])[at - step, at + step]) if (Cost(t) is var c && c < least) { least = c; at = t; }
        return double.IsFinite(least) ? (least, at) : null;
    }

    /// <summary>Speed needed beyond the moon's own, on top of escaping it, for a path that leaves its planet with a given velocity.</summary>
    private static Vec3d? FromMoonsPlace(CelestialBody moon, CelestialBody planet, in Vec3d excess, double t)
    {
        var m = moon.ParentRelativeState(t); return Outwards(planet, m.Position, excess) - m.Velocity;
    }

    /// <summary>The velocity at a place round a planet that leaves it with a given one.</summary>
    private static Vec3d? Outwards(CelestialBody planet, in Vec3d from, in Vec3d excess)
    {
        double r = from.Length, v = excess.Length; Vec3d up = from / r, way = excess / v; double along = 1 + Vec3d.Dot(up, way); if (along < 1e-3) return null;
        double d = Math.Sqrt(1 + 4 * planet.GravitationalParameter / (r * v * v * along)); Vec3d needed = (way * (d + 1) + up * (d - 1)) * (v / 2);
        if (Vec3d.Dot(needed, up) < 0)
        {
            // Round the back of the planet is a fine way out as long as it misses.
            double h = Vec3d.Cross(from, needed).Length, mu = planet.GravitationalParameter, e = Math.Sqrt(1 + v * v * h * h / (mu * mu)); if (h * h / mu / (1 + e) < planet.PhysicsEntryRadius) return null;
        }
        return needed;
    }

    /// <summary>The burn that leaves orbit round a moon for another world altogether, without stopping at the moon's planet.</summary>
    /// <param name="window">A window from the moon's planet to the target.</param>
    public static PlannedBurn? EjectFromMoon(CelestialBody moon, in OrbitalElements orbit, SimClock clock, CelestialBody target, TransferWindow window, double? passAltitude = null, Swing? swing = null)
    {
        ArgumentNullException.ThrowIfNull(moon); ArgumentNullException.ThrowIfNull(clock); ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(window);
        if (moon.Parent is not { Parent: { } centre } planet || planet.Name != window.From || orbit.IsHyperbolic) return null;
        double earliest = clock.CurrentSeconds + orbit.Period / 2 + 60; var path = orbit; if (LeavingMoon(moon, orbit.SemiMajorAxis, Normal(orbit, clock.CurrentSeconds), window.Excess, Math.Max(window.DepartureSeconds, earliest), earliest) is not { } best) return null;
        double turn = moon.Orbit!.Value.Period; Vec3d up = Normal(orbit, clock.CurrentSeconds); PlannedBurn? cheapest = null;
        // The window counts from the planet's own place, but it takes a while to get out of its reach, so an earlier start can suit it better.
        int early = (int)(planet.SoiRadius / window.Excess.Length / turn); int[] laps = [.. new[] { 0, -early, -early / 2, 1, 2, 3, 4, 5 }.Distinct()];
        foreach (double day in ArrivalDays(window, target))
            foreach (int lap in laps)
            {
                double around = best.AtSeconds + lap * turn; Vec3d way = window.Excess; if (around < earliest) continue;
                // The way out that is found can be another than the one the moment was chosen for. Then another moment suits it better.
                for (int again = 0; again < 3 && Start(around, way, day) is { } found; again++)
                {
                    if (cheapest is null || found.Burn.DeltaV < cheapest.DeltaV) cheapest = found.Burn;
                    if (cheapest.DeltaV < Fair * best.DeltaV) return cheapest;
                    if (LeavingMoon(moon, path.SemiMajorAxis, up, found.Excess, around, earliest) is not { } better) break;
                    around = better.AtSeconds; way = found.Excess;
                }
            }
        return cheapest is { } burn && burn.DeltaV < Dear * best.DeltaV ? cheapest : null;

        (PlannedBurn Burn, Vec3d Excess)? Start(double around, Vec3d way, double day)
        {
            var aim = new Homing(way); bool arrived = false; Vec3d? edge = null; double near = around, off = double.PositiveInfinity;
            for (int round = 0; round < 24; round++)
            {
                // From deep down a metre per second more or less at the moon is ten of them far out. So the way past the planet is put right first, where the moon lets go.
                Vec3d wanted = FarAway(planet, aim.Excess);
                // Another way out is another moment as well: the moon has to be where that way begins.
                if (off > 20 && round > 0) { if (LeavingMoon(moon, path.SemiMajorAxis, up, aim.Excess, near, earliest, moon.Orbit!.Value.Period / 24) is not { } moment) return null; near = moment.AtSeconds; edge = null; }
                if ((edge ??= FromMoonsPlace(moon, planet, wanted, near)) is not { } begin) return null; var push = new Homing(begin); PlannedManeuver? burn = null; (CelestialBody Body, OrbitalElements Orbit, long Tick) first = default;
                for (int put = 0; put < 12; put++)
                {
                    if (Escape(moon, path, near, FarAway(moon, push.Excess), clock) is not { } tried
                        || Handover(moon, After(moon, path, tried, clock), clock, tried.Tick) is not { } let || let.Body != planet) return null;
                    burn = tried; first = let; near = clock.ToSeconds(new(tried.Tick)); double t = clock.ToSeconds(new(let.Tick)); var there = OrbitalMechanics.ToStateVectors(let.Orbit, t);
                    if (Outwards(planet, there.Position, wanted) is not { } needed) return null;
                    Vec3d lacks = needed - there.Velocity; edge = push.Excess; if (lacks.Length < .05) break; push.Learn(lacks);
                }
                if (burn is null || Handover(planet, first.Orbit, clock, first.Tick) is not { } away || away.Body != centre) return null;
                if (arrived) return (Burn(burn, $"Leave {moon.Name} for {target.Name}", clock, day), aim.Excess);
                if (Missing(target, away.Orbit, clock.ToSeconds(new(away.Tick)), day, centre, passAltitude, swing) is not { } missing) return null;
                off = missing.Length; arrived = off < 1; aim.Learn(missing);
            }
            return null;
        }
    }

    /// <summary>What is left far away of a speed at the edge of a world's reach, where it still holds back a good part of it.</summary>
    private static Vec3d FarAway(CelestialBody body, in Vec3d edge) => edge * Math.Sqrt(Math.Max(1e-4, 1 - 2 * body.GravitationalParameter / body.SoiRadius / edge.LengthSquared));

    // ---- finding the start that leads there ------------------------------

    /// <summary>A burn up to so many times what was offered is taken without looking for a better one, and one dearer than the second is no answer to the offer.</summary>
    private const double Fair = 1.1, Dear = 1.5;

    /// <summary>The days of arrival to try, the one that was offered first. Half way round the sun from a world a little change of place asks for quite another path, and
    /// leaving the reach of a big planet takes a craft far from where the planet is: then nothing, or nothing cheap, leads there on the day itself. What comes by once will not wait.</summary>
    private static IEnumerable<double> ArrivalDays(TransferWindow window, CelestialBody target)
    {
        yield return window.ArrivalSeconds; if (Passage.IsPassing(target)) yield break;
        for (int i = 1; i <= 8; i++) { double shift = .02 * i * (window.ArrivalSeconds - window.DepartureSeconds); yield return window.ArrivalSeconds + shift; yield return window.ArrivalSeconds - shift; }
    }

    /// <summary>What a path that has left its planet still lacks to be at the target on a day.</summary>
    private static Vec3d? Missing(CelestialBody target, in OrbitalElements away, double left, double arrival, CelestialBody centre, double? passAltitude, Swing? swing = null)
    {
        var now = OrbitalMechanics.ToStateVectors(away, left); double day = Math.Max(arrival, left + 1);
        if (OfPair(target)) return Into(target, now.Position, left, day, target.Radius + (passAltitude ?? PassingAltitude(target))) is { } fall ? fall.Departure - now.Velocity : null;
        return Aim(target, now, left, day, centre, passAltitude, swing: swing) is { } spot && Lambert.Solve(now.Position, spot, day - left, centre.GravitationalParameter, Vec3d.Cross(now.Position, now.Velocity)) is { } path ? path.Departure - now.Velocity : null;
    }

    /// <summary>Tries one start after another. A big planet bends the way out so much that adding what is missing at the end can make it worse, so
    /// every try teaches this what the last change really did (Broyden's method).</summary>
    private sealed class Homing(Vec3d excess)
    {
        // How the start has to change for each part of what is missing, by columns.
        private Vec3d _x = Vec3d.UnitX, _y = Vec3d.UnitY, _z = Vec3d.UnitZ, _step, _missed; private bool _tried;
        public Vec3d Excess { get; private set; } = excess;
        private Vec3d Change(in Vec3d missing) => _x * missing.X + _y * missing.Y + _z * missing.Z;
        public void Learn(in Vec3d missing)
        {
            if (_tried)
            {
                Vec3d did = Change(_missed - missing); double scale = Vec3d.Dot(_step, did);
                if (Math.Abs(scale) > 1e-9 * _step.LengthSquared) { Vec3d off = (_step - did) / scale; _x += off * Vec3d.Dot(_step, _x); _y += off * Vec3d.Dot(_step, _y); _z += off * Vec3d.Dot(_step, _z); }
            }
            _tried = true; _missed = missing; _step = Change(missing); double most = .3 * Excess.Length; if (_step.Length > most) _step *= most / _step.Length; Excess += _step;
        }
    }

    // ---- a departure gone wrong -----------------------------------------

    /// <summary>Puts a departure right while the craft is still close: after an engine that burned for a sixth of an orbit, or one that
    /// was shut down early. Near the planet it costs a fraction of what the same mistake costs once out of its reach.</summary>
    public static PlannedBurn? SteerOut(CelestialBody parent, in OrbitalElements orbit, SimClock clock, CelestialBody target, double atSeconds, double? passAltitude = null, double? arriveBy = null, Swing? swing = null)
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
        double shortest = (swing is not null ? .5 : comet ? .01 : .35) * hohmann, longest = Math.Max(shortest, Math.Min((swing is not null ? 7 : comet ? 2.4 : 1.8) * hohmann, latest - at));
        double Price(double time) => time > 0 && at + time <= latest && Excess(parent, target, at, time) is { } x && (swing is null || swing.Pass(target, at + time, x.In) is not null) && Kick(x.Out) is { } k ? k.Length + weight * Stopping(target, x.In.Length) : double.PositiveInfinity;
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
            if (Missing(target, out_.Orbit, left, arrival, centre, passAltitude, swing) is not { } error) return null;
            want += error; arrived = error.Length < .5;
        }
        return null;
    }
}
