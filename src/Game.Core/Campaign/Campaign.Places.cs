using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;

namespace Game.Core.Campaigns;

/// <summary>How a craft comes into another system.</summary>
/// <param name="System">Id of that system.</param>
/// <param name="Coming">Where it is and how it moves, seen from the middle of the system or from <paramref name="Around"/>.</param>
/// <param name="AtSeconds">When that is, by the clock the worlds there go by. It says nothing about when the craft left.</param>
/// <param name="Around">The body whose pull it is under, when that is not the one in the middle.</param>
public sealed record Arrival(string System, OrbitalState Coming, double AtSeconds, string? Around = null);

/// <summary>What is said when a craft has gone to another star, and what lies between here and there.</summary>
/// <param name="Star">What the star is called.</param>
/// <param name="Speed">Speed it left with, m/s.</param>
/// <param name="Off">How far beside the straight way, radians.</param>
/// <param name="LightYears">How far it is.</param>
/// <param name="Years">How long it takes, in years of home.</param>
/// <param name="Text">The debrief: one sentence.</param>
/// <param name="Between">The page that is turned, line by line.</param>
public sealed record Farewell(string Vessel, string Star, double Speed, double Off, double LightYears, double Years, string Text, IReadOnlyList<string> Between);

// Other systems. The career itself always means home: its date, its money, its people and its list of craft. A flight elsewhere
// is entered in the books of that place instead, and whatever asks "ours", "present" or "logbook" gets the ones of the flight in progress.
public sealed partial class Campaign
{
    /// <summary>Whether the flight in progress is in another system.</summary>
    public bool IsAway => State.Flight?.Place is not null;
    /// <summary>The place the flight in progress is in, or null at home.</summary>
    private CareerPlace? Here => State.Flight?.Place is { } id ? State.Places[id] : null;
    private SortedDictionary<string, VesselRecord> Ours => Here?.Vessels ?? State.Vessels;
    private List<FlightLogEntry> Logbook => Here?.Log ?? State.Log;
    private SortedDictionary<string, double> Tallies => Here?.Statistics ?? State.Statistics;
    /// <summary>The time where the flight in progress is.</summary>
    private double Present => Here?.TimeSeconds ?? State.TimeSeconds;
    private void Count(string statistic, double by = 1) => Tallies[statistic] = Tallies.GetValueOrDefault(statistic) + by;
    private void Best(string statistic, double value) => Tallies[statistic] = Math.Max(Tallies.GetValueOrDefault(statistic), value);
    private void Elapse(double until) { if (Here is { } place) place.TimeSeconds = Math.Max(place.TimeSeconds, until); else AdvanceTo(until); }

    /// <summary>A world as it goes into records that home and the other systems share.</summary>
    private string Named(string body) => State.Flight?.Place is { } id ? $"{id}:{body}" : body;
    /// <summary>Whether a mission is about the system the flight in progress is in.</summary>
    private bool IsHere(Mission mission) => mission.Place == State.Flight?.Place;
    private Mission[] Flown => ActiveMissions.Where(m => m.Root is not null).ToArray();

    private bool IsOurs(string vessel) => State.Vessels.ContainsKey(vessel) || PlaceOf(vessel) is not null;
    /// <summary>The system one of our craft is in, or null for one at home, and for one nobody has heard of.</summary>
    public string? PlaceOf(string vessel) => State.Vessels.ContainsKey(vessel) ? null : State.Places.FirstOrDefault(p => p.Value.Vessels.ContainsKey(vessel)).Key;
    /// <summary>Whether a system is there to be flown in. One from a mod that is not in use waits as it was left.</summary>
    public bool CanVisit(string place) => State.Places.ContainsKey(place) && Content.Database.Find("systems", place) is not null;

    /// <summary>Enters a flight in the books of the system it takes place in. Without this every world of home that is missing there would count as lost.</summary>
    private void Arrive(FlightSession session)
    {
        string? place = session.World.Id == Content.World.Id ? null : session.World.Id; if (place is not null) State.Places.TryAdd(place, new());
        if (Record.Place != place) State.Flight = Record with { Place = place };
    }

    private FlightSession ResumeElsewhere(string vessel, string id)
    {
        if (!CanVisit(id)) throw new InvalidOperationException($"{vessel} is in a system that is not installed at the moment.");
        var place = State.Places[id]; var left = place.Vessels[vessel]; if (place.World is null) throw new InvalidOperationException("The world this craft is in was not saved.");
        var session = Universe.Resume(Content.Database, Content.Database.Get<WorldDefinition>("systems", id), place.World, left.DockedTo ?? vessel, 0, place.TimeSeconds - left.LaunchedAt, [], out _);
        if (left.DockedTo is { } host && !session.SwitchTo(vessel) && place.Vessels.TryGetValue(host, out var other)) (vessel, left) = (host, other);
        State.Flight = left.Flight with { Place = id, StartedAt = place.TimeSeconds, ClockAtStart = session.Clock.CurrentSeconds };
        place.Vessels.Remove(vessel); place.World = null; Regroup(session); session.Computer.Rest(); Attach(session); Changed(); return session;
    }

    /// <summary>Why the craft being flown cannot be sent to another system, or null.</summary>
    public string? CrossingProblem(FlightSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Here is not null ? "It has come far enough." : Record.Crew.Length > 0 || AttachedTo(Record.Vessel).Any(v => v.Crew.Length > 0) ? "Nobody lives long enough to get there."
            : AttachedTo(Record.Vessel).Length > 0 ? "It cannot go with another craft attached." : PreviewEnd(session).Outcome != FlightOutcome.LeftInOrbit ? "It is not on its way anywhere." : null;
    }

    /// <summary>Ends the flight in progress because the craft leaves for another system, and lets it come into that one from outside. What lies between is not flown and
    /// not counted: nothing at home moves on by a second.</summary>
    /// <returns>The debrief at home. The craft waits in its new place for <see cref="ResumeFlight"/>.</returns>
    /// <exception cref="InvalidOperationException">See <see cref="CrossingProblem"/>.</exception>
    public FlightReport Cross(FlightSession session, Arrival arrival)
    {
        ArgumentNullException.ThrowIfNull(arrival); if (CrossingProblem(session) is { } why) throw new InvalidOperationException(why);
        var there = Content.Database.Get<WorldDefinition>("systems", arrival.System); var record = Record; string name = record.Vessel; var craft = session.Active.Loadout; var report = EndFlight(session, true);
        State.Vessels.Remove(name); foreach (var active in State.Active.Values) active.Attempts.Remove(name);
        if (!State.Places.TryGetValue(arrival.System, out var place)) State.Places[arrival.System] = place = new();
        (State.World, place.World, double waited, var path) = Universe.Carry(Content.Database, there, State.World!, place.World, craft, name, arrival); place.TimeSeconds += waited;
        // It is remembered here by what it is made of and what it cost. Whatever it did before belongs to people who are not there.
        place.Vessels[name] = new(name, arrival.Around ?? there.Build().Root.Name, false, 0, 0, path, [], place.TimeSeconds, place.TimeSeconds, record.Cost,
            new() { Vessel = name, Place = arrival.System, LaunchedAt = place.TimeSeconds, Cost = record.Cost, MassKg = craft.MassKg, Parts = craft.Parts.Count, Stages = craft.RemainingStages.Count + 1, HasFlown = true });
        Changed(); return report;
    }

    // ---- leaving for good ------------------------------------------------

    /// <summary>The way to another system that the story has opened, or null. There is none for a craft that has already gone one.</summary>
    public Crossing? Onward => State.Flight is { Place: null } ? WayOut : null;
    private Crossing? WayOut => Content.Crossings.FirstOrDefault(c => c.When?.Holds(State, TriggerContext.About("")) ?? true);
    /// <summary>Whether anything aboard still makes electricity after such a time: a generator is cold by then, and a battery is flat.</summary>
    private static bool Wakes(CraftLoadout craft) => Enumerable.Range(0, craft.Parts.Count).Any(i => craft.Parts[i].Definition.Solar is not null && !craft.Status[i].Broken);

    /// <summary>The star at the end of it, for the trip planner.</summary>
    public FarStar? Beyond => Onward is { } way ? Content.StarOf(way) : null;

    /// <summary>Why the craft being flown is not on its way to that star, or null when it is and nothing lies between any more.</summary>
    public string? DepartureProblem(FlightSession session)
    {
        ArgumentNullException.ThrowIfNull(session); if (Beyond is not { } star) return "Nobody has thought of a place to send it.";
        var vessel = session.Vessel; if (vessel.Parent.Parent is not null) return $"It is still with {vessel.Parent.Name}.";
        if (session.Telemetry.Orbit is not { } || Universe.PathOf(vessel, session.Clock.CurrentSeconds) is not { } path) return "It is not on its way anywhere.";
        var way = Swing.Beyond(path, star);
        return !path.IsHyperbolic ? "It stays with the Sun." : way.Excess < star.Least ? "It is too slow. It would get there, but nothing would be left of it."
            : way.Excess > star.Most ? "It is too fast. Nothing over there could stop it." : !Wakes(session.Active.Loadout) ? "It has no solar panels, and nothing else aboard would wake it when it gets there." : way.Off > star.Within ? $"It goes {way.Off * 180 / Math.PI:0.#}° past {star.Name}."
            : TransferPlanner.Handover(vessel.Parent, path, session.Clock, session.Clock.TickCount) is { } next ? $"It meets {next.Body.Name} first." : CrossingProblem(session);
    }

    /// <summary>Lets a craft go. It is on its way to another star, and the next that anybody hears of it is from there.</summary>
    /// <returns>The debrief at home.</returns>
    /// <exception cref="InvalidOperationException">See <see cref="DepartureProblem"/>.</exception>
    public FlightReport Depart(FlightSession session)
    {
        if (DepartureProblem(session) is { } why) throw new InvalidOperationException(why);
        var way = Onward!; var star = Beyond!; var there = Content.Database.Get<WorldDefinition>("systems", way.To); var place = State.Places.GetValueOrDefault(way.To); double time = session.Clock.CurrentSeconds;
        var leaves = Swing.Beyond(Universe.PathOf(session.Vessel, time)!.Value, star); double excess = leaves.Excess; string vessel = Record.Vessel; var system = there.Build();
        var arrival = Welcome.Find(system, star.Way, excess, way.Catch, way.Goal, way.Distance, way.Beside, place?.TimeSeconds ?? 0) ?? throw new InvalidOperationException($"There is no way into {star.Name} at this speed.");
        var report = Cross(session, new(way.To, arrival.Coming, arrival.AtSeconds, system[way.Catch].Parent!.Name)); place = State.Places[way.To];
        // The first one there starts the calendar. Whoever follows is steered to come in the same age.
        if (place.YearsLater <= 0) place.YearsLater = Math.Round(star.LightYears * Heavens.LightYear / excess / (Content.Rules.YearMonths * Content.Rules.MonthDays * Units.DaySeconds));
        if (way.Flag is { } flag) Run([new("setFlag", Name: flag)]); Settle();
        return report with { Farewell = new(vessel, star.Name, excess, leaves.Off, star.LightYears, place.YearsLater, way.Debrief, [.. (way.Page ?? []).Select(l => l.Replace("{years}", place.YearsLater.ToString("N0", CultureInfo.InvariantCulture), StringComparison.Ordinal))]) };
    }

    /// <summary>So long before the other half goes by, somebody has to be told, seconds. It is time enough to change over, plan a burn and turn.</summary>
    private const double Changeover = 240;
    private string? _comes; private double _comesAt;
    /// <summary>Stops the clock for a craft of ours that comes past here once and could still stop. Whoever is busy with the bell would otherwise warp until the ship has gone.</summary>
    private void LookBack(FlightSession session)
    {
        double now = session.Clock.CurrentSeconds; var here = session.Vessel.Parent; (string Name, double At)? next = null;
        foreach (var craft in session.Flyable)
        {
            if (craft == session.Active || session.VesselOf(craft) is not { Mode: not VesselMode.Landed } vessel || vessel.Parent != here || Universe.PathOf(vessel, now) is not { IsHyperbolic: true } path) continue;
            if (TripPlanner.TimeToPeriapsis(path, now) is > 0 and var left && now + left < (next?.At ?? double.PositiveInfinity) && StageAnalysis.Stages(craft.Loadout).Any(s => s.DeltaV > 1)) next = (craft.VesselName, now + left);
        }
        if (next is not { } ship) { session.Appointment = null; return; }
        // Once for each time it comes: the moment is worked out again on every tick and moves by a hair.
        if (_comes == ship.Name && Math.Abs(_comesAt - ship.At) < Changeover) { session.Appointment = null; return; }
        if (now < ship.At - Changeover - FlightSession.TickSeconds) { session.Appointment = ship.At - Changeover; return; }
        (_comes, _comesAt) = (ship.Name, ship.At); session.Appointment = null; session.CancelWarp(); Notice(new(NoticeKind.ComesPast, ship.Name, ship.At - now, ship.Name));
    }

    /// <summary>A flight in a system that is no longer installed. It is put away as it is, and the career goes on at home.</summary>
    private void PutAside(string session)
    {
        var record = Record; var place = Here!; place.World = Universe.Keep(session, [record.Vessel, .. place.Vessels.Keys]);
        place.Vessels[record.Vessel] = new(record.Vessel, "", false, 0, 0, null, record.Crew, record.LaunchedAt, place.TimeSeconds, record.Cost, record); State.Flight = null; State.Session = null;
    }
}
