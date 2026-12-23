using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Engine.Core;

namespace Engine.Sim;

public sealed partial class BodyStateController
{
    private readonly List<NBodyWindow> _nBodyWindows = [];
    private IReadOnlyList<NBodyWindow>? _nBodyView;
    private int _nextNBodyWindowId;
    private NBodyWindow? _resolvingWindow;
    internal int NextNBodyWindowId => _nextNBodyWindowId;
    internal sealed record WindowSnapshot(int Id, string[] Bodies, long StartTick,
        NBodyWindowOptions Options, bool ContactReported, AdaptiveNBodySolver.Checkpoint Solver);
    internal WindowSnapshot? CaptureWindow()
    {
        if (_nBodyWindows.Count == 0) return null;
        NBodyWindow window = _nBodyWindows[0];
        return new WindowSnapshot(window.Id, window.Bodies.Select(body => body.Name).ToArray(),
            window.StartTick.Ticks, window.Options, window.ContactReported, window.CaptureSolver());
    }

    internal void RestoreWindow(WindowSnapshot? saved, int nextId)
    {
        if (nextId < 0) throw new InvalidDataException("nbody-invalid-save: negative window identity counter.");
        if (saved is null) { _nextNBodyWindowId = nextId; return; }
        if (saved.Id < 0 || saved.Id >= nextId || saved.StartTick < 0 || saved.StartTick > _clock.TickCount ||
            saved.Bodies is null || saved.Bodies.Length is < 1 or > MaxNBodyBodies ||
            saved.Options is null || saved.Solver is null)
            throw new InvalidDataException("nbody-invalid-save: invalid window identity, membership, or timeline.");
        try
        {
            saved.Options.Validate(_clock.FixedDeltaTime);
            var bodies = new CelestialBody[saved.Bodies.Length];
            var seen = new HashSet<CelestialBody>();
            for (int i = 0; i < bodies.Length; i++)
            {
                bodies[i] = _system[saved.Bodies[i]];
                if (ReferenceEquals(bodies[i], _system.Root) || !seen.Add(bodies[i]))
                    throw new ArgumentException("Window contains the root or a duplicate body.");
            }
            var window = new NBodyWindow(saved.Id, _system, _clock, bodies, saved.Options,
                OnWindowBoundary, saved.StartTick, saved.Solver) { ContactReported = saved.ContactReported };
            if (window.DeadlineTick < _clock.TickCount ||
                (saved.ContactReported && (window.ContactTick is not { } contactTick || contactTick > _clock.TickCount)))
                throw new ArgumentException("Window has an invalid deadline or reported contact.");
            foreach (CelestialBody body in bodies) _ = window.HillRadius(body);
            _nBodyWindows.Add(window); window.Attach(); _nextNBodyWindowId = nextId;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException)
        { throw new InvalidDataException($"nbody-invalid-save: {ex.Message}", ex); }
    }

    /// <summary>Active windows; the first implementation permits one.</summary>
    public IReadOnlyList<NBodyWindow> NBodyWindows => _nBodyView ??= _nBodyWindows.AsReadOnly();
    /// <summary>Maximum massive-body population of a bounded window.</summary>
    public const int MaxNBodyBodies = 32;
    /// <summary>Reports contact after bodies, vessels, and the clock settle.
    /// The caller supplies a resolution transaction; no destruction policy
    /// is inferred. An unresolved contact prevents further advancement.</summary>
    public event Action<BodyImpactEventArgs>? BodyImpact;

    /// <summary>Promotes a nonempty set of non-root bodies to deterministic
    /// root-frame integration. Refuses foreign/duplicate members, more than
    /// 32 participants, or a second active window. The root remains the
    /// fixed origin and a rails attractor.</summary>
    public NBodyWindow PromoteToNBody(IReadOnlyList<CelestialBody> bodies, NBodyWindowOptions options) => PromoteToNBody(bodies, options, null);

    /// <param name="sent">A body that starts from here with another motion than it had, in the frame of the root. What goes round it goes with it.</param>
    internal NBodyWindow PromoteToNBody(IReadOnlyList<CelestialBody> bodies, NBodyWindowOptions options, (CelestialBody Body, OrbitalState State)? sent)
    {
        ArgumentNullException.ThrowIfNull(bodies); ArgumentNullException.ThrowIfNull(options);
        RefusePairs();
        if (_nBodyWindows.Count != 0) throw new InvalidOperationException("nbody-nested-window: only one active window is supported.");
        if (bodies.Count is < 1 or > MaxNBodyBodies)
            throw new ArgumentException("nbody-set-too-large: a window needs 1..32 bodies.", nameof(bodies));
        options.Validate(_clock.FixedDeltaTime);
        double ticks = options.MaxWindowSimSeconds / _clock.FixedDeltaTime;
        if (!double.IsFinite(ticks) || ticks >= long.MaxValue - _clock.TickCount)
            throw new ArgumentOutOfRangeException(nameof(options), "nbody-window-too-long: lifetime exceeds the integer timeline.");
        var selected = new HashSet<CelestialBody>();
        foreach (CelestialBody body in bodies)
        {
            RequireMember(body);
            if (ReferenceEquals(body, _system.Root))
                throw new ArgumentException("nbody-root-participant: the fixed root remains an external attractor.", nameof(bodies));
            if (!selected.Add(body)) throw new ArgumentException("nbody-duplicate-body: participants must be distinct.", nameof(bodies));
        }
        var ordered = new List<CelestialBody>();
        Visit(_system.Root);
        int nextId = checked(_nextNBodyWindowId + 1);
        var window = new NBodyWindow(_nextNBodyWindowId, _system, _clock, ordered.ToArray(), options, OnWindowBoundary, sent: sent);
        Vec3d push = sent is { } launch ? launch.State.Velocity - launch.Body.AbsoluteState(_clock.CurrentSeconds).Velocity : Vec3d.Zero;
        var radii = new Dictionary<CelestialBody, double>();
        foreach (CelestialBody body in ordered) radii.Add(body, window.HillRadius(body));
        var handoffs = new List<SimulationModeController.WindowHandoff>();
        foreach (Vessel vessel in _vessels.Vessels)
        {
            if (vessel.Mode == VesselMode.Landed) continue;
            OrbitalState local = vessel.ParentRelativeState(_clock.CurrentSeconds);
            Vec3d root = vessel.Parent.AbsolutePosition(_clock.CurrentSeconds) + local.Position;
            CelestialBody parent = ResolveWindowParent(vessel.Parent, root, radii);
            handoffs.Add(_vessels.PlanWindowHandoff(vessel, parent, Frame(parent), boost: Sent(vessel.Parent) ? push : Vec3d.Zero) with { Rails = null });
        }
        var debrisEntries = _vessels.PlanWindowDebris(window);
        // All refusals above precede publication or mode changes.
        _nBodyWindows.Add(window); window.Attach(); _nextNBodyWindowId = nextId;
        foreach (var handoff in handoffs) _vessels.ApplyWindowHandoff(handoff);
        _vessels.ApplyWindowDebris(debrisEntries);
        Generation++;
        _vessels.RepredictForBodyChange(ordered[0]);
        return window;

        bool Sent(CelestialBody? body) { for (; body is not null; body = body.Parent) if (ReferenceEquals(body, sent?.Body)) return true; return false; }
        OrbitalState Frame(CelestialBody body) { OrbitalState at = body.AbsoluteState(_clock.CurrentSeconds); return Sent(body) ? new(at.Position, at.Velocity + push) : at; }
        void Visit(CelestialBody body)
        {
            if (selected.Contains(body)) ordered.Add(body);
            foreach (CelestialBody child in body.Children) Visit(child);
        }
    }

    /// <summary>A window that is only thought of: place and motion of <paramref name="body"/> as seen from <paramref name="at"/> later on.</summary>
    internal Func<OrbitalState, double, OrbitalState> Rehearse(IReadOnlyList<CelestialBody> bodies, NBodyWindowOptions options, CelestialBody body, CelestialBody at) => (sent, time) =>
    {
        var window = new NBodyWindow(-1, _system, _clock, [.. _system.Bodies.Where(bodies.Contains)], options, _ => { }, sent: (body, sent));
        OrbitalState one = window.RootState(body, time), two = window.RootState(at, time); return new(one.Position - two.Position, one.Velocity - two.Velocity);
    };

    private CelestialBody ResolveWindowParent(CelestialBody initial, Vec3d position,
        Dictionary<CelestialBody, double> radii)
    {
        CelestialBody parent = initial;
        for (int hop = 0; hop < 16; hop++)
        {
            double radius = radii.TryGetValue(parent, out double hill) ? hill : parent.SoiRadius;
            if (parent.Parent is { } ancestor && (position - parent.AbsolutePosition(_clock.CurrentSeconds)).Length > radius)
            { parent = ancestor; continue; }
            CelestialBody? childParent = null;
            foreach (CelestialBody child in parent.Children)
            {
                double childRadius = radii.TryGetValue(child, out double childHill) ? childHill : child.SoiRadius;
                if ((position - child.AbsolutePosition(_clock.CurrentSeconds)).Length < childRadius)
                { childParent = child; break; }
            }
            if (childParent is null) return parent;
            parent = childParent;
        }
        throw new InvalidOperationException("nbody-hierarchy-cycle: Hill membership did not settle.");
    }

    /// <summary>Returns a window to rails without structural changes. A
    /// hierarchy that cannot represent the resulting states is refused
    /// atomically; the window remains available for a game-owned outcome.</summary>
    public void ResolveWindow(NBodyWindow window) => ResolveWindow(window, BeginTransaction());

    /// <summary>Applies a validated game-owned outcome and demotion as one
    /// transaction. Refusal leaves the world and active window unchanged.</summary>
    public void ResolveWindow(NBodyWindow window, BodyTransaction resolution)
    {
        ArgumentNullException.ThrowIfNull(window); ArgumentNullException.ThrowIfNull(resolution);
        if (_nBodyWindows.Count != 1 || !ReferenceEquals(_nBodyWindows[0], window) || window.IsResolved)
            throw new ArgumentException("Window is not active on this controller.", nameof(window));
        if (!resolution.IsOwnedBy(this)) throw new ArgumentException("Resolution belongs to another controller.", nameof(resolution));
        if (resolution.IsConsumed) throw new InvalidOperationException("Resolution has already been attempted.");
        foreach (NBodyBodyState state in window.States)
        {
            if (resolution.Removals.Contains(state.Body) || resolution.States.Any(s => ReferenceEquals(s.Body, state.Body))) continue;
            resolution.SetState(state.Body, state.Body.ParentRelativeState(_clock.CurrentSeconds));
        }
        _resolvingWindow = window;
        try { Commit(resolution); }
        finally { _resolvingWindow = null; }
    }

    /// <summary>A change of mass would have to move the point that a pair goes round, and everything below it with it. Nothing does that yet.</summary>
    private void RefusePairs()
    {
        if (_system.HasPairs)
            throw new InvalidOperationException("pair-in-system: masses and orbits stay as they are where bodies go round each other.");
    }

    private void RefuseMassOrStructureDuringWindow()
    {
        if (_nBodyWindows.Count != 0 && _resolvingWindow is null)
            throw new InvalidOperationException("nbody-active-window: resolve the active window before changing mass or committing a body transaction.");
    }

    private List<SimulationModeController.WindowHandoff> PlanResolutionHandoffs(StagedHierarchy staged, double time)
    {
        var result = new List<SimulationModeController.WindowHandoff>();
        foreach (Vessel vessel in _vessels.Vessels)
        {
            if (vessel.Mode == VesselMode.Landed || staged.IsRemoved(vessel.Parent)) continue;
            var current = staged.Find(vessel.Parent)!;
            Vec3d root = vessel.Parent.AbsolutePosition(time) + vessel.ParentRelativeState(time).Position;
            var parent = staged.ResolveSoiParent(current, root, exclude: null)
                ?? throw BodyTransaction.Refused("nbody-hierarchy-cycle: vessel membership did not settle");
            result.Add(_vessels.PlanWindowHandoff(vessel, parent.Body,
                new OrbitalState(parent.AbsolutePosition, parent.AbsoluteVelocity), parent.Mu));
        }
        return result;
    }

    private void OnWindowBoundary(NBodyWindow window)
    {
        if (window.IsResolved) return;
        if (window.PendingImpact() is { } impact)
        {
            window.ContactReported = true; // Clear-before-callback, including handlers that throw.
            if (window.Options.CollideOnContact) CollideInWindow(window, impact); else Events?.WindowBoundary(window, impact);
            BodyImpact?.Invoke(impact);
        }
        if (!window.IsResolved && _clock.TickCount >= window.DeadlineTick)
        {
            Events?.WindowBoundary(window, null);
            if (window.IsResolved || Events?.OwnsWindow(window) == true) return;
            if (window.Options.CollideOnContact) { PartWindow(window); return; }
            try { ResolveWindow(window); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { throw new InvalidOperationException("nbody-window-too-long: automatic demotion needs a valid resolution transaction.", ex); }
        }
    }
}
