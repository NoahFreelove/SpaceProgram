using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.Campaigns;

/// <summary>The universe between flights. It is stored as it was left and usually only moves on at the next launch;
/// while something authored is on its way there, it keeps up with the calendar, so that a moon
/// is lost on its date whether or not anybody was up there to see it.</summary>
public sealed partial class Campaign
{
    private Universe.Passed? _passed;
    private bool Expecting => State.Events.Any(e => e is { StartedAt: not null, Over: false });

    /// <summary>Brings the stored world to the present and reports what happened in it.</summary>
    /// <param name="regardless">Also when no time has passed: the story has something to tell it.</param>
    private void CatchUp(bool regardless = false)
    {
        if (State.Flight is not null || State.World is null) return;
        var due = State.Events.Where(e => e is { StartedAt: null, AtOnce: true }).Select(e => e.Id).ToArray();
        if (due.Length == 0 && !(Expecting && (regardless || State.TimeSeconds > State.WorldAt))) return;
        (_passed, var started) = Universe.Pass(State.World, State.TimeSeconds - State.WorldAt, Content.HeededFlags.Where(f => State.Flag(f) == "true"), due, Content.Database, Content.World, _passed);
        var after = _passed.Sim; State.World = _passed.Text; State.WorldAt = State.TimeSeconds;
        Began(started);
        Settled(after.Controller.Vessels);
        Report(after.BodyController.Events?.States ?? [], after.System.Bodies.Select(b => b.Name).ToArray(), Met(after.BodyController, after.System.Bodies));
    }

    /// <summary>Day 0 for these sets, and for the missions that count from it.</summary>
    private void Began(IReadOnlyList<string> sets)
    {
        if (sets.Count == 0) return;
        foreach (var e in State.Events.Where(e => sets.Contains(e.Id))) e.StartedAt = State.TimeSeconds;
        foreach (var m in ActiveMissions.Where(m => m.Json.Clock is { } clock && sets.Contains(clock))) State.Active[m.Id] = State.Active[m.Id] with { DeadlineAt = DueAt(m) };
        Changed();
    }

    /// <summary>News that reached the office rather than a cockpit.</summary>
    private void Report(IReadOnlyList<ScenarioEventState> events, string[] bodies, IReadOnlyList<WorldCollision> met)
    {
        var news = new List<(string Trigger, string Subject)>();
        foreach (var c in met) { Notice(new(NoticeKind.Events, FlightSession.Tidings(c), 0, c.Larger)); news.Add(("worldsCollided", c.Larger)); }
        foreach (var e in events.Where(e => e.Phase == ScenarioEventPhase.Resolved && State.Flags.TryAdd("seen." + e.Id, "true")))
        {
            if (Content.Headlines.TryGetValue(e.Id, out var text)) Notice(new(NoticeKind.Events, text, 0, e.Id));
            news.Add(("worldEvent", e.Id));
        }
        // What was lost comes first: the last event of a set is usually somebody saying that it is over.
        foreach (string gone in Content.BodyNames.Where(n => !bodies.Contains(n) && State.Flag("lost." + n) != "true").ToArray()) { Lose(gone); news.Insert(0, ("bodyLost", gone)); }
        Find(bodies); foreach (string set in CloseEventSets(events)) news.Add(("eventsOver", set));
        Strand(); if (news.Count > 0) Changed();
        foreach (var (trigger, subject) in news) Trigger(trigger, TriggerContext.About(subject));
    }

    /// <summary>Notes which worlds have run into each other and which of them have another surface now. Returns the collisions that nobody has been told of.</summary>
    private List<WorldCollision> Met(BodyStateController world, IEnumerable<CelestialBody> bodies)
    {
        foreach (var body in bodies) if (body.Remade && State.Flags.TryAdd("remade." + body.Name, "true")) Changed();
        return world.Collisions.Where(c => State.Flags.TryAdd($"met.{c.Tick}.{c.Larger}", "true")).ToList();
    }

    /// <summary>Why nothing can be launched from a site any more, or null while something can.</summary>
    public string? GroundLost(string? site = null)
    {
        var pad = Content.World.Site(site ?? Content.Rules.HomeSite);
        return Known("lost.", pad.Body) ? $"{pad.Body} is gone, and {pad.Name} with it. Nothing can be launched from there." : Known("remade.", pad.Body) ? $"{pad.Body} has melted, and {pad.Name} with it. Nothing can be launched from there." : null;
    }
    /// <summary>Says once, and plainly, that the career has lost the ground it launched from. What is out there can still be flown.</summary>
    private void Strand()
    {
        if (GroundLost() is not { } why || !State.Flags.TryAdd("stranded", "true")) return;
        Notice(new(NoticeKind.Events, $"{why} {(State.Vessels.Count == 0 ? "This career ends here, unless there is an older save." : "Craft that are out there can still be flown, but no new ones will follow.")}")); Changed();
    }

    /// <summary>Notes what became of the craft we left out there. Craft can go down with a moon;
    /// nobody dies off-screen: their crews saw it coming and left.</summary>
    private void Settled(IReadOnlyCollection<Vessel> vessels)
    {
        foreach (var (name, left) in State.Vessels.ToArray())
            if (vessels.FirstOrDefault(v => v.Name == (left.DockedTo ?? name)) is not { } v)
            {
                foreach (string id in left.Crew) if (State.Crew.TryGetValue(id, out var c) && c.Status == CrewStatus.Away) { c.Status = CrewStatus.Ready; c.Vessel = null; }
                State.Vessels.Remove(name); Notice(new(NoticeKind.Events, $"{name} was at {left.Body}, and is gone", 0, name));
            }
            else if (v.Parent.Name != left.Body) State.Vessels[name] = left with { Body = v.Parent.Name, Landed = v.Mode == VesselMode.Landed, Orbit = v.Mode == VesselMode.Landed ? null : v.Orbit };
    }

    /// <summary>Marks event sets that have nothing left to do and returns them.</summary>
    private List<string> CloseEventSets(IReadOnlyList<ScenarioEventState> events)
    {
        var closed = new List<string>(); if (events.Count == 0) return closed;
        var phase = new Dictionary<string, ScenarioEventPhase>(StringComparer.Ordinal); foreach (var s in events) phase[s.Id] = s.Phase;
        foreach (var e in State.Events.Where(e => e is { StartedAt: not null, Over: false } && Content.Database.Find("events", e.Id) is not null))
        {
            var set = Content.Database.Get<WorldEventSet>("events", e.Id); var ids = set.Events.Select(x => (string?)x?["id"] ?? "").ToArray();
            if (!ids.All(phase.ContainsKey) || !ids.All(id => Finished(phase[id]) || CampaignContent.WaitsForFlag(set, id))) continue;
            e.Over = true; closed.Add(e.Id);
        }
        return closed;
    }
}
