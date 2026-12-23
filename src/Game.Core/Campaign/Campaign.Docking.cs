using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.Campaigns;

/// <summary>One craft of a docked group and who sits in it.</summary>
/// <param name="Section">Index into the group's sections, for the pumps.</param>
public sealed record Berth(string Vessel, int Section, int Seats, IReadOnlyList<CrewMember> Crew)
{ public int Free => Math.Max(0, Seats - Crew.Count); }

// Craft that are docked fly as one and are saved as one, but each keeps its line in the books: its name, its price, its crew
// and its history. The line only says which craft it is attached to, so everything comes apart again without guessing.
public sealed partial class Campaign
{
    /// <summary>Lines of the craft attached to another one.</summary>
    private VesselRecord[] AttachedTo(string host) => State.Vessels.Values.Where(v => v.DockedTo == host).ToArray();

    /// <summary>Brings the books in line with what is docked to what.</summary>
    private void Regroup(FlightSession session)
    {
        foreach (var craft in session.Crafts)
            foreach (var section in craft.Loadout.Assembly.Sections)
            {
                string name = section.Name ?? craft.VesselName; string? host = name == craft.VesselName ? null : craft.VesselName;
                if (host is not null && !craft.Loadout.Works(section)) continue;   // a port that was torn off somebody
                if (State.Vessels.TryGetValue(name, out var line) && line.DockedTo != host) { State.Vessels[name] = line with { DockedTo = host }; Changed(); }
            }
    }

    /// <summary>Opens a line for every piece that has come off a craft of ours and can be flown by itself: a lander let go from its mother ship, or
    /// the ship a probe was dropped from.</summary>
    private void EnterParted(FlightSession session)
    {
        foreach (var craft in session.Flyable) if (craft.VesselName != Record.Vessel && !State.Vessels.ContainsKey(craft.VesselName)) Enter(session, craft);
    }

    /// <summary>Opens a line for a craft that has parted from the one being flown. It takes along whoever has no seat in what is left, its share of
    /// the price, and what has been achieved so far.</summary>
    private void Enter(FlightSession session, FlightCraft craft)
    {
        var mother = Record; string name = craft.VesselName; int seats = Content.Parts.SeatsOf(craft.Loadout), left = 0; double mine = 0, theirs = Content.Parts.CostOf(craft.Loadout);
        if (CarrierOf(session, mother.Vessel) is { } rest)
        {
            var own = rest.Loadout; var section = own.Assembly.Sections.First(s => (s.Name ?? rest.VesselName) == mother.Vessel);
            left = section.Parts.Sum(i => Content.Parts.SeatsOf(own.Parts[i].Definition)); mine = Content.Parts.CostOf(own);
        }
        string[] crew = mother.Crew.Skip(left).Take(seats).ToArray(); mother.Crew = mother.Crew.Except(crew).ToArray();
        double cost = Math.Round(mother.Cost * theirs / Math.Max(1, mine + theirs)); mother.Cost -= cost;
        foreach (string id in crew) if (State.Crew.TryGetValue(id, out var c)) { c.Vessel = name; c.Status = CrewStatus.Away; }
        foreach (var active in State.Active.Values) if (active.Attempts.TryGetValue(mother.Vessel, out var done)) active.Attempts[name] = done.Select(p => p with { }).ToArray();
        static SortedSet<string> Copy(SortedSet<string> set) => new(set, StringComparer.Ordinal);
        var record = mother with
        {
            Vessel = name, Crew = crew, Cost = cost, MassKg = craft.Vessel.MassKg, Parts = craft.Loadout.Parts.Count, Stages = craft.Loadout.RemainingStages.Count + 1, ScienceSent = 0,
            DestroyedAt = null, Data = [], Bodies = Copy(mother.Bodies), Landings = Copy(mother.Landings), Given = Copy(mother.Given), Completed = [],
        };
        State.Vessels[name] = At(new(name, "", false, 0, 0, null, crew, mother.LaunchedAt, State.TimeSeconds, cost, record), craft.Vessel, session.Clock.CurrentSeconds); Changed();
    }

    /// <summary>The craft that carries a name: itself, or the group it is docked in.</summary>
    private static FlightCraft? CarrierOf(FlightSession session, string vessel) =>
        session.Crafts.FirstOrDefault(c => c.VesselName == vessel)
            ?? session.Crafts.FirstOrDefault(c => c.Loadout.Assembly.Sections.Any(s => s.Name == vessel && c.Loadout.Works(s)));

    /// <summary>Whether nothing of a craft can fly any more. Its wreck may still be in the world and answer to its name.</summary>
    private static bool IsGone(FlightSession session, string vessel) => CarrierOf(session, vessel) is null or { Condition: HullCondition.Destroyed };

    /// <summary>A line with the place its craft is at now.</summary>
    private static VesselRecord At(VesselRecord line, Vessel vessel, double now)
    {
        bool landed = vessel.Mode == VesselMode.Landed; var here = vessel.ParentRelativeState(now).Position;
        var (latitude, longitude) = Geography.FromDirection(vessel.Parent.Rotation?.ToBodyFixed(here, now) ?? here);
        return line with { Body = vessel.Parent.Name, Landed = landed, Latitude = latitude, Longitude = longitude, Orbit = Universe.PathOf(vessel, now) };
    }

    /// <summary>Closes the lines of craft that came home, or did not, attached to another one.</summary>
    /// <returns>Science brought home aboard them.</returns>
    private double SettleAttached(string host, FlightOutcome outcome, double? destroyedAt, string at, List<CrewReport>? reports = null)
    {
        double science = 0; foreach (var line in AttachedTo(host)) science += Close(line, outcome, destroyedAt, at, reports); return science;
    }

    private double Close(VesselRecord line, FlightOutcome outcome, double? destroyedAt, string at, List<CrewReport>? reports = null)
    {
        double science = 0; var record = line.Flight with { DestroyedAt = destroyedAt }; State.Vessels.Remove(line.Name);
        if (outcome == FlightOutcome.Recovered) foreach (var data in record.Data) science += Credit(data, 1);
        else if (outcome == FlightOutcome.Destroyed) State.Count("vesselsLost");
        foreach (var c in line.Crew.Select(id => State.Crew.GetValueOrDefault(id)).OfType<CrewMember>())
        { var report = SettleCrew(c, record, outcome, Content.Home.Body); reports?.Add(report); }
        State.Log.Add(new(line.Name, line.LaunchedAt, State.TimeSeconds, outcome, at, line.Crew, line.Cost, 0, record.ScienceSent, record.MaxAltitude,
            record.MaxSpeed, record.Completed.ToArray())); Changed();
        return science;
    }

    // ---- crew ----------------------------------------------------------

    /// <summary>Who sits where in the docked group being flown, the craft at the controls first.</summary>
    public IReadOnlyList<Berth> Berths(FlightSession session)
    {
        var loadout = session.Active.Loadout; var berths = new List<Berth>(); if (State.Flight is null) return berths;
        foreach (var section in loadout.Assembly.Sections)
        {
            string name = section.Name ?? session.Active.VesselName; if (name != session.Active.VesselName && !loadout.Works(section)) continue;
            string[]? crew = name == Record.Vessel ? Record.Crew : State.Vessels.GetValueOrDefault(name)?.Crew; if (crew is null) continue;
            berths.Add(new(name, section.Index, loadout.StoresOf(section.Index).Seats,
                crew.Select(id => State.Crew.GetValueOrDefault(id)).OfType<CrewMember>().ToArray()));
        }
        return berths;
    }

    /// <summary>Why somebody cannot go through the hatch to another craft of the docked group, or null.</summary>
    public string? CrewMoveProblem(FlightSession session, string id, string to)
    {
        var berths = Berths(session); var from = berths.FirstOrDefault(b => b.Crew.Any(c => c.Id == id));
        var there = berths.FirstOrDefault(b => b.Vessel == to);
        return from is null ? "Nobody by that name is aboard" : there is null ? $"{to} is not docked here" : from == there ? $"Already in {to}"
            : there.Seats == 0 ? $"{to} has no seats" : there.Free == 0 ? $"Every seat in {to} is taken" : null;
    }

    /// <summary>Sends somebody through the hatch.</summary>
    /// <exception cref="InvalidOperationException">See <see cref="CrewMoveProblem"/>.</exception>
    public void MoveCrew(FlightSession session, string id, string to)
    {
        if (CrewMoveProblem(session, id, to) is { } why) throw new InvalidOperationException(why + ".");
        string from = Berths(session).First(b => b.Crew.Any(c => c.Id == id)).Vessel; var member = State.Crew[id];
        Seat(from, crew => crew.Where(c => c != id).ToArray()); Seat(to, crew => [.. crew, id]);
        member.Vessel = to; member.Status = to == Record.Vessel ? CrewStatus.Flying : CrewStatus.Away; Changed();

        void Seat(string vessel, Func<string[], string[]> change)
        {
            if (vessel == Record.Vessel) { Record.Crew = change(Record.Crew); return; }
            var line = State.Vessels[vessel]; string[] crew = change(line.Crew);
            State.Vessels[vessel] = line with { Crew = crew, Flight = line.Flight with { Crew = crew } };
        }
    }
}
