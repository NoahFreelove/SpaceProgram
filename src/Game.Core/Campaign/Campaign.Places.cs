using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.Campaigns;

/// <summary>How a craft comes into another system.</summary>
/// <param name="System">Id of that system.</param>
/// <param name="Coming">Where it is and how it moves, seen from the middle of the system.</param>
/// <param name="AtSeconds">When that is, by the clock the worlds there go by. It says nothing about when the craft left.</param>
public sealed record Arrival(string System, OrbitalState Coming, double AtSeconds);

// Other systems. The career itself always means home: its date, its money, its people and its list of craft. A flight elsewhere
// is entered in the books of that place instead, and whatever asks "ours", "present" or "logbook" gets the ones of the flight in progress.
public sealed partial class Campaign
{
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
    private bool IsHere(Mission mission) => Here is null;
    private Mission[] Flown => ActiveMissions.Where(m => m.Root is not null && IsHere(m)).ToArray();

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
        place.Vessels.Remove(vessel); place.World = null; Regroup(session); session.Computer.Rest(); Attach(session); return session;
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
        var there = Content.Database.Get<WorldDefinition>("systems", arrival.System); var record = Record; string name = record.Vessel; var craft = session.Active.Loadout; var report = EndFlight(session);
        State.Vessels.Remove(name); foreach (var active in State.Active.Values) active.Attempts.Remove(name);
        if (!State.Places.TryGetValue(arrival.System, out var place)) State.Places[arrival.System] = place = new();
        (State.World, place.World, double waited, var path) = Universe.Carry(Content.Database, there, State.World!, place.World, craft, name, arrival); place.TimeSeconds += waited;
        // It is remembered here by what it is made of and what it cost. Whatever it did before belongs to people who are not there.
        place.Vessels[name] = new(name, there.Build().Root.Name, false, 0, 0, path, [], place.TimeSeconds, place.TimeSeconds, record.Cost,
            new() { Vessel = name, Place = arrival.System, LaunchedAt = place.TimeSeconds, Cost = record.Cost, MassKg = craft.MassKg, Parts = craft.Parts.Count, Stages = craft.RemainingStages.Count + 1, HasFlown = true });
        Changed(); return report;
    }

    /// <summary>A flight in a system that is no longer installed. It is put away as it is, and the career goes on at home.</summary>
    private void PutAside(string session)
    {
        var record = Record; var place = Here!; place.World = Universe.Keep(session, [record.Vessel, .. place.Vessels.Keys]);
        place.Vessels[record.Vessel] = new(record.Vessel, "", false, 0, 0, null, record.Crew, record.LaunchedAt, place.TimeSeconds, record.Cost, record); State.Flight = null; State.Session = null;
    }
}
