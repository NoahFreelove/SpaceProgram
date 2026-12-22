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

    /// <summary>The craft that carries a name: itself, or the group it is docked in.</summary>
    private static FlightCraft? CarrierOf(FlightSession session, string vessel) =>
        session.Crafts.FirstOrDefault(c => c.VesselName == vessel)
            ?? session.Crafts.FirstOrDefault(c => c.Loadout.Assembly.Sections.Any(s => s.Name == vessel && c.Loadout.Works(s)));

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
