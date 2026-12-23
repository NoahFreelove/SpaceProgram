using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>The flight session's side of the living universe: joining event sets, story flags and news.</summary>
public sealed partial class FlightSession
{
    private ScenarioEventController? _heard;
    private readonly Queue<ScenarioEventState> _news = new();
    private readonly Dictionary<string, int> _craters = [];
    private Dictionary<string, (WorldHeadline? Headline, string? Struck)> _authored = [];

    /// <summary>Adds an authored set to this world; its dates count from now unless given a start
    /// (or from the next local day, for a set that asks for it). Adding a set
    /// twice is refused, because event ids are unique in a world.</summary>
    /// <exception cref="InvalidOperationException">An n-body encounter is under way; try again after it.</exception>
    public void AddEvents(string eventSetId, double? startSeconds = null)
    {
        var set = Content.Get<WorldEventSet>("events", eventSetId);
        if (set.World is { } world && world != World.Id) throw new InvalidDataException($"Event set '{eventSetId}' belongs to the '{world}' system.");
        set.Validate();
        Bodies.AddEvents(set.Build(System, startSeconds ?? set.StartFor(System[World.Site().Body], Clock.CurrentSeconds))); ListenForWorldEvents();
    }

    /// <summary>True once <see cref="AddEvents"/> has brought this set into the world, saves included.</summary>
    public bool HasEvents(string eventSetId) => Bodies.Events is { } events
        && Content.Get<WorldEventSet>("events", eventSetId).Events.OfType<JsonObject>().All(e => events.States.Any(s => s.Id == (string?)e["id"]));

    /// <summary>Tells authored events that something happened in the campaign (<c>onFlag</c>, <c>unlessFlag</c>).</summary>
    public void RaiseStoryFlag(string flag) =>
        (Bodies.Events ?? throw new InvalidOperationException("No events are installed to hear a flag.")).SetFlag(flag);

    private void ListenForWorldEvents()
    {
        Bodies.CraterFormed -= OnCrater; Bodies.CraterFormed += OnCrater; Bodies.WorldsCollided -= _met.Enqueue; Bodies.WorldsCollided += _met.Enqueue;
        if (Bodies.Events is not { } events) return;
        _authored = Content.All<WorldEventSet>("events").SelectMany(set => set.Events.OfType<JsonObject>().Select(e => (Id: (string?)e["id"] ?? "", Set: set, Json: e)))
            .GroupBy(e => e.Id).ToDictionary(g => g.Key, g => (g.First().Set.Headlines?.GetValueOrDefault(g.Key),
                (string?)(g.First().Json["effects"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(f => (string?)f["type"] == "addCrater")?["target"]));
        if (ReferenceEquals(_heard, events)) return;
        foreach (var body in System.Bodies) _craters[body.Name] = body.Craters.Count;
        _heard = events; events.StateChanged += _news.Enqueue;
    }

    /// <summary>Announces what the last advance brought. Called after the step, when the world may be changed.</summary>
    private void ReportWorldEvents()
    {
        while (_news.TryDequeue(out var state))
        {
            var (headline, struck) = _authored.GetValueOrDefault(state.Id);
            if (state.Phase is ScenarioEventPhase.Resolved && state.StartedTick != state.FinishedTick) ReleaseCoasting();
            if (headline is null || state.Phase is not (ScenarioEventPhase.Running or ScenarioEventPhase.Resolved)
                || state.Phase == ScenarioEventPhase.Resolved && state.StartedTick != state.FinishedTick) continue;
            if (headline.StopWarp) RequestedWarp = 1;
            Raise(struck is null ? FlightEventKind.WorldEvent : FlightEventKind.BodyImpact, state.Id, headline.Text, data: struck,
                position: struck is null ? null : NewestCrater());
        }
    }

    /// <summary>Where the last crater was dug, in the active craft's frame, so that a listener knows how far off it was.</summary>
    private Vec3d? NewestCrater()
    {
        double time = Clock.CurrentSeconds; CelestialBody? struck = null; foreach (var body in System.Bodies) if (body.Craters.Count > _craters.GetValueOrDefault(body.Name)) struck = body;
        foreach (var body in System.Bodies) _craters[body.Name] = body.Craters.Count;
        if (struck is null) return null; Vec3d site = struck.Craters[^1].BodyFixedDirection * struck.Radius;
        return struck.AbsolutePosition(time) + (struck.Rotation?.ToParentRelative(site, time) ?? site) - Vessel.Parent.AbsolutePosition(time);
    }

    /// <summary>An encounter integrates every craft in flight. Afterwards those that can coast go back to
    /// rails; otherwise one forgotten probe would hold the whole world to the physics warp limit.</summary>
    private void ReleaseCoasting()
    {
        foreach (var vessel in Controller.Vessels.Where(v => v.Mode == VesselMode.Physics && v.Name != Active.VesselName).ToArray())
            try { Controller.SwitchToRails(vessel); }
            catch (InvalidOperationException) { }   // still falling, burning or in air: it is where it belongs
    }
}
