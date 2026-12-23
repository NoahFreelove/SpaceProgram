using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Engine.Core;

namespace Engine.Sim;

/// <summary>One promoted body's authoritative root-frame state at a tick.</summary>
public readonly record struct NBodyBodyState(CelestialBody Body, OrbitalState RootFrameState);

/// <summary>Finite-radius contact, reported at the first enclosing simulation
/// tick. Positions are held at contact until game-owned resolution; the
/// engine does not choose which bodies or vessels survive.</summary>
public readonly record struct BodyImpactEventArgs(
    NBodyWindow Window, CelestialBody BodyA, CelestialBody BodyB,
    SimTime Tick, OrbitalState StateA, OrbitalState StateB,
    double RelativeSpeedMetersPerSecond);

/// <summary>A read-only handle owned by BodyStateController. Advancing,
/// resolving, membership changes, and restoration are engine operations.</summary>
public sealed class NBodyWindow
{
    private readonly SimClock _clock;
    private readonly CelestialBody[] _bodies;
    private readonly NBodyBodyState[] _states;
    private readonly ReadOnlyCollection<NBodyBodyState> _view;
    private readonly Dictionary<CelestialBody, int> _indices = [];
    private readonly NBodyForceModel _forces;
    private readonly Action<NBodyWindow> _settled;
    private AdaptiveNBodySolver _solver;
    private AdaptiveNBodySolver? _prepared;
    private double[]? _preparedRoot;
    private double[]? _preparedHill;
    private NBodyGravityFrame[]? _gravityFrames;
    private readonly Dictionary<(CelestialBody, bool), NBodyGravityContext> _gravityContexts = [];
    private double[] _rootState;
    internal bool ContactReported { get; set; }

    /// <summary>Persistent identity, never reused by its controller.</summary>
    public int Id { get; }
    /// <summary>The exact promotion tick.</summary>
    public SimTime StartTick { get; }
    /// <summary>The last committed simulation tick.</summary>
    public SimTime CurrentTick { get; private set; }
    /// <summary>True after an atomic resolution returns participants to rails.</summary>
    public bool IsResolved { get; private set; }
    /// <summary>Immutable tolerances and maximum lifetime.</summary>
    public NBodyWindowOptions Options { get; }
    /// <summary>Current states in stable hierarchy order.</summary>
    public IReadOnlyList<NBodyBodyState> States => _view;
    internal long DeadlineTick { get; }
    internal long? ContactTick => _solver.ContactTick;
    internal IReadOnlyList<CelestialBody> Bodies => _bodies;
    internal long SuggestedWarp => Math.Clamp(_solver.SuggestedStepTicks * 16, 1, 1000000);

    internal NBodyWindow(int id, StarSystem system, SimClock clock,
        CelestialBody[] bodies, NBodyWindowOptions options, Action<NBodyWindow> settled,
        long? startTick = null, AdaptiveNBodySolver.Checkpoint? restored = null, (CelestialBody Body, OrbitalState State)? sent = null)
    {
        Id = id; _clock = clock; _bodies = (CelestialBody[])bodies.Clone();
        StartTick = new SimTime(startTick ?? clock.TickCount);
        CurrentTick = clock.Now; Options = options; _settled = settled;
        DeadlineTick = checked(StartTick.Ticks + (long)Math.Floor(options.MaxWindowSimSeconds / clock.FixedDeltaTime));
        _states = new NBodyBodyState[bodies.Length]; _view = Array.AsReadOnly(_states);
        _forces = new NBodyForceModel(system, bodies);
        double[] mu = new double[bodies.Length], radii = new double[bodies.Length];
        _rootState = new double[bodies.Length * 6];
        for (int i = 0; i < bodies.Length; i++)
        {
            _indices.Add(bodies[i], i);
            mu[i] = bodies[i].GravitationalParameter; radii[i] = bodies[i].Radius;
            OrbitalState state = bodies[i].AbsoluteState(clock.CurrentSeconds);
            // A moon goes with the world it goes round.
            for (CelestialBody? up = bodies[i]; sent is { } launch && up is not null; up = up.Parent)
                if (ReferenceEquals(up, launch.Body)) state = new(state.Position, ReferenceEquals(up, bodies[i]) ? launch.State.Velocity : state.Velocity + launch.State.Velocity - up.AbsoluteState(clock.CurrentSeconds).Velocity);
            AdaptiveNBodySolver.Write(_rootState, i * 6, state.Position);
            AdaptiveNBodySolver.Write(_rootState, i * 6 + 3, state.Velocity);
        }
        _solver = restored is null
            ? new AdaptiveNBodySolver(mu, radii, _rootState, clock.FixedDeltaTime,
                clock.EpochSeconds, StartTick.Ticks, options, _forces.AddExternalGravity, _forces.CheckExternalContacts)
            : AdaptiveNBodySolver.Restore(restored, clock.FixedDeltaTime, clock.EpochSeconds,
                StartTick.Ticks, options, _forces.AddExternalGravity, _forces.CheckExternalContacts);
        if (restored is not null)
        {
            if (restored.Mu.Length != bodies.Length || _solver.RequestedTick != clock.TickCount)
                throw new ArgumentException("nbody-invalid-save: window population/tick differs from the world.");
            for (int i = 0; i < bodies.Length; i++)
                if (mu[i] != restored.Mu[i] || radii[i] != restored.Radii[i])
                    throw new ArgumentException("nbody-invalid-save: window mass/radius differs from the body.");
        }
        PublishStates();
        if (restored is null) _forces.ValidateContactScope(clock.CurrentSeconds, _rootState, options.AbsolutePositionToleranceMeters);
    }

    internal bool Contains(CelestialBody body) => _indices.ContainsKey(body);
    internal double HillRadius(CelestialBody body) => _forces.HillRadius(body, _clock.CurrentSeconds, _rootState);

    internal void Attach()
    {
        foreach (CelestialBody body in _bodies) body.SetWindowInternal(this);
        RefreshHillRadii();
    }

    internal void RefreshHillRadii()
    {
        foreach (CelestialBody body in _bodies) body.SetSoiRadiusInternal(HillRadius(body));
    }

    internal OrbitalState RootState(CelestialBody body, double time)
    {
        if (!_indices.TryGetValue(body, out int index)) throw new ArgumentException("Body is not in this window.");
        if (time == _clock.ToSeconds(CurrentTick)) return _states[index].RootFrameState;
        if (time < _clock.ToSeconds(StartTick)) return RailsState(body, time);
        double tick = (time - _clock.EpochSeconds) / _clock.FixedDeltaTime;
        // Far from the epoch, the deadline's own time converts back to a hair past the deadline.
        if (tick > DeadlineTick && tick < DeadlineTick + 1e-3) tick = DeadlineTick;
        if (!double.IsFinite(tick) || tick > DeadlineTick)
            throw new ArgumentOutOfRangeException(nameof(time), "Query exceeds the bounded window lifetime.");
        // Predictions own their scratch solver, including fractional-stage
        // requests. They never alter the authoritative continuation.
        double[] state = _solver.SampleRootState(tick);
        return ReadState(state, index);
    }

    private static OrbitalState RailsState(CelestialBody body, double time)
    {
        if (body.Parent is null) return new OrbitalState(Vec3d.Zero, Vec3d.Zero);
        OrbitalState parent = RailsState(body.Parent, time);
        OrbitalState local = OrbitalMechanics.ToStateVectors(body.Orbit!.Value, time);
        return new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    internal long Prepare(long targetTick)
    {
        if (IsResolved) throw new InvalidOperationException("This n-body window is resolved.");
        if (ContactReported && ContactTick <= CurrentTick.Ticks)
            throw new InvalidOperationException("nbody-unresolved-contact: resolve the reported impact before advancing.");
        var candidate = _solver.Clone();
        candidate.AdvanceTo(Math.Min(targetTick, DeadlineTick));
        double[] root = candidate.RootStateAt(candidate.RequestedTick);
        foreach (double value in root)
            if (!double.IsFinite(value)) throw new InvalidOperationException("nbody-nonfinite-state: root-frame conversion overflowed.");
        var hill = new double[_bodies.Length];
        double time = _clock.ToSeconds(new SimTime(candidate.RequestedTick));
        for (int i = 0; i < _bodies.Length; i++) hill[i] = _forces.HillRadius(_bodies[i], time, root);
        _preparedRoot = root; _preparedHill = hill;
        _prepared = candidate;
        return candidate.RequestedTick;
    }

    internal void CommitPrepared()
    {
        if (_prepared is null || _prepared.RequestedTick != _clock.TickCount)
            throw new InvalidOperationException("nbody-tick-mismatch: bodies and vessels must commit together.");
        _solver = _prepared; _prepared = null; CurrentTick = _clock.Now;
        _rootState = _preparedRoot!;
        for (int i = 0; i < _bodies.Length; i++)
        {
            _states[i] = new NBodyBodyState(_bodies[i], ReadState(_rootState, i));
            _bodies[i].SetSoiRadiusInternal(_preparedHill![i]);
        }
        _preparedRoot = _preparedHill = null;
    }

    internal void PrepareGravityFrames(long startTick)
    {
        _gravityContexts.Clear();
        _gravityFrames = new NBodyGravityFrame[3];
        for (int i = 0; i < 3; i++)
        {
            double tick = startTick + i * .5;
            double[] root = _solver.SampleRootState(tick);
            double time = _clock.EpochSeconds + tick * _clock.FixedDeltaTime;
            _gravityFrames[i] = _forces.CaptureGravity(time, root);
        }
    }

    internal NBodyGravityContext GravityFor(CelestialBody parent, bool rootCoordinates)
    {
        var key = (parent, rootCoordinates);
        if (!_gravityContexts.TryGetValue(key, out var context))
            _gravityContexts.Add(key, context = new NBodyGravityContext(_gravityFrames!, _forces.IndexOf(parent), rootCoordinates));
        return context;
    }

    internal void DiscardPrepared()
    {
        _prepared = null; _preparedRoot = _preparedHill = null;
        _gravityFrames = null; _gravityContexts.Clear();
    }
    /// <summary>A copy of the way ahead, to be run on by somebody who wants to know what comes.</summary>
    internal AdaptiveNBodySolver Ahead() => _solver.Clone();
    internal void DispatchBoundary() => _settled(this);

    internal BodyImpactEventArgs? PendingImpact()
    {
        if (ContactReported || _solver.FirstContact is not { } hit || _solver.ContactTick > CurrentTick.Ticks)
            return null;
        var a = _states[hit.First]; var b = _states[hit.Second];
        return new BodyImpactEventArgs(this, a.Body, b.Body, CurrentTick,
            a.RootFrameState, b.RootFrameState,
            (a.RootFrameState.Velocity - b.RootFrameState.Velocity).Length);
    }

    internal void MarkResolved()
    {
        foreach (CelestialBody body in _bodies) body.SetWindowInternal(null);
        IsResolved = true; DiscardPrepared();
    }

    internal AdaptiveNBodySolver.Checkpoint CaptureSolver() => _solver.Capture();
    private void PublishStates()
    {
        _rootState = _solver.RootStateAt(CurrentTick.Ticks);
        for (int i = 0; i < _bodies.Length; i++) _states[i] = new NBodyBodyState(_bodies[i], ReadState(_rootState, i));
    }
    private static OrbitalState ReadState(double[] values, int index) =>
        new(AdaptiveNBodySolver.Read(values, index * 6), AdaptiveNBodySolver.Read(values, index * 6 + 3));
}
