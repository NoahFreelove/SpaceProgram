using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>Another craft as something to go to.</summary>
/// <param name="Body">The world it goes round, or stands on.</param>
/// <param name="Orbit">Null on the ground.</param>
/// <param name="Room">Distance between the two at which hulls could touch, m.</param>
public sealed record MeetingTarget(string Name, string Body, OrbitalElements? Orbit, double Room)
{
    internal static MeetingTarget? Of(FlightSession flight, string? name)
    {
        if (name is null || flight.Crafts.FirstOrDefault(c => c.VesselName == name && c != flight.Active) is not { } craft) return null;
        var vessel = craft.Vessel; double now = flight.Clock.CurrentSeconds; OrbitalElements? orbit = null;
        if (vessel.Mode == VesselMode.Rails) orbit = vessel.Orbit;
        else if (vessel.Mode == VesselMode.Physics)
        {
            var s = vessel.ParentRelativeState(now);
            try { orbit = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity, vessel.Parent.GravitationalParameter, now); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
        }
        return new(name, vessel.Parent.Name, orbit, flight.RoomBetween(flight.Active, craft));
    }
    public OrbitalState StateAt(double seconds) => OrbitalMechanics.ToStateVectors(Orbit!.Value, seconds);
}

/// <summary>How two craft stand to each other.</summary>
/// <param name="Tilt">Angle between the two orbits, radians; from the ground, between the other orbit and the equator.</param>
/// <param name="Pass">Nearest pass on the present course, if both stay as they are.</param>
/// <param name="Heading">Which way to launch to come out in the other orbit, degrees; only on the ground.</param>
public sealed record MeetingState(string Body, double Distance, double RelativeSpeed, double Tilt, ClosestApproach? Pass, double Room, double? Heading = null);

/// <summary>Meeting another craft, one burn at a time: lean the orbit the same way, set out so that both come to the same place,
/// lose the speed between the two there, and close the last stretch slowly.</summary>
/// <remarks>Pure functions of a <see cref="TripStart"/>, like <see cref="TripPlanner"/>, which hands over to this one.</remarks>
public static class MeetingPlanner
{
    /// <summary>A pass nearer than this counts as having arrived; what is left is flown slowly, m.</summary>
    public const double Near = 2500;
    /// <summary>Orbits leaning this little apart are as good as one plane, radians.</summary>
    private const double SamePlane = .003;
    /// <summary>In step: no burn is worth it for less, m/s.</summary>
    private const double InStep = .35;
    private const double Lead = 45;

    /// <summary>Distance at which to stop and take over by hand: hulls well clear, everything in sight.</summary>
    public static double Berth(double room) => Math.Max(50, room + 30);

    public static TripPlan Plan(TripStart start, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(start); var other = start.Other ?? throw new ArgumentException("There is no craft to meet.", nameof(start));
        var here = start.Here; double now = start.Clock.CurrentSeconds;
        var trip = new TripPlan { From = here.Name, To = other.Name, Step = TripStep.Launch,
            Meeting = new(other.Body, double.NaN, double.NaN, 0, null, other.Room) };
        if (other.Body != here.Name) return trip with { Problem = $"{other.Name} is at {other.Body}. Travel there first; the rest is easier from close by." };
        if (other.Orbit is not { } away) return trip with { Problem = $"{other.Name} is on the ground. Land next to it: there is no meeting it from orbit." };
        if (away.IsHyperbolic) return trip with { Problem = $"{other.Name} is on its way out and will not be back." };
        if (away.PeriapsisRadius < here.ClearRadius) return trip with
        { Problem = $"{other.Name} dips into {(here.Atmosphere is null ? "the ground" : "the air")} once a turn. There is no time to meet it." };
        if (start.Orbit is not { } orbit) return FromTheGround(start, trip, away);
        var self = OrbitalMechanics.ToStateVectors(orbit, now); var them = other.StateAt(now);
        double apart = (them.Position - self.Position).Length, speed = (them.Velocity - self.Velocity).Length;
        double tilt = Math.Acos(Math.Clamp(Vec3d.Dot(Normal(self), Normal(them)), -1, 1));
        trip = trip with { Meeting = new(other.Body, apart, speed, tilt, null, other.Room) };
        if (apart > 2 * Near && !start.Steady)
            return orbit.IsHyperbolic || orbit.ApoapsisRadius >= here.SoiRadius ? trip with
            { Step = TripStep.Settle, Burn = TransferPlanner.Capture(here, orbit, start.Clock) } : trip;

        // Close by, the arcs of both orbits are the same arc: distance and speed say it all.
        if (apart <= Math.Max(Near, 3 * Berth(other.Room)) && speed < 12) return Alongside(start, trip, other, orbit, apart, speed);
        var pass = FirstPass(here, orbit, other, now); trip = trip with { Meeting = trip.Meeting! with { Pass = pass } }; progress?.Report(.1);
        cancel.ThrowIfCancellationRequested();
        if (pass.Distance <= Near && pass.TimeSeconds > now + 1)
        {
            // A long way ahead a small push still puts a wide pass right.
            double left = pass.TimeSeconds - now; var better = left > 900 && pass.Distance > 400 ? Trim(start, other, orbit, pass, cancel) : null;
            if (better is { LeaveDeltaV: > .25 and < 4 }) return trip with
            { Step = TripStep.Correct, Burn = better.Burn, NextSeconds = pass.TimeSeconds, Options = [better] };
            return trip with { Step = TripStep.Stop, Burn = Match(start, other, orbit, pass.TimeSeconds), NextSeconds = pass.TimeSeconds,
                Options = [new(now, pass.TimeSeconds - now, 0, pass.RelativeSpeed, 0)] };
        }
        if (tilt > SamePlane) return trip with { Step = TripStep.Tilt, Burn = Lean(start, other, orbit) };
        // Two craft that keep their distance are not on the way to each other, however small it is.
        if (pass.Distance < Math.Min(60_000, .5 * apart) && Trim(start, other, orbit, pass, cancel) is { } fix
            && fix.LeaveDeltaV < Math.Max(6, .25 * pass.RelativeSpeed))
            return trip with { Step = TripStep.Correct, Burn = fix.Burn, NextSeconds = pass.TimeSeconds, Options = [fix] };
        var options = Ways(start, other, orbit, away, progress, cancel);
        return trip with { Step = TripStep.Leave, Options = options, Problem = options.Count > 0 ? null
            : $"No way to {other.Name} was found from this orbit. A rounder one, a little lower or higher than its own, would do." };
    }

    // ---- from the ground ------------------------------------------------

    private static TripPlan FromTheGround(TripStart start, TripPlan trip, in OrbitalElements away)
    {
        var here = start.Here; double now = start.Clock.CurrentSeconds, mu = here.GravitationalParameter;
        Vec3d up = start.Site.Normalized(), axis = here.Rotation?.SpinAxis ?? Vec3d.UnitY, normal = Normal(OrbitalMechanics.ToStateVectors(away, now));
        double tilt = Math.Acos(Math.Clamp(Vec3d.Dot(axis, normal), -1, 1)), day = here.Rotation?.SiderealPeriodSeconds ?? double.PositiveInfinity, wait = 0,
            best = Math.Abs(Vec3d.Dot(up, normal));
        Vec3d at = up;
        // The world carries the site under the other orbit twice a day, if it lies far enough from the poles.
        if (tilt > .02 && double.IsFinite(day))
            for (int i = 0; i < 720; i++)
            {
                Vec3d there = QuatD.FromAxisAngle(axis, 2 * Math.PI * i / 720).Rotate(up); double off = Math.Abs(Vec3d.Dot(there, normal));
                if (off < best - 1e-12) { best = off; wait = day * i / 720; at = there; } else if (best < .01) break;
            }
        Vec3d along = Vec3d.Cross(normal, at).Normalized(), east = Vec3d.Cross(axis, at).Normalized(), north = Vec3d.Cross(at, east);
        double heading = Math.Atan2(Vec3d.Dot(along, east), Vec3d.Dot(along, north)) * 180 / Math.PI;
        double low = TransferEstimates.LowOrbitRadius(here), high = away.SemiMajorAxis, sum = low + high;
        if (Math.Abs(high - low) < 20_000) low = high - 20_000;
        double go = Math.Abs(Math.Sqrt(mu / low) * (Math.Sqrt(2 * high / sum) - 1)), stop = Math.Abs(Math.Sqrt(mu / high) * (1 - Math.Sqrt(2 * low / sum)));
        return trip with { AscentDeltaV = TransferEstimates.Ascent(here, Vec3d.Dot(Vec3d.Cross(axis, at), along)), NextSeconds = now + wait,
            Meeting = trip.Meeting! with { Tilt = tilt, Heading = (heading + 360) % 360 }, Options = [new(now + wait, 0, go + 15, stop + 5, 0)] };
    }

    // ---- one plane ------------------------------------------------------

    /// <summary>Turns the orbit about the line where the two planes cross. The slower the craft is there, the less it takes.</summary>
    private static PlannedBurn? Lean(TripStart start, MeetingTarget other, in OrbitalElements orbit)
    {
        double now = start.Clock.CurrentSeconds; var self = OrbitalMechanics.ToStateVectors(orbit, now);
        Vec3d mine = Normal(self), theirs = Normal(other.StateAt(now)), line = Vec3d.Cross(mine, theirs);
        if (line.Length < 1e-9) line = self.Position; // Exactly the other way round: the planes meet everywhere.
        line = line.Normalized(); PlannedBurn? best = null; double least = double.PositiveInfinity;
        foreach (int side in new[] { 1, -1 })
        {
            double at = Passing(orbit, line * side, mine, now + Lead); long tick = TransferPlanner.Tick(start.Clock, at);
            var s = OrbitalMechanics.ToStateVectors(orbit, start.Clock.ToSeconds(new(tick))); Vec3d out_ = s.Position.Normalized();
            double turn = Math.Atan2(Vec3d.Dot(Vec3d.Cross(mine, theirs), out_), Vec3d.Dot(mine, theirs));
            Vec3d push = QuatD.FromAxisAngle(out_, turn).Rotate(s.Velocity) - s.Velocity;
            // Half a turn sooner is worth a tenth more.
            double cost = push.Length * (1 + .2 * (at - now) / orbit.Period); if (cost >= least) continue;
            least = cost;
            best = TransferPlanner.Burn(TransferPlanner.Node(orbit, start.Clock, tick, push), $"Lean the orbit like {other.Name}'s", start.Clock, null);
        }
        return best;
    }

    /// <summary>When the craft next stands in a direction from the centre.</summary>
    private static double Passing(in OrbitalElements orbit, in Vec3d direction, in Vec3d normal, double from)
    {
        var path = orbit; Vec3d ahead = Vec3d.Cross(normal, direction), goal = direction;
        double Side(double t) => Vec3d.Dot(OrbitalMechanics.ToStateVectors(path, t).Position, ahead);
        const int steps = 180; double step = orbit.Period / steps, last = Side(from);
        for (int i = 1; i <= steps + 1; i++)
        {
            double t = from + step * i, side = Side(t);
            if (last < 0 && side >= 0 && Vec3d.Dot(OrbitalMechanics.ToStateVectors(orbit, t).Position, goal) > 0)
            { double a = t - step, b = t; for (int k = 0; k < 50; k++) { double m = (a + b) / 2; if (Side(m) < 0) a = m; else b = m; } return b; }
            last = side;
        }
        return from;
    }

    // ---- setting out ----------------------------------------------------

    /// <summary>A leg from one time to another, going round some full turns on the way.</summary>
    /// <param name="Long">Of the two orbits with full turns, the longer one.</param>
    private readonly record struct Leg(double Leave, double Flight, int Turns, bool Long);

    /// <summary>What it takes to go and to stop, or null where no safe orbit does it.</summary>
    private static (Vec3d Push, Vec3d Meet)? Try(TripStart start, MeetingTarget other, in OrbitalElements orbit, in Leg leg, Vec3d aside = default)
    {
        var here = start.Here; var s = OrbitalMechanics.ToStateVectors(orbit, leg.Leave); var there = other.StateAt(leg.Leave + leg.Flight);
        Vec3d normal = Vec3d.Cross(s.Position, s.Velocity), goal = there.Position + aside; double mu = here.GravitationalParameter;
        (Vec3d Departure, Vec3d Arrival) path;
        if (leg.Turns == 0) { if (Lambert.Solve(s.Position, goal, leg.Flight, mu, normal) is not { } one) return null; path = one; }
        else { if (Lambert.Solve(s.Position, goal, leg.Flight, mu, normal, leg.Turns) is not { } two) return null; path = leg.Long ? two.Long : two.Short; }
        // The lowest point counts only if the craft comes through it: always on a full turn, otherwise when it leaves downwards and arrives upwards.
        double r = s.Position.Length, v2 = path.Departure.LengthSquared, energy = v2 / 2 - mu / r, h = Vec3d.Cross(s.Position, path.Departure).Length,
            e = Math.Sqrt(Math.Max(0, 1 + 2 * energy * h * h / (mu * mu))), low = h * h / (mu * (1 + e));
        bool through = leg.Turns > 0 || Vec3d.Dot(s.Position, path.Departure) < 0 && Vec3d.Dot(goal, path.Arrival) > 0 || energy < 0
            && leg.Flight > Math.PI * Math.Sqrt(Math.Pow(-mu / (2 * energy), 3) / mu)
            && Vec3d.Dot(s.Position, path.Departure) * Vec3d.Dot(goal, path.Arrival) > 0;
        // Well clear of the ground, unless one of the two already goes lower than that and is clear all the same.
        double floor = here.PhysicsEntryRadius + (here.Atmosphere is null ? 4000 : 2000), lowest = other.Orbit is { } its ? Math.Min(orbit.PeriapsisRadius, its.PeriapsisRadius) : orbit.PeriapsisRadius;
        floor = Math.Max(here.ClearRadius + 500, Math.Min(floor, lowest - 200));
        if (through && low < floor || energy >= 0 || h * h / (mu * (1 - e)) > .9 * here.SoiRadius) return null;
        return (path.Departure - s.Velocity, path.Arrival - there.Velocity);
    }

    private static double Cost(TripStart start, MeetingTarget other, in OrbitalElements orbit, in Leg leg) =>
        leg.Flight > 0 && leg.Leave >= start.Clock.CurrentSeconds + Lead && Try(start, other, orbit, leg) is
        { } p ? p.Push.Length + p.Meet.Length : double.PositiveInfinity;

    /// <summary>Two or three ways to get there: the cheapest, and ones that take less time for more.</summary>
    private static List<TripOption> Ways(TripStart start, MeetingTarget other, in OrbitalElements orbit, in OrbitalElements away, IProgress<double>? progress,
        CancellationToken cancel)
    {
        double now = start.Clock.CurrentSeconds, first = now + Lead + 15, own = orbit.Period, turn = (own + away.Period) / 2,
            drift = Math.Abs(1 / own - 1 / away.Period), apart = drift > 0 ? 1 / drift : double.PositiveInfinity;
        var found = new List<(double Cost, Leg Leg)>();
        void Add(in OrbitalElements o, in Leg leg) { double c = Cost(start, other, o, leg); if (double.IsFinite(c)) found.Add((c, leg)); }
        // Straight there: wait until the two stand right. They do so once in the time one of them laps the other, which can be long.
        double wait = Math.Min(apart * 1.05, 36 * turn); int dates = (int)Math.Clamp(wait / own * 24, 24, 900);
        for (int i = 0; i <= dates; i++)
        {
            if (i % 32 == 0) { cancel.ThrowIfCancellationRequested(); progress?.Report(.15 + .35 * i / dates); }
            for (int k = 0; k < 16; k++) Add(orbit, new(first + wait * i / dates, turn * (.2 + .055 * k), 0, false));
        }
        // Or go round in a shorter or a longer orbit until the other one has caught up.
        for (int turns = 1; turns <= 10; turns++)
        {
            cancel.ThrowIfCancellationRequested(); progress?.Report(.5 + .04 * turns);
            for (int i = 0; i < 20; i++) for (int k = 0; k < 26; k++)
            {
                double leave = first + own * i / 20, flight = turn * (turns * .8 + (turns * .45 + 1) * k / 25);
                Add(orbit, new(leave, flight, turns, false)); Add(orbit, new(leave, flight, turns, true));
            }
        }
        if (found.Count == 0) return [];
        double cheapest = found.Min(f => f.Cost); var ways = new List<TripOption>();
        foreach (double most in new[] { cheapest * 1.08 + 2, cheapest * 1.7 + 12, cheapest * 3 + 40 })
        {
            cancel.ThrowIfCancellationRequested(); var (_, leg) = found.Where(f => f.Cost <= most).MinBy(f => f.Leg.Leave + f.Leg.Flight);
            if (Option(start, other, orbit, Polish(start, other, orbit, leg, own / 24)) is { } way
                && ways.All(w => w.ArrivalSeconds - way.ArrivalSeconds > .4 * turn)) ways.Add(way);
        }
        return [.. ways.OrderBy(w => w.ArrivalSeconds)];
    }

    /// <summary>The last little bit downhill from a leg found on a grid.</summary>
    private static Leg Polish(TripStart start, MeetingTarget other, in OrbitalElements orbit, Leg leg, double reach)
    {
        double least = Cost(start, other, orbit, leg);
        for (double step = reach; step > .5; )
        {
            var last = leg;
            foreach (var (x, y) in ((double, double)[])[(step, 0), (-step, 0), (0, step), (0, -step), (step, -step), (-step, step)])
            {
                var next = last with { Leave = last.Leave + x, Flight = last.Flight + y }; double cost = Cost(start, other, orbit, next);
                if (cost < least) { least = cost; leg = next; }
            }
            if (leg == last) step /= 2;
        }
        return leg;
    }

    /// <summary>A leg as a burn on a tick, passing a berth's width to the side instead of straight into the other craft.</summary>
    private static TripOption? Option(TripStart start, MeetingTarget other, in OrbitalElements orbit, Leg leg)
    {
        long tick = TransferPlanner.Tick(start.Clock, leg.Leave); double at = start.Clock.ToSeconds(new(tick)), arrive = leg.Leave + leg.Flight;
        leg = leg with { Leave = at, Flight = arrive - at };
        if (Try(start, other, orbit, leg) is not { } straight) return null; Vec3d side = Vec3d.Cross(straight.Meet, Normal(other.StateAt(arrive)));
        double room = Berth(other.Room);
        var aimed = side.Length > 1e-9 ? Try(start, other, orbit, leg, side.Normalized() * room) ?? straight : straight;
        var burn = TransferPlanner.Burn(TransferPlanner.Node(orbit, start.Clock, tick, aimed.Push), $"Set out for {other.Name}", start.Clock, arrive);
        return new(at, leg.Flight, burn.DeltaV, aimed.Meet.Length, 0, null, burn);
    }

    /// <summary>A small push soon that turns a near pass into a meeting, or null when there is none.</summary>
    private static TripOption? Trim(TripStart start, MeetingTarget other, in OrbitalElements orbit, ClosestApproach pass, CancellationToken cancel)
    {
        double now = start.Clock.CurrentSeconds, left = pass.TimeSeconds - now; if (left < 240) return null; TripOption? best = null;
        int round = (int)Math.Floor(left / orbit.Period);
        foreach (double share in new[] { 0, .15, .3, .5 })
        {
            cancel.ThrowIfCancellationRequested(); double leave = now + Lead + 15 + share * left * .8;
            int turns = (int)Math.Floor((pass.TimeSeconds - leave) / orbit.Period);
            foreach (int k in new[] { turns - 1, turns, turns + 1 }.Where(k => k >= 0 && k <= round + 1))
                foreach (bool far in k == 0 ? new[] { false } : [false, true])
                {
                    var leg = new Leg(leave, pass.TimeSeconds - leave, k, far);
                    if (leg.Flight < 120 || !double.IsFinite(Cost(start, other, orbit, leg))) continue;
                    leg = Arrive(start, other, orbit, leg, orbit.Period / 60);
                    if (Option(start, other, orbit, leg) is { } o
                        && (best is null || o.LeaveDeltaV + o.StopDeltaV < best.LeaveDeltaV + best.StopDeltaV - .5)) best = o;
                }
        }
        return best is { Burn: { } b } ? best with { Burn = b with { Purpose = $"Steer towards {other.Name}" } } : null;
    }

    /// <summary>The best moment to arrive when the moment to leave is settled.</summary>
    private static Leg Arrive(TripStart start, MeetingTarget other, in OrbitalElements orbit, Leg leg, double reach)
    {
        double least = Cost(start, other, orbit, leg);
        for (double step = reach; step > .5; )
        {
            var last = leg;
            foreach (int way in new[] { 1, -1 })
            {
                var next = last with { Flight = last.Flight + way * step }; double cost = Cost(start, other, orbit, next);
                if (cost < least) { least = cost; leg = next; }
            }
            if (leg == last) step /= 2;
        }
        return leg;
    }

    // ---- arriving -------------------------------------------------------

    /// <summary>The first pass near enough to stop at, or else the nearest one, over the next turns.</summary>
    private static ClosestApproach FirstPass(CelestialBody here, in OrbitalElements orbit, MeetingTarget other, double now)
    {
        ClosestApproach? best = null; double turn = orbit.IsHyperbolic ? other.Orbit!.Value.Period : orbit.Period;
        for (int i = 0; i < 11; i++)
        {
            var pass = TrajectoryPlan.Closest(here, orbit, other.StateAt, now + turn * i, now + turn * (i + 1)); if (pass.Distance <= Near) return pass;
            if (best is null || pass.Distance < best.Distance) best = pass;
        }
        return best!;
    }

    /// <summary>Takes on the other craft's velocity at a moment.</summary>
    private static PlannedBurn Match(TripStart start, MeetingTarget other, in OrbitalElements orbit, double at)
    {
        long tick = Math.Max(TransferPlanner.Tick(start.Clock, at), start.Clock.TickCount + 50); double t = start.Clock.ToSeconds(new(tick));
        return TransferPlanner.Burn(TransferPlanner.Node(orbit, start.Clock, tick,
            other.StateAt(t).Velocity - OrbitalMechanics.ToStateVectors(orbit, t).Velocity), $"Stop next to {other.Name}", start.Clock, null);
    }

    private static TripPlan Alongside(TripStart start, TripPlan trip, MeetingTarget other, in OrbitalElements orbit, double apart, double speed)
    {
        double now = start.Clock.CurrentSeconds, berth = Berth(other.Room); var self = OrbitalMechanics.ToStateVectors(orbit, now);
        var them = other.StateAt(now); Vec3d gap = them.Position - self.Position, drift = self.Velocity - them.Velocity;
        double ahead = drift.LengthSquared > 1e-9 ? Vec3d.Dot(gap, drift) / drift.LengthSquared : 0; bool there = apart <= 1.6 * berth;
        // Coming closer: stop at the nearest point of the drift, unless that is a long way off or another long way short.
        if (speed > InStep && ahead > 0 && ahead < 1500 && (gap - drift * ahead).Length is var miss && miss < Math.Max(1.6 * berth, .5 * apart))
        {
            var pass = TrajectoryPlan.Closest(start.Here, orbit, other.StateAt, now, now + 1.5 * ahead + 5); double at = pass.TimeSeconds;
            // On a line that would touch, stop short of it.
            if (pass.Distance < .8 * berth) at = Math.Max(now, at - Math.Sqrt(berth * berth - pass.Distance * pass.Distance) / Math.Max(speed, InStep));
            return trip with { Step = TripStep.Stop, Burn = Match(start, other, orbit, at), NextSeconds = at, Meeting = trip.Meeting! with { Pass = pass },
                Options = [new(now, at - now, 0, speed, 0)] };
        }
        if (speed > InStep) return trip with { Step = TripStep.Stop, Burn = Match(start, other, orbit, now + 20), NextSeconds = now + 20,
            Options = [new(now, 20, 0, speed, 0)] };
        if (there) return trip with { Step = TripStep.Arrived };
        double pace = Math.Clamp(apart / 150, 1, 10); long tick = TransferPlanner.Tick(start.Clock, now + 40);
        var leg = new Leg(start.Clock.ToSeconds(new(tick)), apart / pace, 0, false);
        return Option(start, other, orbit, leg) is { Burn: { } burn } way ? trip with
        { Step = TripStep.Approach, Burn = burn with { Purpose = $"Close in on {other.Name}" }, Options = [way], NextSeconds = way.ArrivalSeconds } : trip with
        { Step = TripStep.Approach };
    }

    private static Vec3d Normal(in OrbitalState s) => Vec3d.Cross(s.Position, s.Velocity).Normalized();
}
