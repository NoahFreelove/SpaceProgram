using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Engine.Core;

namespace Engine.Sim;

/// <summary>One-shot authored event lifecycle.</summary>
public enum ScenarioEventPhase { Armed, Running, Resolved, Skipped, Failed }
/// <summary>Read-only event status with exact boundaries and stable diagnostics.</summary>
public readonly record struct ScenarioEventState(string Id, ScenarioEventPhase Phase,
    SimTime? StartedTick, SimTime? FinishedTick, string? Rule, string? Detail);

/// <summary>Body-controller-owned events advanced only by the simulation clock.</summary>
public sealed partial class ScenarioEventController
{
    private readonly BodyStateController _bodies;
    private readonly StarSystem _system;
    private readonly SimClock _clock;
    private readonly SimulationModeController _vessels;
    private ScenarioEventState[] _states;
    private long?[][] _latched;
    private readonly SortedSet<string> _flags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _fieldOutputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _windowOwners = new(StringComparer.Ordinal);
    private readonly string _initialSystem;
    private readonly HashSet<string> _initialBodies;
    private readonly Dictionary<string, int> _bodyOutputOwners = new(StringComparer.Ordinal);
    private readonly List<ScenarioEventState> _notifications = [];
    private bool _settling;
    /// <summary>Source definition; <see cref="BodyStateController.AddEvents"/> replaces it with a longer one.</summary>
    public EventScenario Scenario { get; private set; }
    /// <summary>Current states in source order.</summary>
    public IReadOnlyList<ScenarioEventState> States { get; private set; }
    /// <summary>Flags raised so far, in ordinal order.</summary>
    public IReadOnlyCollection<string> Flags => _flags;
    /// <summary>Post-settlement notification; terminal status is stored first.</summary>
    public event Action<ScenarioEventState>? StateChanged;
    internal ScenarioEventController(EventScenario scenario, BodyStateController bodies, StarSystem system,
        SimClock clock, SimulationModeController vessels, string initialSystem)
    {
        Scenario = scenario; _bodies = bodies; _system = system; _clock = clock; _vessels = vessels; _initialSystem = initialSystem;
        _states = []; _latched = []; States = [];
        _initialBodies = StarSystem.LoadFromJson(initialSystem).Bodies.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        Extend(scenario);
    }
    /// <summary>Adopts a definition whose leading events are the ones already here.</summary>
    private void Extend(EventScenario scenario)
    {
        int from = _states.Length; Scenario = scenario;
        for (int i = from; i < scenario.Definitions.Length; i++)
            foreach (var effect in scenario.Definitions[i].Effects.Concat(scenario.Definitions[i].Effects.SelectMany(EventScenario.Resolution)))
            {
                string type = EventScenario.Text(effect, "type");
                if (type is "spawnIntruder" or "formMoon") _bodyOutputOwners.Add(EventScenario.Text(effect, "name"), i);
                if (type == "disrupt")
                {
                    var fragments = effect.GetProperty("fragments");
                    var names = fragments.ValueKind == JsonValueKind.Array
                        ? fragments.EnumerateArray().Select(f => EventScenario.Text(f, "name"))
                        : Enumerable.Range(0, fragments.GetInt32()).Select(n => $"{scenario.EventIds[i]}-fragment-{n}");
                    foreach (string name in names) _bodyOutputOwners.Add(name, i);
                }
            }
        _states = [.. _states, .. scenario.EventIds.Skip(from).Select(id => new ScenarioEventState(id, ScenarioEventPhase.Armed, null, null, null, null))];
        States = Array.AsReadOnly(_states);
        _latched = [.. _latched, .. scenario.Definitions.Skip(from).Select(d => new long?[d.Triggers.Length])];
        _predicted.Clear(); _segments.Clear(); _lookedAhead = false;
    }
    internal void Append(EventScenario more)
    {
        if (_settling) throw new InvalidOperationException("event-install-conflict: events are being settled.");
        // Judged against the world as it was first installed, exactly as loading a save does.
        Extend(EventScenario.LoadFromJson(EventScenario.Merge(Scenario, more), StarSystem.LoadFromJson(_initialSystem)));
    }

    /// <summary>Raises a named flag for <c>onFlag</c> triggers and <c>unlessFlag</c>. This is how game rules
    /// talk to authored events. Raising it again does nothing; flags are saved and never lowered.</summary>
    public void SetFlag(string flag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(flag);
        _flags.Add(flag);
    }
    public bool HasFlag(string flag) => _flags.Contains(flag);

    internal void RecordImpact(CelestialBody body, SimTime tick, string? impactor = null)
    {
        for (int i = 0; i < _states.Length; i++)
            if (_states[i].Phase == ScenarioEventPhase.Armed)
                for (int t = 0; t < _latched[i].Length; t++)
                {
                    var trigger = Scenario.Definitions[i].Triggers[t];
                    if (EventScenario.Text(trigger, "type") == "onImpact" && EventScenario.Text(trigger, "target") == body.Name
                        && EventScenario.Text(trigger, "impactor") is var by && (by.Length == 0 || by == impactor))
                        _latched[i][t] ??= tick.Ticks;
                }
    }
    internal bool OwnsWindow(NBodyWindow window) => _windowOwners.ContainsValue(window.Id);
    internal void WindowBoundary(NBodyWindow window, BodyImpactEventArgs? impact)
    {
        if (impact is { } hit) { RecordImpact(hit.BodyA, _clock.Now); RecordImpact(hit.BodyB, _clock.Now); }
        var owner = _windowOwners.FirstOrDefault(p => p.Value == window.Id);
        if (owner.Key is null) return;
        int index = Array.FindIndex(_states, s => s.Id == owner.Key);
        if (_states[index].Phase != ScenarioEventPhase.Running) return;
        _bodies.DeferScenarioNotifications();
        try
        {
            var effects = Scenario.Definitions[index].Effects;
            var opener = effects.First(IsOpener);
            var resolution = effects.Where(f => !IsOpener(f)).Concat(EventScenario.Resolution(opener)).ToArray();
            ApplyBodyEffects(index, resolution, window, impact);
            _windowOwners.Remove(owner.Key);
            SetState(index, ScenarioEventPhase.Resolved, detail: _outcomeDetail);
        }
        catch (Exception ex) when (IsRefusal(ex)) { SetState(index, ScenarioEventPhase.Failed, "event-resolution-refused", ex.Message); }
        _bodies.FlushScenarioNotifications();
        // Failure leaves the window/contact available to explicit game policy;
        // no half-applied transaction and no automatic per-tick retry.
    }
    /// <summary>Ends an event's window that cannot go on and that nobody has resolved: an authored event may fail,
    /// but it may not stop the clock. Its bodies keep the paths they are on; where the hierarchy cannot hold those,
    /// they go back to the orbits they had before.</summary>
    /// <returns>False when the window is not an event's, or neither way is possible.</returns>
    internal bool Abandon(NBodyWindow window, string why)
    {
        var owner = _windowOwners.FirstOrDefault(p => p.Value == window.Id);
        if (owner.Key is null || window.IsResolved) return false;
        window.DiscardPrepared();
        _bodies.DeferScenarioNotifications();
        try
        {
            try { _bodies.ResolveWindow(window); }
            catch (Exception ex) when (IsRefusal(ex))
            {
                var before = _bodies.BeginTransaction();
                foreach (var body in window.Bodies) before.SetState(body, OrbitalMechanics.ToStateVectors(body.Orbit!.Value, _clock.CurrentSeconds));
                try { _bodies.ResolveWindow(window, before); } catch (Exception last) when (IsRefusal(last)) { return false; }
            }
            _windowOwners.Remove(owner.Key);
            int index = Array.FindIndex(_states, s => s.Id == owner.Key);
            if (_states[index].Phase == ScenarioEventPhase.Running) SetState(index, ScenarioEventPhase.Failed, "event-window-abandoned", why);
            return true;
        }
        finally { _bodies.FlushScenarioNotifications(); }
    }
    internal void Settle()
    {
        if (_settling) return;
        _settling = true;
        LatchPredictions();
        _bodies.DeferScenarioNotifications();
        try
        {
            for (int pass = 0; pass <= _states.Length; pass++)
            {
                bool changed = false;
                for (int i = 0; i < _states.Length; i++)
                {
                    if (_states[i].Phase != ScenarioEventPhase.Armed) continue;
                    if (MissingOriginalBody(i))
                    { SetState(i, ScenarioEventPhase.Skipped, "event-target-unavailable", "A referenced body or prerequisite outcome is unavailable."); changed = true; continue; }
                    for (int t = 0; t < _latched[i].Length; t++)
                        if (_latched[i][t] is null && TriggerNow(i, t)) _latched[i][t] = _clock.TickCount;
                    if (_latched[i].Any(t => t is null))
                    {
                        if (Scenario.Definitions[i].ExpiresWith is { Length: > 0 } closing && _states.First(s => s.Id == closing).FinishedTick is not null)
                        { SetState(i, ScenarioEventPhase.Skipped, "event-expired", $"'{closing}' is over."); changed = true; }
                        continue;
                    }
                    if (Scenario.Definitions[i].UnlessFlag is { Length: > 0 } unless && _flags.Contains(unless))
                    { SetState(i, ScenarioEventPhase.Skipped, "event-flag-suppressed", $"Flag '{unless}' was raised."); changed = true; continue; }
                    if (_bodies.NBodyWindows.Count != 0) continue;
                    changed = true;
                    try
                    {
                        _states[i] = _states[i] with { StartedTick = _clock.Now };
                        Start(i);
                    }
                    catch (KeyNotFoundException ex) { SetState(i, ScenarioEventPhase.Skipped, "event-target-unavailable", ex.Message); }
                    catch (Exception ex) when (IsRefusal(ex)) { SetState(i, ScenarioEventPhase.Failed, "event-effect-refused", ex.Message); }
                }
                if (!changed) break;
            }
        }
        finally { _settling = false; }
        var pending = _notifications.ToArray(); _notifications.Clear(); if (pending.Length > 0) _lookedAhead = false;
        _bodies.FlushScenarioNotifications();
        foreach (var state in pending) StateChanged?.Invoke(state);
    }
    /// <summary>What each event cannot do without. Asked of every waiting event on every tick, so it is read out of the JSON once.</summary>
    private sealed record Reading(string[] Bodies, int[] Events, Trigger[] Triggers);
    /// <param name="Previous">Index of the event this one follows, or -1.</param>
    /// <param name="Seconds">The date, or the delay.</param>
    private readonly record struct Trigger(string Type, int Previous, double Seconds, string Flag);
    private EventScenario? _readFrom; private Reading[] _readings = [];
    private Reading Needs(int i)
    {
        if (!ReferenceEquals(_readFrom, Scenario)) { _readings = Scenario.Definitions.Select(Read).ToArray(); _readFrom = Scenario; }
        return _readings[i];
    }
    private Reading Read(EventScenario.Definition definition)
    {
        var nodes = definition.Triggers.Concat(definition.Effects).ToArray();
        var named = nodes.SelectMany(n => new[] { "target", "parent", "bodyA", "bodyB" }.Select(key => EventScenario.Text(n, key)));
        var listed = nodes.SelectMany(n => n.TryGetProperty("bodies", out var names) ? names.EnumerateArray().Select(name => name.GetString()!).ToArray() : []);
        var triggers = definition.Triggers.Select(t =>
        {
            string type = EventScenario.Text(t, "type"); bool after = type == "afterEvent";
            return new Trigger(type, after ? Array.FindIndex(_states, s => s.Id == EventScenario.Text(t, "eventId")) : -1, EventScenario.Number(t, after ? "delaySeconds" : "seconds"), EventScenario.Text(t, "flag"));
        }).ToArray();
        return new(named.Concat(listed).Where(name => name.Length > 0).Distinct().ToArray(), triggers.Where(t => t.Previous >= 0).Select(t => t.Previous).ToArray(), triggers);
    }
    private bool MissingOriginalBody(int i)
    {
        var needs = Needs(i);
        foreach (string name in needs.Bodies) if (Unavailable(name)) return true;
        foreach (int prerequisite in needs.Events) if (_states[prerequisite].Phase is ScenarioEventPhase.Skipped or ScenarioEventPhase.Failed) return true;
        return false;
    }
    private bool Unavailable(string name) => BodyOrNull(name) is null &&
        (_initialBodies.Contains(name) || _bodyOutputOwners.TryGetValue(name, out int owner) &&
         _states[owner].Phase is ScenarioEventPhase.Resolved or ScenarioEventPhase.Skipped or ScenarioEventPhase.Failed);
    private bool TriggerNow(int i, int t)
    {
        var read = Needs(i).Triggers[t]; string type = read.Type;
        if (type == "onFlag") return _flags.Contains(read.Flag);
        if (type == "atTime") return _clock.TickCount >= ToTick(read.Seconds);
        if (type == "afterEvent")
        {
            var previous = _states[read.Previous];
            return previous.Phase == ScenarioEventPhase.Resolved && _clock.TickCount >= checked(previous.FinishedTick!.Value.Ticks + DelayTicks(read.Seconds));
        }
        var trigger = Scenario.Definitions[i].Triggers[t];
        if (type == "onProximity")
        {
            var a = BodyOrNull(EventScenario.Text(trigger, "bodyA")); var b = BodyOrNull(EventScenario.Text(trigger, "bodyB"));
            return a is not null && b is not null && (a.AbsolutePosition(_clock.CurrentSeconds) - b.AbsolutePosition(_clock.CurrentSeconds)).Length <= EventScenario.Number(trigger, "distanceMeters");
        }
        if (type == "onVesselProximity")
        {
            var target = BodyOrNull(EventScenario.Text(trigger, "target"));
            return target is not null && _vessels.Vessels.Any(v => (v.AbsolutePosition(_clock.CurrentSeconds) - target.AbsolutePosition(_clock.CurrentSeconds)).Length <= EventScenario.Number(trigger, "distanceMeters"));
        }
        return false;
    }
    private CelestialBody? BodyOrNull(string name) { foreach (var b in _system.Bodies) if (b.Name == name) return b; return null; }
    private long ToTick(double seconds) => checked((long)Math.Ceiling((seconds - _clock.EpochSeconds) / _clock.FixedDeltaTime));
    private long DelayTicks(double seconds) => checked((long)Math.Ceiling(seconds / _clock.FixedDeltaTime));
    private void SetState(int i, ScenarioEventPhase phase, string? rule = null, string? detail = null)
    {
        _states[i] = new(_states[i].Id, phase, _states[i].StartedTick ?? _clock.Now,
            phase == ScenarioEventPhase.Running ? null : _clock.Now, rule, detail);
        _notifications.Add(_states[i]);
    }
    private static bool IsRefusal(Exception ex) => ex is ArgumentException or InvalidOperationException or InvalidDataException or OverflowException or JsonException;
    private static bool IsOpener(JsonElement e) => EventScenario.Text(e, "type") == "promoteNBody" || EventScenario.Text(e, "type") == "spawnIntruder" && EventScenario.Text(e, "mode") == "nbody";

    internal sealed record Snapshot(string Definition, string InitialSystem, ScenarioEventState[] States,
        long?[][] Latched, Dictionary<string, int> Fields, Dictionary<string, int> Windows,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string[]? Flags = null);
    internal Snapshot Capture() => new(Scenario.DefinitionJson, _initialSystem, (ScenarioEventState[])_states.Clone(),
        _latched.Select(a => (long?[])a.Clone()).ToArray(), new(_fieldOutputs), new(_windowOwners), _flags.Count == 0 ? null : [.. _flags]);
    internal static ScenarioEventController Restore(Snapshot s, BodyStateController bodies, StarSystem system, SimClock clock, SimulationModeController vessels)
    {
        try
        {
            var scenario = EventScenario.LoadFromJson(s.Definition, StarSystem.LoadFromJson(s.InitialSystem));
            var result = new ScenarioEventController(scenario, bodies, system, clock, vessels, s.InitialSystem);
            if (s.States.Length != result._states.Length || s.Latched.Length != result._latched.Length) throw new InvalidDataException("event-invalid-save: population mismatch.");
            for (int i = 0; i < s.States.Length; i++)
            {
                var state = s.States[i];
                if (state.Id != scenario.EventIds[i] || !Enum.IsDefined(state.Phase) || s.Latched[i].Length != result._latched[i].Length ||
                    s.Latched[i].Any(t => t is < 0 || t > clock.TickCount) || state.StartedTick?.Ticks > clock.TickCount || state.FinishedTick?.Ticks > clock.TickCount)
                    throw new InvalidDataException("event-invalid-save: invalid identity or timeline.");
                bool terminal = state.Phase is ScenarioEventPhase.Resolved or ScenarioEventPhase.Skipped or ScenarioEventPhase.Failed;
                if (state.StartedTick?.Ticks < 0 || state.FinishedTick?.Ticks < 0 ||
                    terminal != (state.FinishedTick is not null) ||
                    state.Phase != ScenarioEventPhase.Armed && state.StartedTick is null ||
                    state.FinishedTick is { } finished && state.StartedTick is { } started && finished.Ticks < started.Ticks ||
                    state.Phase is ScenarioEventPhase.Running or ScenarioEventPhase.Resolved && s.Latched[i].Any(t => t is null || t > state.StartedTick!.Value.Ticks))
                    throw new InvalidDataException("event-invalid-save: inconsistent lifecycle.");
                result._states[i] = state; result._latched[i] = (long?[])s.Latched[i].Clone();
            }
            foreach (string flag in s.Flags ?? []) result.SetFlag(flag);
            var fieldNames = scenario.Definitions.SelectMany(d => d.Effects.Concat(d.Effects.SelectMany(EventScenario.Resolution)))
                .Where(e => EventScenario.Text(e, "type") == "spawnDebris").Select(e => EventScenario.Text(e, "name")).ToHashSet(StringComparer.Ordinal);
            if (s.Fields.Keys.Any(name => !fieldNames.Contains(name)) || s.Windows.Values.Distinct().Count() != s.Windows.Count || s.Windows.Count > 1)
                throw new InvalidDataException("event-invalid-save: forged output bindings.");
            var expectedFields = scenario.Definitions.Where((d, i) => s.States[i].Phase == ScenarioEventPhase.Resolved)
                .SelectMany(d => d.Effects.Concat(d.Effects.SelectMany(EventScenario.Resolution)))
                .Where(e => EventScenario.Text(e, "type") == "spawnDebris").Select(e => EventScenario.Text(e, "name")).ToHashSet(StringComparer.Ordinal);
            if (!expectedFields.SetEquals(s.Fields.Keys) || s.Fields.Values.Distinct().Count() != s.Fields.Count)
                throw new InvalidDataException("event-invalid-save: missing or duplicated field output binding.");
            foreach (var p in s.Fields) { if (p.Value < 0 || p.Value >= bodies.NextDebrisFieldIdInternal) throw new InvalidDataException("event-invalid-save: invalid field binding."); result._fieldOutputs.Add(p.Key, p.Value); }
            foreach (var p in s.Windows)
            {
                if (!bodies.NBodyWindows.Any(w => w.Id == p.Value) || !s.States.Any(state => state.Id == p.Key && state.Phase is ScenarioEventPhase.Running or ScenarioEventPhase.Failed)) throw new InvalidDataException("event-invalid-save: invalid window ownership.");
                result._windowOwners.Add(p.Key, p.Value);
            }
            if (s.States.Any(state => state.Phase == ScenarioEventPhase.Running && !s.Windows.ContainsKey(state.Id))) throw new InvalidDataException("event-invalid-save: running event lacks a window.");
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NullReferenceException or KeyNotFoundException)
        { throw new InvalidDataException("event-invalid-save: " + ex.Message, ex); }
    }
}
