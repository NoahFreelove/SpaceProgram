using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>What to do on arrival: stop above the air with the engine, let the air do it, or fly past. The third is for things
/// that only come by (<see cref="Passage"/>), and for those it is the only one. The last is a pass that is meant for something (<see cref="World.Swing"/>).</summary>
public enum TripArrival { Orbit, Air, Pass, Swing }

/// <summary>Where a trip stands. Each one is a single thing for the pilot to do next.</summary>
public enum TripStep
{
    /// <summary>Still on the ground or falling: get into orbit first.</summary>
    Launch,
    /// <summary>In orbit round the wrong place, too long an orbit to leave from.</summary>
    Settle,
    /// <summary>Going to another craft whose orbit leans another way: match that first.</summary>
    Tilt,
    /// <summary>In a good orbit: pick a date and go.</summary>
    Leave,
    /// <summary>On course, or not yet anywhere a correction makes sense.</summary>
    Coast,
    /// <summary>A small push now saves a large one later.</summary>
    Correct,
    /// <summary>Close to where it is going: slow down.</summary>
    Stop,
    /// <summary>In step with another craft but still a walk away from it.</summary>
    Approach,
    Arrived,
}

public enum TripHopKind { ToMoon, ToPlanet, Across }
/// <summary>One stretch of a trip: down to a moon, back up to its planet, or across to a neighbour round the same centre.</summary>
public sealed record TripHop(TripHopKind Kind, string From, string To);

/// <summary>One way of making the trip. All costs in m/s.</summary>
/// <param name="LeaveDeltaV">Everything up to being on the way.</param>
/// <param name="StopDeltaV">Into a low orbit at the far end, with the engine.</param>
/// <param name="HomeDeltaV">From there back into the home world's air; NaN when that cannot be told.</param>
/// <param name="Window">Set for trips between neighbours, which can only leave now and then.</param>
/// <param name="Burn">The burn that takes this date, for a craft that is in the orbit the trip was asked for.</param>
public sealed record TripOption(double DepartureSeconds, double FlightSeconds, double LeaveDeltaV, double StopDeltaV, double HomeDeltaV, TransferWindow? Window = null, PlannedBurn? Burn = null)
{
    public double ArrivalSeconds => DepartureSeconds + FlightSeconds;
    /// <summary>The world that helps with leaving for another star; null for one that leaves straight.</summary>
    public string? Past { get; init; }
}

/// <summary>A trip as it stands: what is left of it, what it can cost and what to do next.</summary>
public sealed record TripPlan
{
    public required string From { get; init; }
    public required string To { get; init; }
    public required TripStep Step { get; init; }
    /// <summary>The stretches still ahead; empty once there.</summary>
    public IReadOnlyList<TripHop> Route { get; init; } = [];
    /// <summary>Dates to choose from, soonest first. A single entry where there is nothing to wait for.</summary>
    public IReadOnlyList<TripOption> Options { get; init; } = [];
    /// <summary>Cost of every date in between, for a chart.</summary>
    public IReadOnlyList<DepartureCost> Costs { get; init; } = [];
    /// <summary>The next burn, when it does not hang on a date the pilot has to pick.</summary>
    public PlannedBurn? Burn { get; init; }
    /// <summary>Height at which the present course passes the next world on the way, if it meets it at all.</summary>
    public double? PassAltitude { get; init; }
    /// <summary>Height it ought to pass at.</summary>
    public double WantedAltitude { get; init; }
    /// <summary>The next moment at which something changes: another world takes over, or the lowest point.</summary>
    public double? NextSeconds { get; init; }
    /// <summary>From low orbit to the ground there; NaN where there is none.</summary>
    public double LandingDeltaV { get; init; }
    /// <summary>To low orbit from the ground here; only while <see cref="Step"/> is <see cref="TripStep.Launch"/>.</summary>
    public double AscentDeltaV { get; init; }
    /// <summary>Whether there is air at the far end to stop in.</summary>
    public bool Air { get; init; }
    public TripArrival Arrival { get; init; }
    /// <summary>Set when the trip goes to another craft.</summary>
    public MeetingState? Meeting { get; init; }
    /// <summary>For something that comes by once: the last moment at which it can be met, with a day in hand.</summary>
    public double? ArriveBy { get; init; }
    /// <summary>The world it runs into, after which its present path no longer holds, and when.</summary>
    public (string World, double Seconds)? Until { get; init; }
    /// <summary>The job wants it done sooner than it can be: the dates on offer are too late for it.</summary>
    public bool TooLateForTheJob { get; init; }
    /// <summary>Speed at which it goes by, m/s, where the course is known.</summary>
    public double PassSpeed { get; init; }
    /// <summary>Set when the trip hangs on one pass that is meant for something, or goes to another star.</summary>
    public SwingView? Swing { get; init; }
    /// <summary>Something with a shield that was let go is on its way down there, and this craft is to come past after it. Its name.</summary>
    public string? GoneAhead { get; init; }
    /// <summary>What this craft came apart from has no shield, is on the same way into the air, and has to be steered clear of it before this one lands. Its name.</summary>
    public string? SteerFirst { get; init; }
    /// <summary>At another star: what is aboard is all there is, and there is no way home to plan for.</summary>
    public bool Abroad { get; init; }
    /// <summary>Nothing aboard can push, so there is nothing to plan: it goes where it goes.</summary>
    public bool Falls { get; init; }
    /// <summary>Why there is nothing to offer, in words for the pilot.</summary>
    public string? Problem { get; init; }
}

/// <summary>Everything planning needs, copied from a flight so that it can be read on another thread.</summary>
/// <param name="Orbit">Null on the ground.</param>
/// <param name="Site">Where the craft is now, from the centre of <paramref name="Here"/>.</param>
/// <param name="Other">The craft to meet, when that is what the trip is for.</param>
/// <param name="Due">When the job that asks for the trip has to be done, clock seconds. Only counts for things that come by once.</param>
/// <param name="Beyond">Another star that can be the end of a trip.</param>
public sealed record TripStart(StarSystem System, SimClock Clock, CelestialBody Here, OrbitalElements? Orbit, CelestialBody Home, Vec3d Site = default, MeetingTarget? Other = null, double? Due = null, FarStar? Beyond = null)
{
    /// <summary>What the pass on the way is for, when it is for something.</summary>
    internal Swing? Swing { get; init; }
    /// <summary>When something with a shield that was let go from here is at the bottom of its way into the air, clock seconds. This craft has none and flies past, later.</summary>
    internal (string Name, double Lowest)? Ahead { get; init; }
    /// <summary>The other way round: a craft without a shield on its way into the air here, with this one.</summary>
    internal string? Beside { get; init; }
    /// <summary>There is no way home from here, and nobody asks for one.</summary>
    internal bool Abroad { get; init; }
    /// <summary>What the craft can still do, m/s.</summary>
    internal double DeltaV { get; init; } = double.PositiveInfinity;

    /// <summary>Null while worlds are pulling at each other: no path can be told until that is over.</summary>
    /// <param name="to">Where the trip goes. Only matters when it is another craft.</param>
    public static TripStart? Of(FlightSession flight, string? to = null, double? due = null, FarStar? beyond = null)
    {
        ArgumentNullException.ThrowIfNull(flight); if (flight.Bodies.NBodyWindows.Count > 0) return null;
        var system = flight.System.Copy(); var clock = new SimClock(flight.Clock.FixedDeltaTime, flight.Clock.EpochSeconds); clock.Advance(flight.Clock.TickCount);
        return new(system, clock, system[flight.Vessel.Parent.Name], flight.Vessel.Mode == VesselMode.Landed ? null : flight.Telemetry.Orbit?.Elements,
            system[flight.World.Site().Body], flight.Vessel.ParentRelativeState(clock.CurrentSeconds).Position, MeetingTarget.Of(flight, to), due, beyond) { Ahead = IntoTheAir(flight, true), Beside = IntoTheAir(flight, false)?.Name, DeltaV = flight.DeltaVForBurn };
    }
    /// <summary>The last of the other craft to reach the air here, out of those with a shield, for a craft without one, or the other way round.</summary>
    private static (string Name, double Lowest)? IntoTheAir(FlightSession flight, bool shielded)
    {
        var here = flight.Vessel.Parent; if (here.Atmosphere is not { } air || flight.Active.Loadout.AblatorKg > 0 == shielded) return null; double now = flight.Clock.CurrentSeconds; (string Name, double Lowest)? last = null;
        foreach (var craft in flight.Flyable)
        {
            if (craft == flight.Active || craft.Loadout.AblatorKg > 0 != shielded || flight.VesselOf(craft) is not { Mode: not VesselMode.Landed } vessel || vessel.Parent != here) continue; var s = vessel.ParentRelativeState(now);
            var path = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity, here.GravitationalParameter, now); if (path.PeriapsisRadius > here.Radius + air.TopAltitude || TripPlanner.TimeToPeriapsis(path, now) is not (> 0 and var left)) continue;
            if (now + left > (last?.Lowest ?? 0)) last = (craft.VesselName, now + left);
        }
        return last;
    }

    /// <summary>A closed orbit that stays above the air and the ground and inside this world's reach.</summary>
    public bool Steady => Orbit is { IsHyperbolic: false } o && o.ApoapsisRadius < Here.SoiRadius && (Here.IsCentre || o.PeriapsisRadius >= Here.ClearRadius);
}

/// <summary>Trips to other worlds, one step at a time, from wherever the craft is.</summary>
/// <remarks>Pure functions of a <see cref="TripStart"/>: nothing here touches the flight, so all of it can run in the background.
/// The burns are those of <see cref="TransferPlanner"/>.</remarks>
public static class TripPlanner
{
    /// <summary>Kept back for corrections on the way, m/s.</summary>
    public const double Reserve = 30;
    /// <summary>How deep into the air to dive to be stopped by it, as a share of its height. Deep enough to be caught in one
    /// pass at the speed of a return from a moon, shallow enough for a heat shield.</summary>
    private const double DiveShare = .42;
    private const double TooLong = .3;
    /// <summary>How long after something that goes down with a shield and a parachute the ship it came from flies past, seconds: long enough for it to be down.</summary>
    private const double Behind = 720;
    /// <summary>A correction smaller than this is put off, m/s.</summary>
    private const double Worthwhile = .6;
    /// <summary>A moon that holds sway over less than this has to be braked for before its own pull is felt, m.</summary>
    private const double SmallReach = 400_000;
    /// <summary>A burn larger than this is no offer, m/s: no craft that fits on the pad has it to spare.</summary>
    private const double Hopeless = 12_000;
    /// <summary>Time kept in hand before the last moment at which something passing can be met, seconds: a day at home.</summary>
    public const double InHand = 21600;

    /// <summary>The way through the family tree of worlds: up to a common centre, across, and down again.</summary>
    public static IReadOnlyList<TripHop> Route(CelestialBody from, CelestialBody to)
    {
        ArgumentNullException.ThrowIfNull(from); ArgumentNullException.ThrowIfNull(to); var hops = new List<TripHop>();
        static List<CelestialBody> Line(CelestialBody body) { var line = new List<CelestialBody>(); for (var b = body; b is not null; b = b.Parent) line.Insert(0, b); return line; }
        var up = Line(from); var down = Line(to); int shared = 0; while (shared < up.Count && shared < down.Count && up[shared] == down[shared]) shared++;
        for (int i = up.Count - 1; i > shared; i--) hops.Add(new(TripHopKind.ToPlanet, up[i].Name, up[i - 1].Name));
        if (up.Count > shared) hops.Add(down.Count > shared ? new(TripHopKind.Across, up[shared].Name, down[shared].Name) : new(TripHopKind.ToPlanet, up[shared].Name, up[shared - 1].Name));
        else if (down.Count > shared) hops.Add(new(TripHopKind.ToMoon, from.Name, down[shared].Name));
        for (int i = shared + 1; i < down.Count; i++) hops.Add(new(TripHopKind.ToMoon, down[i - 1].Name, down[i].Name));
        return hops;
    }

    /// <summary>Works out a trip. Takes from a few milliseconds to about a second, so keep it off the game's own thread.</summary>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static TripPlan Plan(TripStart start, string to, TripArrival arrival = TripArrival.Orbit, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(start); if (start.Other is not null) return MeetingPlanner.Plan(start, progress, cancel);
        if (start.Beyond is { } star && star.Name == to) return SwingPlanner.Away(start, star, progress, cancel);
        var system = start.System; var here = start.Here;
        if (system.Bodies.FirstOrDefault(b => b.Name == to) is not { } target) return new() { From = here.Name, To = to, Step = TripStep.Launch, Problem = $"Nothing called {to} is out there any more." };
        bool passing = Passage.IsPassing(target);
        arrival = passing ? TripArrival.Pass : arrival == TripArrival.Swing && start.Swing is not null ? arrival : target.Atmosphere is null || arrival is TripArrival.Pass or TripArrival.Swing ? TripArrival.Orbit : arrival;
        double pass = arrival switch
        { TripArrival.Air => target.Atmosphere!.Value.TopAltitude * DiveShare, TripArrival.Pass => Passage.Altitude(target), TripArrival.Swing => Swing.Floor(target) - target.Radius, _ => TransferPlanner.PassingAltitude(target) };
        var trip = new TripPlan
        {
            From = here.Name, To = to, Step = TripStep.Launch, Route = Route(here, target), Arrival = arrival, WantedAltitude = pass, Air = target.Atmosphere is not null, Abroad = start.Abroad,
            LandingDeltaV = TransferEstimates.Landing(target),
        };
        if (target.IsBarycentre) return trip with { Problem = $"{to} is a point between two suns. There is nothing there." };
        if (target.IsCentre) return trip with { Problem = $"Nobody comes back from {to}, and there is nothing to stand on." };
        if (here.IsCentre && here != target.Centre && trip.Route[0].Kind == TripHopKind.ToPlanet) return trip with { Problem = $"{here.Name} has a hold on you. Climb until it lets go, and the way to {to} can be planned from there." };
        double home = passing || start.Abroad ? double.NaN : TransferEstimates.HomeFrom(target, start.Home), now = start.Clock.CurrentSeconds;
        if (passing && Passage.NextMeeting(target, now) is { } end) trip = trip with { Until = (end.World.Name, end.Seconds), ArriveBy = end.Seconds - InHand };
        if (start.Swing is null && SwingPlanner.Catcher(start, target) is { } catcher) return SwingPlanner.ByWayOf(start, catcher, target, arrival, trip, progress, cancel);
        if (here == target) return start.Swing is { } meant && start.Orbit is not null ? SwingPlanner.Beside(start, trip, meant) : AtTheTarget(start, trip, home);
        // On the ground, or on the way back to it, there is nothing to burn yet; but the dates and the costs can be told all the same.
        bool grounded = !here.IsCentre && !start.Steady && (start.Orbit is not { } o || !o.IsHyperbolic && o.PeriapsisRadius < here.ClearRadius && o.ApoapsisRadius < here.SoiRadius)
            // The way to a moon may well start from inside the air, or come back to it, as long as the moon comes first.
            && !(trip.Route[0].Kind == TripHopKind.ToMoon && start.Orbit is { } path && Meeting(here, path, start.Clock, start.Clock.Now, system[trip.Route[0].To]) is { } first && first.Seconds < now + TimeToPeriapsis(path, now));
        var from = grounded ? start with { Orbit = LowOrbit(here, now) } : start; if (grounded) trip = trip with { AscentDeltaV = TransferEstimates.Ascent(here) };
        var planned = trip.Route[0].Kind switch
        {
            _ when !from.Steady && here.Parent is not null && trip.Route[0].Kind != TripHopKind.ToMoon => Leaving(from, trip, target, home, pass),
            TripHopKind.ToMoon => ToMoon(from, trip, target, home, pass, progress, cancel),
            TripHopKind.ToPlanet when trip.Route.Count > 1 && trip.Route[1].Kind == TripHopKind.Across => PastThePlanet(from, trip, target, home, progress, cancel),
            TripHopKind.ToPlanet => ToPlanet(from, trip, home, trip.Route.Count == 1 ? pass : TransferPlanner.PassingAltitude(here.Parent!), cancel),
            _ => Across(from, trip, target, home, progress, cancel),
        };
        return grounded ? planned with { Step = TripStep.Launch, Burn = null, Options = [.. planned.Options.Select(o => o with { Burn = null })] } : planned;
    }

    /// <summary>The burn that leaves on a chosen date. Also slow; also for another thread.</summary>
    public static PlannedBurn? Leave(TripStart start, TripPlan plan, TripOption option)
    {
        ArgumentNullException.ThrowIfNull(start); ArgumentNullException.ThrowIfNull(plan); ArgumentNullException.ThrowIfNull(option);
        if (option.Burn is { } known && option.Window is null) return known;
        if (option.Window is not { } window || !start.Steady || plan.Route.FirstOrDefault(h => h.Kind == TripHopKind.Across) is not { } across) return plan.Burn;
        var swing = start.Swing ?? (start.Beyond is { By: { } by } star && star.Name == plan.To ? new(by, star) : null);
        var gate = start.System[across.To]; double pass = swing is not null ? plan.WantedAltitude : PassFor(gate, start.System[plan.To], plan.WantedAltitude); var orbit = start.Orbit!.Value;
        return across.From == start.Here.Name ? TransferPlanner.Eject(start.Here, orbit, start.Clock, gate, window, pass, swing) : TransferPlanner.EjectFromMoon(start.Here, orbit, start.Clock, gate, window, pass, swing);
    }

    // ---- stretches ------------------------------------------------------

    private static TripPlan Across(TripStart start, TripPlan trip, CelestialBody target, double home, IProgress<double>? progress, CancellationToken cancel)
    {
        var here = start.Here; var orbit = start.Orbit!.Value; double now = start.Clock.CurrentSeconds;
        var gate = start.System[trip.Route[0].To];
        if (orbit.Eccentricity > TooLong)
        {
            // Perhaps a departure that was cut short: finishing it can be cheaper than starting again from a round orbit.
            var round = TransferPlanner.Capture(here, orbit, start.Clock); var finish = TransferPlanner.SteerOut(here, orbit, start.Clock, gate, now + 120, PassFor(gate, target, trip.WantedAltitude), By(start, trip), start.Swing);
            return finish is not null && (round is null || finish.DeltaV < round.DeltaV) ? trip with { Step = TripStep.Correct, Burn = finish, Options = [new(now, finish.ArrivalSeconds!.Value - now, finish.DeltaV, trip.Arrival == TripArrival.Pass ? 0 : Unknown(target, gate), home)] }
                : trip with { Step = TripStep.Settle, Burn = round };
        }
        if (trip.Arrival == TripArrival.Pass) return InItsWay(start, trip, home, by => TransferPlanner.Calendar(here, gate, now, 4, orbit.SemiMajorAxis, MapNormal(orbit, now), by, progress, cancel, Roomy(start)), w => w.EjectionDeltaV, cancel);
        var calendar = TransferPlanner.Calendar(here, gate, now, 4, orbit.SemiMajorAxis, MapNormal(orbit, now), null, progress, cancel);
        var options = Flown(start, trip, Options(calendar, gate, target, home), cancel);
        return trip with { Step = TripStep.Leave, Options = options, Costs = calendar?.Costs ?? [], Problem = options.Count > 0 ? null : $"No way to {target.Name} was found in the time ahead." };
    }

    /// <summary>Dates for something that comes by once. Whoever has a job to do there gets those that are in time for it, or is told that none is.</summary>
    private static TripPlan InItsWay(TripStart start, TripPlan trip, double home, Func<double?, DepartureCalendar?> dates, Func<TransferWindow, double> leave, CancellationToken cancel)
    {
        TripPlan Offer(double? by)
        {
            var calendar = dates(by); var options = new List<TripOption>();
            foreach (var w in calendar?.Windows ?? []) if (leave(w) is var cost && cost < Hopeless) options.Add(new(w.DepartureSeconds, w.FlightSeconds, cost, 0, home, w));
            options = Flown(start, trip, options, cancel); return trip with { Step = TripStep.Leave, Options = options, Costs = calendar?.Costs ?? [], ArriveBy = by };
        }
        double? due = start.Due - InHand; double now = start.Clock.CurrentSeconds;
        if (due is { } job && !(trip.ArriveBy <= job))
        { if (job > now && Offer(job) is { Options.Count: > 0 } inTime) return inTime; trip = trip with { TooLateForTheJob = true }; }
        if (trip.ArriveBy is not { } last || last > now) { var plan = Offer(trip.ArriveBy); if (plan.Options.Count > 0) return plan; }
        return trip with { Step = TripStep.Leave, Problem = trip.Until is { } end ? $"It is too late to meet {trip.To}. Nothing that leaves now gets there before it reaches {end.World}."
            : $"{trip.To} is going away faster than anything can follow." };
    }

    /// <summary>Only the dates on which a burn really leads there, each with that burn and what it takes. A window knows nothing of moons in the way, or of how far out
    /// a big planet's reach goes, and what it asks can be out of the question or cost half as much again.</summary>
    private static List<TripOption> Flown(TripStart start, TripPlan trip, IEnumerable<TripOption> dates, CancellationToken cancel)
    {
        var flown = new List<TripOption>();
        foreach (var date in dates)
        {
            cancel.ThrowIfCancellationRequested();
            if (Leave(start, trip, date) is { ArrivalSeconds: { } there } burn) flown.Add(date with { DepartureSeconds = burn.AtSeconds, FlightSeconds = there - burn.AtSeconds, LeaveDeltaV = burn.DeltaV, Burn = burn });
        }
        flown.Sort((a, b) => a.DepartureSeconds.CompareTo(b.DepartureSeconds)); return flown;
    }

    private static TripOption[] Options(DepartureCalendar? calendar, CelestialBody gate, CelestialBody target, double home) => calendar is null ? [] :
        [.. calendar.Windows.Select(w => new TripOption(w.DepartureSeconds, w.FlightSeconds, w.EjectionDeltaV,
            gate == target ? w.CaptureDeltaV : TransferEstimates.Arriving(target, w.ArrivalSpeed), home, w))];

    private static TripPlan ToPlanet(TripStart start, TripPlan trip, double home, double pass, CancellationToken cancel)
    {
        var here = start.Here; var planet = here.Parent!; var burn = TransferPlanner.FromMoon(here, start.Orbit!.Value, start.Clock, pass);
        if (burn is null) return trip with { Step = TripStep.Leave, Problem = $"No way down to {planet.Name} was found from this orbit. A lower, rounder one would do." };
        if (trip.Route.Count > 1)
        {
            // From a moon of a moon this is only the first stretch, and what it leads to costs more than it does.
            double spent = burn.DeltaV; var rest = Beyond(start, burn, planet); if (rest is null) return trip with { Step = TripStep.Leave, Problem = $"No way to {trip.To} was found in the time ahead." };
            var onward = Plan(rest, trip.To, trip.Arrival, null, cancel);
            if (onward is { Step: TripStep.Settle, Burn: { } round } && Beyond(rest, round, planet) is { } settled) { spent += round.DeltaV; onward = Plan(settled, trip.To, trip.Arrival, null, cancel); }
            return onward.Options.MinBy(o => o.LeaveDeltaV + o.StopDeltaV) is not { } best ? trip with { Step = TripStep.Leave, Problem = onward.Problem ?? $"No way to {trip.To} was found in the time ahead." }
                : trip with { Step = TripStep.Leave, Burn = burn, Options = [new(burn.AtSeconds, best.ArrivalSeconds - burn.AtSeconds, spent + best.LeaveDeltaV, best.StopDeltaV, home)] };
        }
        double fall = FallTime(here, planet);
        return trip with { Step = TripStep.Leave, Burn = burn, Options = [new(burn.AtSeconds, fall, burn.DeltaV, TransferEstimates.StopAfterFall(planet, here), home)] };
    }

    /// <summary>How things will stand after a burn: on the new orbit round this world, or as soon as the next one has taken over.</summary>
    private static TripStart? Beyond(TripStart start, PlannedBurn burn, CelestialBody next)
    {
        var after = After(start.Here, start.Orbit!.Value, burn, start.Clock); var clock = new SimClock(start.Clock.FixedDeltaTime, start.Clock.EpochSeconds); clock.Advance(burn.Node.Tick + 1);
        if (next == start.Here) return start with { Orbit = after, Clock = clock };
        if (Meeting(start.Here, after, start.Clock, new(burn.Node.Tick), next) is not { } there) return null;
        clock.Advance(Math.Max(0, TransferPlanner.Tick(clock, there.Seconds) - clock.TickCount)); return start with { Here = next, Orbit = there.Orbit, Clock = clock };
    }

    /// <summary>From a moon straight to a neighbour of its planet. Going down to the planet first would cost a stop there.</summary>
    private static TripPlan PastThePlanet(TripStart start, TripPlan trip, CelestialBody target, double home, IProgress<double>? progress, CancellationToken cancel)
    {
        var here = start.Here; var orbit = start.Orbit!.Value; double now = start.Clock.CurrentSeconds; var gate = start.System[trip.Route[1].To];
        if (orbit.Eccentricity > TooLong) return trip with { Step = TripStep.Settle, Burn = TransferPlanner.Capture(here, orbit, start.Clock) };
        if (trip.Arrival == TripArrival.Pass)
            return InItsWay(start, trip, home, by => TransferPlanner.Calendar(here.Parent!, gate, now, 4, null, null, by, progress, cancel, Roomy(start)),
                w => TransferPlanner.LeavingMoon(here, orbit.SemiMajorAxis, MapNormal(orbit, now), w.Excess, w.DepartureSeconds, now)?.DeltaV ?? double.NaN, cancel);
        var calendar = TransferPlanner.Calendar(here.Parent!, gate, now, 4, null, null, null, progress, cancel); var options = Flown(start, trip, Options(calendar, gate, target, home), cancel);
        return trip with { Step = TripStep.Leave, Options = options, Problem = options.Count > 0 ? null : $"No way to {target.Name} was found in the time ahead." };
    }

    private static TripPlan ToMoon(TripStart start, TripPlan trip, CelestialBody target, double home, double wanted, IProgress<double>? progress, CancellationToken cancel)
    {
        var here = start.Here; var orbit = start.Orbit!.Value; var clock = start.Clock; double now = clock.CurrentSeconds;
        var gate = start.System[trip.Route[0].To]; double pass = PassFor(gate, target, wanted); progress?.Report(.1);
        // The way there from a high orbit is nearly round as well, so what counts first is whether this one leads there already.
        var course = Meeting(here, orbit, clock, clock.Now, gate);
        if (!here.IsCentre && start.Steady && orbit.Eccentricity <= .5 && course is null)
        {
            if (TransferPlanner.ToMoon(here, orbit, clock, gate, pass) is not { } burn) return trip with { Step = TripStep.Leave, Problem = $"No way to {gate.Name} was found from this orbit." };
            var after = After(here, orbit, burn, clock); var there = Meeting(here, after, clock, new(burn.Node.Tick), gate);
            double stop = there is { } m ? StopAt(target, gate, m.Orbit) : Unknown(target, gate);
            return trip with { Step = TripStep.Leave, Burn = burn, Options = [new(burn.AtSeconds, (burn.ArrivalSeconds ?? burn.AtSeconds) - burn.AtSeconds, burn.DeltaV, stop, home)] };
        }
        // Already on the way there, or drifting. The course may be good as it is.
        double? low = course?.Orbit.PeriapsisRadius - gate.Radius; progress?.Report(.3); cancel.ThrowIfCancellationRequested();
        var near = Nearest(here, orbit, gate, now, trip.ArriveBy + InHand); double left = Math.Max(1200, near.TimeSeconds - now);
        bool passing = trip.Arrival is TripArrival.Pass or TripArrival.Swing; trip = trip with { PassSpeed = near.RelativeSpeed };
        if (passing && course is null && near.TimeSeconds - now < 600) return trip with { Step = TripStep.Correct, Problem = $"{Passage.The(gate, true)} is behind you and going away. It does not come round again in time to be worth waiting for." };
        TripOption Way(double cost, OrbitalElements? arriving, double arrives) =>
            new(now, Math.Max(0, arrives - now), cost, passing ? 0 : arriving is { } a ? StopAt(target, gate, a) : StopFrom(target, gate, near.RelativeSpeed), home);
        bool small = gate.SoiRadius < SmallReach, near_ = low is { } p && Math.Abs(p - pass) <= Math.Max(4000, .1 * Math.Abs(pass));
        if (start.Swing is { } swing)
        {
            // Here the height alone says nothing: what counts is where the pass leads.
            (Turning Pass, WayOut? After)? seen = course is { } met ? SwingPlanner.See(gate, met.Orbit, clock, TransferPlanner.Tick(clock, met.Seconds), swing.Star) : null;
            near_ = seen is { After: { } leads } && swing.Good(gate, course!.Value.Orbit, leads); trip = trip with { Swing = new(gate.Name, swing.Star, near_ ? seen!.Value.Pass : null, seen?.Pass, seen?.After) { Lowest = World.Swing.Bearable(gate), Astray = seen is { After: { } kept } && swing.Astray(gate, course!.Value.Orbit, kept) } }; if (near_) pass = low!.Value; small = false;
        }
        // A small moon is passed within minutes. Whoever waits for its pull to take over before braking has flown by.
        if (small && gate == target && (near_ || low > 0 && left < 7200) && TransferPlanner.Capture(gate, course!.Value.Orbit, clock) is { } brake)
            return trip with { Step = TripStep.Stop, Burn = brake, PassAltitude = low, WantedAltitude = pass, NextSeconds = brake.AtSeconds, Options = [Way(0, course.Value.Orbit, near.TimeSeconds)] };
        if (near_)
            return trip with { Step = TripStep.Coast, PassAltitude = low, WantedAltitude = pass, NextSeconds = course!.Value.Seconds, Options = [Way(0, course.Value.Orbit, near.TimeSeconds)] };
        PlannedBurn? best = null; var morning = start.Abroad && trip.Arrival == TripArrival.Air && gate == target && here.IsCentre ? new Swing(gate.Name, null) { ByDay = gate.Radius + pass } : null;
        // Early is usually cheapest. Where it is not, waiting is worth it only if it saves something.
        foreach (double share in new[] { 0, .25, .5 })
        {
            cancel.ThrowIfCancellationRequested();
            if (TransferPlanner.Correct(here, orbit, clock, gate, now + 600 + share * left, pass, speedMatters: passing || here.Parent is null ? 0 : 1, arriveBy: passing ? By(start, trip, near.TimeSeconds) : null, swing: start.Swing ?? morning) is { } fix && (best is null || fix.DeltaV < best.DeltaV * .9 - 1)) best = fix;
            progress?.Report(.4 + share);
        }
        // Not on the way there at all, only on a long orbit: a better moment may come further round.
        if (!here.IsCentre && start.Steady && course is null && best is not { DeltaV: < 50 } && TransferPlanner.ToMoon(here, orbit, clock, gate, pass) is { } leave
            && (best is null || leave.DeltaV < best.DeltaV * .9 - 1)) best = leave;
        // The moon is round the other side and the craft too fast to wait for it: stop at the planet first, and go from there.
        if (best is null && course is null && !here.IsCentre && TransferPlanner.Capture(here, orbit, clock) is { } halt) return trip with { Step = TripStep.Settle, Burn = halt };
        if (best is null) return trip with { Step = TripStep.Correct, PassAltitude = low, WantedAltitude = pass, NextSeconds = course?.Seconds, Problem = $"No push from here leads to {gate.Name}." };
        // Hardly a push at all is hard to fly well and cheaper to get right later on, when it takes a little more.
        if (course is { } sure && best.DeltaV < Worthwhile && (start.Swing is null || left > 20000))
            return trip with { Step = TripStep.Coast, PassAltitude = low, WantedAltitude = pass, NextSeconds = left > 20000 ? now + .75 * left : sure.Seconds, Options = [Way(0, sure.Orbit, near.TimeSeconds)] };
        var bent = Meeting(here, After(here, orbit, best, clock), clock, new(best.Node.Tick), gate);
        if (trip.Swing is { } view && bent is { } b) { trip = trip with { Swing = view with { Wanted = Swing.Of(b.Orbit) } }; pass = b.Orbit.PeriapsisRadius - gate.Radius; }
        return trip with { Step = TripStep.Correct, Burn = best, PassAltitude = low, WantedAltitude = pass, NextSeconds = course?.Seconds, Options = [Way(best.DeltaV, bent?.Orbit, best.ArrivalSeconds ?? near.TimeSeconds)] };
    }

    /// <summary>On the way out of one world's reach: whatever comes next can only be steered once out of it.</summary>
    private static TripPlan Leaving(TripStart start, TripPlan trip, CelestialBody target, double home, double pass)
    {
        var orbit = start.Orbit!.Value; var gate = start.System[trip.Route[0].To]; double now = start.Clock.CurrentSeconds; IReadOnlyList<TrajectoryPredictor.Leg> legs;
        try { legs = TrajectoryPredictor.Predict(start.Here, orbit, start.Clock, start.Clock.Now, 4); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { legs = []; }
        var there = legs.Skip(1).FirstOrDefault(l => l.Body == gate); double? out_ = legs.Count > 0 && legs[0].TransitionTick is { } tick ? start.Clock.ToSeconds(tick) : null;
        double stop = trip.Arrival == TripArrival.Pass ? 0 : there is null ? Unknown(target, gate) : StopAt(target, gate, there.Elements);
        trip = trip with { PassAltitude = there?.Elements.PeriapsisRadius - gate.Radius, WantedAltitude = PassFor(gate, target, pass), NextSeconds = out_ };
        if (there is null && trip.Route[0].Kind == TripHopKind.Across && out_ > now + 900 && TransferPlanner.SteerOut(start.Here, orbit, start.Clock, gate, now + 120, trip.WantedAltitude, By(start, trip), start.Swing) is { DeltaV: > 3 } fix)
            return trip with { Step = TripStep.Correct, Burn = fix, Options = [new(now, fix.ArrivalSeconds!.Value - now, fix.DeltaV, stop, home)] };
        return trip with { Step = TripStep.Coast, Options = [new(now, there is null ? 0 : start.Clock.ToSeconds(there.StartTick) - now, 0, stop, home)] };
    }

    private static TripPlan AtTheTarget(TripStart start, TripPlan trip, double home)
    {
        var here = start.Here; var clock = start.Clock; double now = clock.CurrentSeconds, pass = trip.WantedAltitude;
        if (start.Orbit is not { } orbit) return trip with { Step = TripStep.Arrived, Options = [new(now, 0, 0, 0, home)] };
        double low = orbit.PeriapsisRadius - here.Radius; double? ahead = TimeToPeriapsis(orbit, now); bool settled = start.Steady;
        // Whatever has the shield goes first, and there has to be time to hear how it went.
        if (start.Ahead is { } first && orbit.IsHyperbolic && ahead > 1800)
        {
            double safe = TransferPlanner.PassingAltitude(here), when = Math.Max(now + ahead.Value, first.Lowest + Behind); trip = trip with { Arrival = TripArrival.Orbit, WantedAltitude = safe, GoneAhead = first.Name };
            if ((Math.Abs(low - safe) > Math.Max(2000, .1 * safe) || when > now + ahead + 60) && TransferPlanner.SetPass(here, orbit, clock, now + Math.Min(300, ahead.Value / 10), safe, when) is { } later)
                return trip with { Step = TripStep.Correct, Burn = later, PassAltitude = low, NextSeconds = now + ahead, Options = [new(now, when - now, later.DeltaV, 0, home)] };
            return trip with { Step = TripStep.Coast, PassAltitude = low, NextSeconds = now + ahead, Options = [new(now, ahead.Value, 0, 0, home)] };
        }
        if (start.DeltaV < 1 && !settled && ahead > 0)
            return trip with { Step = TripStep.Coast, Falls = true, SteerFirst = start.Abroad ? start.Beside : null, PassAltitude = low, NextSeconds = now + ahead, Options = [new(now, ahead.Value, 0, 0, home)] };
        if (trip.Arrival == TripArrival.Pass && !(ahead > 1800 && Math.Abs(low - pass) > .1 * pass))
            return trip with { Step = ahead > 0 ? TripStep.Coast : TripStep.Arrived, PassAltitude = low, NextSeconds = ahead > 0 ? now + ahead : null,
                PassSpeed = OrbitalMechanics.ToStateVectors(orbit, now + ahead!.Value).Velocity.Length, Options = [new(now, Math.Max(0, ahead.Value), 0, 0, home)] };
        if (trip.Arrival == TripArrival.Orbit && settled && (orbit.Eccentricity < .2 || TransferPlanner.Capture(here, orbit, clock) is not { } rounder || rounder.DeltaV > start.DeltaV)) return trip with { Step = TripStep.Arrived, Options = [new(now, 0, 0, 0, home)] };
        double radius = OrbitalMechanics.ToStateVectors(orbit, now).Position.Length; bool inside = radius < here.PhysicsEntryRadius * 1.02;
        PlannedBurn? burn = null; double off = Math.Abs(low - pass); bool trim = ahead > 1800 && off > (trip.Arrival == TripArrival.Air ? 2500 : Math.Max(2000, .1 * pass));
        if (trim) burn = TransferPlanner.SetPeriapsis(here, orbit, clock, now + Math.Min(300, ahead!.Value / 10), pass);
        else if (trip.Arrival == TripArrival.Orbit && !inside) burn = Held(start, orbit, low);
        double stop = trip.Arrival == TripArrival.Air ? 0 : trim ? TransferPlanner.Capture(here, orbit, clock)?.DeltaV ?? TransferEstimates.Arriving(here, 0) : burn?.DeltaV ?? TransferEstimates.Arriving(here, 0);
        return trip with
        {
            Step = trim ? TripStep.Correct : trip.Arrival == TripArrival.Air ? TripStep.Coast : TripStep.Stop, Burn = burn, PassAltitude = low, NextSeconds = ahead > 0 ? now + ahead : null,
            Options = [new(now, Math.Max(0, ahead ?? 0), trim ? burn?.DeltaV ?? 0 : 0, stop, home)], Problem = burn is null && !trim && trip.Arrival == TripArrival.Orbit && ahead < 0 ? $"The lowest point is behind you and {here.Name} will not hold on to the craft. Slow down now if you can." : null,
        };
    }

    /// <summary>The burn that stops there: into a round orbit, or, for whoever cannot pay for that, into the shortest one there is enough for.</summary>
    private static PlannedBurn? Held(TripStart start, in OrbitalElements orbit, double low)
    {
        var here = start.Here; var round = TransferPlanner.Capture(here, orbit, start.Clock); double have = .96 * start.DeltaV - 5; if (round is null || round.DeltaV <= have || !orbit.IsHyperbolic) return round;
        double near = low, far = .8 * here.SoiRadius - here.Radius; if (far <= near || TransferPlanner.Capture(here, orbit, start.Clock, far) is not { } longest || longest.DeltaV > have) return round;
        for (int i = 0; i < 40; i++) { double middle = (near + far) / 2; if (TransferPlanner.Capture(here, orbit, start.Clock, middle) is { } burn && burn.DeltaV <= have) (far, longest) = (middle, burn); else near = middle; }
        return longest;
    }

    // ---- shared ---------------------------------------------------------

    private static Swing? Roomy(TripStart start) => start.Swing is { } swing ? swing with { Roomy = true } : null;

    /// <summary>Latest useful arrival at something passing: in time for the job, as long as that can still be done.</summary>
    /// <param name="near">When the present course gets there. A little less than a day in hand is no reason to hurry.</param>
    private static double? By(TripStart start, TripPlan trip, double near = double.NegativeInfinity)
    {
        if (trip.Arrival is not (TripArrival.Pass or TripArrival.Swing)) return null;
        if (start.Due is not { } due || due < Math.Max(near, start.Clock.CurrentSeconds)) return trip.ArriveBy;
        double job = Math.Min(due, Math.Max(due - InHand, near + 600)); return trip.ArriveBy is { } last ? Math.Min(job, last) : job;
    }

    /// <summary>How high to pass the next world on the way. If only its moon matters, that is at the moon's height; if it is only a
    /// stop on the way elsewhere, wherever is comfortable.</summary>
    private static double PassFor(CelestialBody gate, CelestialBody target, double wanted)
    {
        if (gate == target) return wanted;
        var on = target; while (on is not null && on.Parent != gate) on = on.Parent;
        return on is null ? TransferPlanner.PassingAltitude(gate) : on.Orbit!.Value.SemiMajorAxis - gate.Radius;
    }

    /// <summary>The same as long as nobody can tell how fast the craft will come in.</summary>
    private static double Unknown(CelestialBody target, CelestialBody gate) => gate == target && target.Parent!.IsCentre ? TransferEstimates.StopFrom(target, 0) : TransferEstimates.Arriving(target, 0);
    private static double StopFrom(CelestialBody target, CelestialBody gate, double excess) => gate == target ? TransferEstimates.StopFrom(target, excess) : TransferEstimates.Arriving(target, excess);
    private static double StopAt(CelestialBody target, CelestialBody gate, in OrbitalElements arriving) => StopFrom(target, gate, arriving.IsHyperbolic ? Math.Sqrt(-arriving.GravitationalParameter / arriving.SemiMajorAxis) : 0);

    private static (OrbitalElements Orbit, double Seconds)? Meeting(CelestialBody here, in OrbitalElements orbit, SimClock clock, SimTime from, CelestialBody gate)
    {
        try { var legs = TrajectoryPredictor.Predict(here, orbit, clock, from, 2); return legs.Count > 1 && legs[1].Body == gate ? (legs[1].Elements, clock.ToSeconds(legs[1].StartTick)) : null; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
    }

    private static ClosestApproach Nearest(CelestialBody here, in OrbitalElements orbit, CelestialBody gate, double now, double? until = null)
    {
        double span = until - now > 60 ? until!.Value - now : TransferPlanner.TimeAhead(orbit, gate.Orbit!.Value, now);
        return TrajectoryPlan.Closest(here, orbit, t => gate.ParentRelativeState(t), now, now + span);
    }

    /// <summary>Seconds to the lowest point; negative when an open orbit has already passed it.</summary>
    internal static double? TimeToPeriapsis(in OrbitalElements orbit, double now)
    { double mean = orbit.MeanAnomalyAt(now), n = orbit.MeanMotion; return orbit.IsHyperbolic ? -mean / n : (2 * Math.PI - OrbitalMechanics.Wrap2Pi(mean)) / n; }

    private static OrbitalElements After(CelestialBody here, in OrbitalElements orbit, PlannedBurn burn, SimClock clock)
    { double t = clock.ToSeconds(new(burn.Node.Tick)); var s = OrbitalMechanics.ToStateVectors(orbit, t); return OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + ManeuverFrame.ToInertial(burn.Node.DeltaVPnr, s), here.GravitationalParameter, t); }

    private static double FallTime(CelestialBody moon, CelestialBody planet)
    { double a = (moon.Orbit!.Value.SemiMajorAxis + planet.Radius) / 2; return Math.PI * Math.Sqrt(a * a * a / planet.GravitationalParameter); }

    private static Vec3d MapNormal(in OrbitalElements orbit, double t) { var s = OrbitalMechanics.ToStateVectors(orbit, t); return Vec3d.Cross(s.Position, s.Velocity).Normalized(); }

    /// <summary>The orbit an ordinary launch ends in: low, round, and the way the world turns.</summary>
    internal static OrbitalElements LowOrbit(CelestialBody body, double now)
    {
        double r = TransferEstimates.LowOrbitRadius(body); Vec3d axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY, out_ = Vec3d.Cross(axis, Math.Abs(axis.X) < .9 ? Vec3d.UnitX : Vec3d.UnitZ).Normalized();
        return OrbitalMechanics.FromStateVectors(out_ * r, Vec3d.Cross(axis, out_).Normalized() * Math.Sqrt(body.GravitationalParameter / r), body.GravitationalParameter, now);
    }
}
