using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>The way a craft is on: round what, along which orbit, and where it is meant to arrive.</summary>
/// <param name="To">The world at the end of it, or null for a craft that is not going anywhere in particular.</param>
/// <param name="ArriveAt">When, clock seconds; without a destination, how far ahead it is worth looking.</param>
public sealed record StrayRoute(CelestialBody Centre, OrbitalElements Orbit, CelestialBody? To, double ArriveAt)
{
    /// <summary>What stopping at the end takes on the present path, m/s. Zero where nobody stops.</summary>
    public double Stop { get; } = To is null || Passage.IsPassing(To) ? 0
        : Detours.Stopping(To, (OrbitalMechanics.ToStateVectors(Orbit, ArriveAt).Velocity - To.ParentRelativeState(ArriveAt).Velocity).Length);

    /// <summary>Longest stretch of an aimless orbit to look along, seconds: a year at home.</summary>
    private const double Horizon = 9.2e6;

    /// <summary>The route of a craft, or null when it is not going round something by itself.</summary>
    /// <param name="wanted">Where the pilot says it is going. Otherwise it is the first world this path runs into.</param>
    public static StrayRoute? Of(TripStart start, string? wanted)
    {
        ArgumentNullException.ThrowIfNull(start); if (start.Orbit is not { } orbit) return null; var centre = start.Here; double now = start.Clock.CurrentSeconds;
        var aimless = new StrayRoute(centre, orbit, null, now + Math.Min(Horizon, orbit.Period));
        var to = start.System.Bodies.FirstOrDefault(b => b.Name == wanted); while (to is not null && to.Parent != centre) to = to.Parent;
        if (to is null && TrajectoryPredictor.NextSoiTransition(centre, orbit, start.Clock, start.Clock.Now, out var next) is not null && next?.Parent == centre) to = next;
        if (to?.Orbit is not { } away) return aimless;
        double ahead = TransferPlanner.TimeAhead(orbit, away, now); var near = TrajectoryPlan.Closest(centre, orbit, t => to.ParentRelativeState(t), now, now + ahead);
        // An orbit that comes nowhere near it does not lead there, whatever the pilot has in mind.
        return near.Distance > .25 * away.SemiMajorAxis || near.TimeSeconds - now < 60 ? aimless : new(centre, orbit, to, near.TimeSeconds);
    }
}

/// <summary>Going by way of something small, and what it comes to.</summary>
/// <param name="Push">The burn that leads there, m/s.</param>
/// <param name="Back">The one at the pass that leads on to where the craft was going.</param>
/// <param name="Cost">Everything it adds to the trip, m/s, with whatever stopping at the end costs more or less because of it.</param>
public sealed record Detour(double LeaveAt, double PassAt, double ArriveAt, double Push, double Back, double Cost, double PassSpeed);

/// <summary>A stray that comes into view on the way.</summary>
internal sealed record Sighting(double At, Stray Stray, Detour Detour);

/// <summary>Works out which strays a craft can pass and what that costs, on the orbits as they are.</summary>
/// <remarks>Three points and two arcs between them (<see cref="Lambert"/>): from here to where the stray will be, and on from there to where the
/// destination will be. The dates of both are moved about until the sum is as small as it gets.</remarks>
public static class Detours
{
    /// <summary>Time to turn round and light the engine, seconds.</summary>
    internal const double Lead = 1800;
    /// <summary>The sky is looked over this often, seconds of clock time: four days at home.</summary>
    internal const double Look = 4 * 21600;
    /// <summary>With less time than this between two points a burn is not steering any more.</summary>
    private const double Brief = 21600;
    /// <summary>This close to the end the destination has the say, seconds.</summary>
    private const double Late = 8 * 21600;
    private const int Dates = 40;

    internal static double Stopping(CelestialBody at, double speed)
    { double r = TransferEstimates.LowOrbitRadius(at), mu = at.GravitationalParameter; return Math.Sqrt(speed * speed + 2 * mu / r) - Math.Sqrt(mu / r); }

    /// <summary>The cheapest way past a stray, or null when there is none for less than a limit.</summary>
    /// <param name="leaveAt">When the first burn is made.</param>
    public static Detour? Best(StrayRoute route, in OrbitalElements stray, double leaveAt, double limit)
    {
        ArgumentNullException.ThrowIfNull(route); double span = route.ArriveAt - leaveAt; if (span < 4 * Brief) return null;
        var orbit = stray; var here = OrbitalMechanics.ToStateVectors(route.Orbit, leaveAt); Vec3d way = Vec3d.Cross(here.Position, here.Velocity); double mu = route.Centre.GravitationalParameter;
        double anyway = route.To is null ? 0 : Anyway(route, here, leaveAt), step = .94 * span / Dates;
        Detour? Try(double pass, double arrive)
        {
            if (pass - leaveAt < Brief || route.To is not null && arrive - pass < Late) return null;
            var there = OrbitalMechanics.ToStateVectors(orbit, pass); if (Lambert.Solve(here.Position, there.Position, pass - leaveAt, mu, way) is not { } first) return null;
            double push = (first.Departure - here.Velocity).Length, speed = (first.Arrival - there.Velocity).Length; if (route.To is not { } to) return new(leaveAt, pass, arrive, push, 0, push, speed);
            var end = to.ParentRelativeState(arrive); if (Lambert.Solve(there.Position, end.Position, arrive - pass, mu, way) is not { } on) return null;
            // A gentler arrival is luck. It could have been had without the detour, so it is not counted in its favour.
            double back = (on.Departure - first.Arrival).Length, stop = Passage.IsPassing(to) ? 0 : Math.Max(0, Stopping(to, (on.Arrival - end.Velocity).Length) - route.Stop);
            return new(leaveAt, pass, arrive, push, back, Math.Max(push / 4, push + back + stop - anyway), speed);
        }
        // A look at every date first; only the dips are worth the trouble of finding the very best moment.
        var dates = new Detour?[Dates + 1];
        for (int i = 0; i <= Dates; i++)
        {
            double pass = leaveAt + .03 * span + step * i, miss = (OrbitalMechanics.ToStateVectors(orbit, pass).Position - OrbitalMechanics.ToStateVectors(route.Orbit, pass).Position).Length;
            // Whoever is this far off by then cannot be reached with a push worth making.
            if (miss <= 3 * limit * (pass - leaveAt)) dates[i] = Try(pass, route.ArriveAt);
        }
        Detour? best = null; double CostAt(int i) => i < 0 || i > Dates ? double.PositiveInfinity : dates[i]?.Cost ?? double.PositiveInfinity;
        foreach (int i in Enumerable.Range(0, Dates + 1).Where(i => dates[i] is not null && CostAt(i) <= CostAt(i - 1) && CostAt(i) < CostAt(i + 1)).OrderBy(CostAt).Take(3))
        {
            var found = dates[i]!; double a = step / 2, b = route.To is null ? 0 : span * .02; if (found.Cost > 6 * limit) break;
            for (int round = 0; round < 24 && a > 300; round++)
            {
                var last = found;
                foreach (var (x, y) in ((double, double)[])[(a, 0), (-a, 0), (0, b), (0, -b)]) if ((x != 0 || y != 0) && Try(last.PassAt + x, last.ArriveAt + y) is { } next && next.Cost < found.Cost) found = next;
                if (found == last) { a /= 2; b /= 2; }
            }
            if (found.Cost < (best?.Cost ?? limit)) best = found;
        }
        return best;
    }

    /// <summary>What it takes to arrive without a detour. A craft that still has to correct its aim would have paid for that in any case.</summary>
    private static double Anyway(StrayRoute route, in OrbitalState here, double leaveAt)
    {
        double least = double.PositiveInfinity, span = route.ArriveAt - leaveAt; var to = route.To!; Vec3d way = Vec3d.Cross(here.Position, here.Velocity);
        for (int i = -8; i <= 8; i++)
        {
            double arrive = route.ArriveAt + span * i * .01; var end = to.ParentRelativeState(arrive);
            if (Lambert.Solve(here.Position, end.Position, arrive - leaveAt, route.Centre.GravitationalParameter, way) is not { } path) continue;
            double stop = Passage.IsPassing(to) ? 0 : Math.Max(0, Stopping(to, (path.Arrival - end.Velocity).Length) - route.Stop); least = Math.Min(least, (path.Departure - here.Velocity).Length + stop);
        }
        return double.IsFinite(least) ? least : 0;
    }

    /// <summary>Everything that will come into view along a route and could be passed for less than the family's limit, soonest first.</summary>
    /// <param name="sharper">How much further than usual somebody is looking.</param>
    internal static List<Sighting> Along(StrayRoute route, IReadOnlyList<StrayField> fields, double from, double sharper, Func<string, bool> known, CancellationToken stop)
    {
        var found = new List<Sighting>(); var looks = new List<(double At, Vec3d Here, double Far)>();
        // Always the same moments, wherever the search begins, so that a small correction does not change what is seen when.
        for (double t = Math.Max(from, (Math.Floor(from / Look) + 1) * Look); t < route.ArriveAt; t = (Math.Floor(t / Look + .5) + 1) * Look)
        { var at = OrbitalMechanics.ToStateVectors(route.Orbit, t).Position; looks.Add((t, at, at.Length)); }
        foreach (var field in fields)
        {
            if (field.Family.Around != route.Centre.Name) continue;
            for (int i = 0; i < field.Count; i++)
            {
                if ((i & 255) == 0) stop.ThrowIfCancellationRequested(); ref readonly var orbit = ref field.OrbitOf(i); double low = orbit.PeriapsisRadius, high = orbit.ApoapsisRadius;
                foreach (var (at, here, far) in looks)
                {
                    double sight = sharper * field.SightOf(i, low); if (far + sight < low || far - sight > high) continue;
                    var there = OrbitalMechanics.ToStateVectors(orbit, at).Position; double star = there.Length; if ((there - here).Length > sharper * field.SightOf(i, star)) continue;
                    if (!known($"{field.Family.Id}/{i}") && Best(route, orbit, at + Lead, field.Family.Limit) is { } way) found.Add(new(at, field[i], way));
                    break;
                }
            }
        }
        found.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : a.Detour.Cost != b.Detour.Cost ? a.Detour.Cost.CompareTo(b.Detour.Cost) : string.CompareOrdinal(a.Stray.Id, b.Stray.Id)); return found;
    }

    /// <summary>The burn that leads to a stray, ready for the flight plan. It aims a little to the sunny side.</summary>
    internal static PlannedBurn? Burn(StrayRoute route, SimClock clock, Stray stray, string name, Detour way)
    {
        long tick = TransferPlanner.Tick(clock, way.LeaveAt); if (tick <= clock.TickCount) return null;
        double at = clock.ToSeconds(new(tick)); var here = OrbitalMechanics.ToStateVectors(route.Orbit, at); var there = stray.At(way.PassAt).Position;
        Vec3d aim = there - there.Normalized() * Math.Min(.02 * stray.Family.Pass, 60 * stray.Radius);
        return Lambert.Solve(here.Position, aim, way.PassAt - at, route.Centre.GravitationalParameter, Vec3d.Cross(here.Position, here.Velocity)) is { } path
            ? TransferPlanner.Burn(TransferPlanner.Node(route.Orbit, clock, tick, path.Departure - here.Velocity), $"Go by way of {name}", clock, way.PassAt) : null;
    }
}
