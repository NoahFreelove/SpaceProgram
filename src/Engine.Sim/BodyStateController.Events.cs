using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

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
    private void AttachEvents(ScenarioEventController runtime)
    {
        _vessels.AttachScenario(runtime.PlanStep, runtime.Settle, runtime.RecordImpact);
        _vessels.Touchdown += hit => runtime.RecordImpact(hit.Vessel.Parent, _clock.Now);
    }
    internal void RestoreEvents(ScenarioEventController.Snapshot? saved)
    {
        if (saved is null) return;
        var runtime = ScenarioEventController.Restore(saved, this, _system, _clock, _vessels);
        Events = runtime; AttachEvents(runtime);
    }
}
