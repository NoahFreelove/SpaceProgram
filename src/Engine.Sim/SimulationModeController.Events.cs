using System;
using Engine.Core;

namespace Engine.Sim;

public sealed partial class SimulationModeController
{
    private Func<long, long>? _scenarioPlan;
    private Action? _scenarioSettle;
    private Action<CelestialBody, SimTime>? _scenarioImpact;
    private Func<NBodyWindow, string, bool>? _scenarioAbandon;
    internal void AttachScenario(Func<long, long> plan, Action settle, Action<CelestialBody, SimTime> impact, Func<NBodyWindow, string, bool> abandon)
    { _scenarioPlan = plan; _scenarioSettle = settle; _scenarioImpact = impact; _scenarioAbandon = abandon; }

    internal Vessel SpawnScenarioImpactor(string name, CelestialBody parent, OrbitalState state,
        double mass, double radius, double dragArea)
    {
        foreach (var existing in _vessels)
            if (existing.Name == name) throw new ArgumentException("event-duplicate-output: vessel name already exists.");
        var orbit = new OrbitalElements(state.Position.Length, 0, 0, 0, 0, 0, _clock.CurrentSeconds, parent.GravitationalParameter);
        var vessel = new Vessel(name, parent, orbit, mass, 1) { DragArea = dragArea };
        vessel.SetScenarioCollisionRadius(radius);
        vessel.EnterPhysics(state);
        Register(vessel);
        return vessel;
    }
}
