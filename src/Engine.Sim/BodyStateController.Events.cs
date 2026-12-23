using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core;

namespace Engine.Sim;

/// <summary>A new crater, where it is and when it was dug.</summary>
public readonly record struct CraterFormedEventArgs(CelestialBody Body, Crater Crater, SimTime Tick);

public sealed partial class BodyStateController
{
    private List<Action>? _scenarioNotifications;
    internal void DeferScenarioNotifications() => _scenarioNotifications ??= [];
    internal void FlushScenarioNotifications()
    {
        var pending = _scenarioNotifications;
        _scenarioNotifications = null;
        if (pending is not null) foreach (var notification in pending) notification();
    }
    private void PublishBodyNotification(Action notification)
    {
        if (_scenarioNotifications is { } pending) pending.Add(notification);
        else notification();
    }
    /// <summary>Raised after a crater has been dug, by an event or by a falling fragment, with the tick it happened on.
    /// A long warp may have run on past that by the time anybody looks at the clock.</summary>
    public event Action<CraterFormedEventArgs>? CraterFormed;
    private void PublishCrater(CelestialBody body, in Crater crater)
    { var dug = new CraterFormedEventArgs(body, crater, _clock.Now); PublishBodyNotification(() => CraterFormed?.Invoke(dug)); }
    /// <summary>What becomes of an event's n-body window that has no possible ending, or that the solver cannot
    /// carry further. False (the default) refuses to advance until somebody resolves it. True gives it up: the
    /// event fails, and its bodies stay on the paths they are on, or return to the orbits they had before when the
    /// hierarchy cannot hold those. A policy of the host, not part of a save.</summary>
    public bool GivesUpHopelessWindows { get; set; }
    /// <summary>Installed fixed-vocabulary event runtime, or null.</summary>
    public ScenarioEventController? Events { get; private set; }
    /// <summary>Revalidates and installs one definition. Invalid installation
    /// leaves the world and scheduler unchanged; an external window refuses.</summary>
    public ScenarioEventController InstallEvents(EventScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (Events is not null || NBodyWindows.Count != 0)
            throw new InvalidOperationException("event-install-conflict: scenario or external window already active.");
        var validated = EventScenario.LoadFromJson(scenario.DefinitionJson, _system);
        var runtime = new ScenarioEventController(validated, this, _system, _clock, _vessels, HierarchyJsonInternal());
        Events = runtime; AttachEvents(runtime); return runtime;
    }
    /// <summary>Adds events to a running world: installs <paramref name="scenario"/> when nothing is installed
    /// yet, otherwise appends it to what is there. Event ids and output names must be new. <c>atTime</c> stays
    /// absolute. Refusal changes nothing.</summary>
    /// <exception cref="InvalidDataException">The combined definition is invalid.</exception>
    /// <exception cref="InvalidOperationException">An n-body window is active.</exception>
    public ScenarioEventController AddEvents(EventScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (Events is null) return InstallEvents(scenario);
        if (NBodyWindows.Count != 0) throw new InvalidOperationException("event-install-conflict: wait for the active n-body window to resolve.");
        Events.Append(scenario); return Events;
    }
    private void AttachEvents(ScenarioEventController runtime)
    {
        _vessels.AttachScenario(runtime.PlanStep, runtime.Settle, (body, tick) => runtime.RecordImpact(body, tick),
            (window, why) => GivesUpHopelessWindows && runtime.Abandon(window, why));
        _vessels.Touchdown += hit => runtime.RecordImpact(hit.Vessel.Parent, _clock.Now, hit.Vessel.Name);
    }
    internal void RestoreEvents(ScenarioEventController.Snapshot? saved)
    {
        if (saved is null) return;
        var runtime = ScenarioEventController.Restore(saved, this, _system, _clock, _vessels);
        Events = runtime; AttachEvents(runtime);
    }
}
