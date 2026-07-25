using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// THE mode chokepoint (Invariant 7): every rails↔physics transition, every
/// SOI reparenting, and every physics integration step for every registered
/// vessel goes through this class. No other code may switch a vessel's mode
/// — <see cref="Vessel"/>'s mutators are internal to enforce that at
/// compile time.
/// </summary>
/// <remarks>
/// <para>
/// Per fixed step the app calls <see cref="Advance"/> with the requested
/// warp factor. Physics mode is warp-limited to
/// <see cref="MaxPhysicsWarpFactor"/> (each warp multiple costs one full
/// RK4 substep of dt per tick — substep LENGTH never changes, so accuracy
/// per sim-second is warp-independent and the cap is purely a per-frame
/// CPU budget, PRECISION.md §30; beyond it, put the vessel on rails).
/// While any vessel is integrating, Advance splits its clock jumps into
/// chunks of at most <see cref="PhysicsChunkTicks"/> ticks so the
/// per-chunk SOI safety net keeps its Phase-4 cadence at any warp:
/// warp factors on the same 4-tick grid are bit-identical (100x ≡ 25
/// calls at the ratified 4x, test-pinned across a live SOI handoff),
/// and ANY two warps are bit-identical over windows without an SOI
/// crossing — detection timing is quantized to the chunk grid, which
/// warp 1 samples more finely. Rails vessels are untouched by Advance —
/// they are pure functions of time.
/// </para>
/// <para>
/// SOI transitions are checked every Advance for every vessel, rails or
/// physics, so a vessel warping at 1e6x still hands off when a tick lands
/// inside a moon's sphere (tick-granular detection; EXACT-tick event
/// scheduling is Phase 5's step-splitting). Handoffs conserve the absolute
/// state exactly up to double composition — acceptance (b).
/// </para>
/// </remarks>
public sealed class SimulationModeController
{
    private readonly SimClock _clock;
    private readonly List<Vessel> _vessels = [];
    private readonly Dictionary<Vessel, SimEventHandle> _transitionEvents = [];

    public SimulationModeController(SimClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        Scheduler = new SimEventScheduler(clock);
    }

    /// <summary>
    /// The sim-timeline event scheduler (Phase 5). <see cref="Advance"/>
    /// splits its clock jumps at the next event tick, so warp can never skip
    /// an event: every event fires with the clock at EXACTLY its tick
    /// (acceptance c). Rails SOI transitions are scheduled here
    /// automatically from trajectory prediction.
    /// </summary>
    public SimEventScheduler Scheduler { get; }

    /// <summary>Physics-mode warp ceiling (PRECISION.md §16, raised 4→100
    /// in §30). Sits exactly on a <see cref="TimeWarp"/> ladder rung so the
    /// warp UI can request it directly.</summary>
    public const long MaxPhysicsWarpFactor = 100;

    /// <summary>
    /// Whether the engine moves vessels between RAILS and PHYSICS on its own
    /// (round 7, PRECISION.md §38). Two triggers: a vessel below its parent's
    /// <see cref="CelestialBody.PhysicsAltitude"/> is forced into PHYSICS at
    /// the exact crossing tick, and a RAILS vessel commanded to thrust
    /// switches at that tick — rails is an analytic conic and cannot
    /// represent a burn.
    /// </summary>
    /// <remarks>
    /// Default TRUE. Turning it off restores the pre-round-7 behaviour
    /// exactly: manual switches only, plus Phase 7's atmosphere-entry forcing
    /// (which is not optional — rails cannot represent drag).
    /// </remarks>
    public bool AutoModeSwitching
    {
        get => _autoModeSwitching;
        set
        {
            if (_autoModeSwitching == value)
                return;
            _autoModeSwitching = value;
            // Live, not load-time: the flag decides which radius a forced
            // entry is armed against, so every rails vessel's pending
            // transition is re-predicted here. Without this, turning the
            // policy off left already-armed entries to fire anyway (review
            // wf_a03022bb).
            foreach (Vessel vessel in _vessels)
                if (vessel.Mode == VesselMode.Rails)
                    RescheduleTransition(vessel);
        }
    }

    private bool _autoModeSwitching = true;

    /// <summary>Max ticks per integrating chunk (PRECISION.md §30). The SOI
    /// safety net, touchdown handling, and event checks run per chunk;
    /// holding chunks to the ORIGINAL 4-tick cap means raising
    /// <see cref="MaxPhysicsWarpFactor"/> never coarsens them.</summary>
    private const long PhysicsChunkTicks = 4;

    /// <summary>All registered vessels, in registration order.</summary>
    public IReadOnlyList<Vessel> Vessels => _vessels;

    /// <summary>True when any registered vessel is integrating.</summary>
    public bool AnyPhysicsVessel
    {
        get
        {
            foreach (Vessel vessel in _vessels)
                if (vessel.Mode == VesselMode.Physics)
                    return true;
            return false;
        }
    }

    /// <summary>Adds a vessel to the managed set and, for rails vessels,
    /// predicts and schedules its next SOI transition.</summary>
    public void Register(Vessel vessel)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        if (_vessels.Contains(vessel))
            throw new ArgumentException($"Vessel '{vessel.Name}' already registered.");
        _vessels.Add(vessel);
        RescheduleTransition(vessel);
    }

    /// <summary>The warp factor <see cref="Advance"/> would actually apply.</summary>
    public long ClampWarp(long requestedWarpFactor) =>
        AnyPhysicsVessel
            ? Math.Min(requestedWarpFactor, MaxPhysicsWarpFactor)
            : requestedWarpFactor;

    /// <summary>
    /// One fixed step of the whole simulation: clamps warp, then advances
    /// the clock toward now+warp in chunks that LAND EXACTLY on every
    /// scheduled event tick (step splitting — warp cannot skip events).
    /// Each chunk integrates physics vessels (one RK4 substep of dt per
    /// tick) and runs SOI safety checks; due events fire between chunks.
    /// When an event flips a vessel into PHYSICS mid-call (a Phase 7 forced
    /// atmosphere entry under high warp), the REMAINDER of the call
    /// re-clamps to <see cref="MaxPhysicsWarpFactor"/> — the call may
    /// therefore advance fewer ticks than requested. Returns the number of
    /// ticks actually advanced.
    /// </summary>
    /// <remarks>
    /// Throw semantics (§30): each chunk COMMITS as it completes — it must,
    /// exact-tick events fire on committed state mid-call. If integration
    /// throws (propellant depletion), only the failing ≤4-tick chunk is
    /// discarded; chunks already committed in this call stand, bit-identical
    /// to a clean run of that many ticks (test-pinned). The return value is
    /// lost to the exception — a caller that needs the committed tick count
    /// diffs <see cref="SimClock.TickCount"/> around the call. "Throw ⇒
    /// nothing happened" holds only for a single-chunk call (warp ≤ 4 with
    /// no event splitting the window).
    /// </remarks>
    public long Advance(long requestedWarpFactor)
    {
        if (requestedWarpFactor < 1)
            throw new ArgumentOutOfRangeException(nameof(requestedWarpFactor));

        Scheduler.FireDue(_clock.Now);   // events scheduled at the current tick

        // Thrust implies physics (§38) — and it must be applied BEFORE the
        // clamp, or the clamp sees a rails-only world and hands the burn a
        // million-tick chunk (review wf_a03022bb: one Advance(1e6) call burned
        // a 2000 kg vessel down to 0.09 kg before throwing).
        ApplyThrustEntries();
        long remaining = ClampWarp(requestedWarpFactor);
        long advanced = 0;
        while (remaining > 0)
        {
            long chunk = remaining;
            if (Scheduler.NextEventTime is { } next)
            {
                long distance = next.Ticks - _clock.TickCount;
                if (distance <= 0)
                {
                    Scheduler.FireDue(_clock.Now);
                    continue;
                }
                chunk = Math.Min(chunk, distance);
            }
            // Integrating chunks are capped at the Phase-4 cadence so the
            // per-chunk SOI safety net is no coarser at 100x than it was at
            // 4x (§30). Rails-only advances stay one analytic jump.
            if (AnyPhysicsVessel)
                chunk = Math.Min(chunk, PhysicsChunkTicks);

            StepBy(chunk);
            remaining -= chunk;
            advanced += chunk;
            Scheduler.FireDue(_clock.Now);
            // Mode changes above (events, touchdowns) can tighten the
            // clamp; the remainder of this call honors the new one.
            if (remaining > 0)
            {
                ApplyThrustEntries();
                remaining = ClampWarp(remaining);
            }
        }
        return advanced;
    }

    /// <summary>
    /// Switches every RAILS vessel that is being commanded to thrust. Rails is
    /// an analytic conic and cannot represent a burn, so asking for thrust is
    /// asking for physics. LANDED is deliberately excluded — takeoff stays an
    /// explicit act.
    /// </summary>
    private void ApplyThrustEntries()
    {
        if (!AutoModeSwitching)
            return;

        List<Vessel>? thrusting = null;
        foreach (Vessel vessel in _vessels)
            if (vessel.Mode == VesselMode.Rails && vessel.ThrustNewtons != 0.0)
                (thrusting ??= []).Add(vessel);
        if (thrusting is null)
            return;

        foreach (Vessel vessel in thrusting)
            SwitchToPhysics(vessel, engineManaged: true);
    }

    private void StepBy(long ticks)
    {
        double dt = _clock.FixedDeltaTime;


        // Integrate FIRST, mutate nothing until every vessel succeeds: a
        // depletion throw must leave the clock and all vessels exactly as
        // they were (atomicity — review wf_54df589b-40a). Atmospheric peaks
        // accumulate in locals for the same reason.
        List<(Vessel Vessel, PhysicsIntegrator.PhysicsState State, long? LandedAtTick,
              long? ExitAtTick, OrbitalElements ExitElements,
              double PeakQ, double PeakHeat)>? staged = null;
        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Physics)
                continue;
            Vec3d angularVelocity = vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
            PhysicsIntegrator.DragEnvironment? drag =
                vessel.DragArea > 0.0 && vessel.Parent.Atmosphere is { } dragAtmosphere
                    ? new PhysicsIntegrator.DragEnvironment(
                        dragAtmosphere, vessel.Parent.Radius, angularVelocity,
                        vessel.DragArea)
                    : null;
            var state = new PhysicsIntegrator.PhysicsState(
                vessel.PhysicsPosition, vessel.PhysicsVelocity, vessel.MassKg);
            long? landedAtTick = null;
            long? exitAtTick = null;
            OrbitalElements exitElements = default;
            double peakQ = 0.0;
            double peakHeat = 0.0;
            for (long i = 0; i < ticks; i++)
            {
                state = PhysicsIntegrator.Step(
                    state, vessel.Parent.GravitationalParameter,
                    vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity,
                    drag, dt);
                // Touchdown (Phase 7; surface generalized by Phase 9b):
                // the surface of record is SurfaceRadiusAt — the datum
                // sphere unless the body has terrain or an ocean, in which
                // case the crossing costs one HeightAt per substep (fast
                // path keeps sphere-only bodies bit-identical to Phase 7).
                // Stop integrating this vessel at the substep that crossed.
                double surfaceRadius = vessel.Parent.Radius;
                if (vessel.Parent.HasElevatedSurface)
                {
                    double tSubstep = _clock.ToSeconds(
                        new SimTime(_clock.TickCount + i + 1));
                    Vec3d substepBodyFixed = vessel.Parent.Rotation is { } spin
                        ? spin.ToBodyFixed(state.Position, tSubstep)
                        : state.Position;
                    surfaceRadius = vessel.Parent.SurfaceRadiusAt(substepBodyFixed);
                }
                if (state.Position.Length <= surfaceRadius)
                {
                    landedAtTick = _clock.TickCount + i + 1;
                    break;
                }
                // Auto return to rails (§38), detected at the substep that
                // crossed so the tick is warp-independent — the same shape as
                // touchdown above. Integration stops here; the conic is
                // recovered from THIS state, epoch'd at THIS tick.
                if (CanAutoExit(vessel, state.Position)
                    && TryRecoverConic(vessel, state, _clock.TickCount + i + 1, out OrbitalElements recovered))
                {
                    exitAtTick = _clock.TickCount + i + 1;
                    exitElements = recovered;
                    break;
                }
                // Peak q / heat-flux tracking (Phase 8): sampled at every
                // substep boundary while inside the atmosphere, independent
                // of DragArea (mirrors the uniform forced-entry rule). The
                // touchdown-crossing substep is excluded above — its state
                // is below the analytic surface, where the density profile
                // would extrapolate non-physically.
                if (vessel.Parent.Atmosphere is { } atmosphere)
                {
                    double density = atmosphere.DensityAt(
                        state.Position.Length - vessel.Parent.Radius);
                    if (density > 0.0)
                    {
                        double airSpeed = AtmospherePhysics.AirRelativeVelocity(
                            state.Position, state.Velocity, angularVelocity).Length;
                        peakQ = Math.Max(peakQ,
                            AtmospherePhysics.DynamicPressure(density, airSpeed));
                        peakHeat = Math.Max(peakHeat,
                            AtmospherePhysics.HeatFluxProxy(density, airSpeed));
                    }
                }
            }
            (staged ??= []).Add((vessel, state, landedAtTick, exitAtTick, exitElements, peakQ, peakHeat));
        }

        _clock.Advance(ticks);
        List<Vessel>? touchedDown = null;
        if (staged is not null)
        {
            foreach ((Vessel vessel, PhysicsIntegrator.PhysicsState state, long? landedTick,
                      long? exitTick, OrbitalElements exitElements,
                      double peakQ, double peakHeat) in staged)
            {
                vessel.RecordAtmosphericPeaks(peakQ, peakHeat);
                if (landedTick is not { } tick)
                {
                    vessel.StepPhysics(state.Position, state.Velocity, state.Mass);
                    if (exitTick is not null)
                    {
                        vessel.EnterRails(exitElements);
                        vessel.SetModeAuthority(true);
                        RescheduleTransition(vessel);
                    }
                    continue;
                }
                // Snap radially to the surface and freeze into the rotating
                // frame at the touchdown tick's time — the ground then
                // carries the vessel for the rest of the chunk.
                double tTouchdown = _clock.ToSeconds(new SimTime(tick));
                double snapRadius = vessel.Parent.Radius;
                if (vessel.Parent.HasElevatedSurface)
                {
                    Vec3d touchdownBodyFixed = vessel.Parent.Rotation is { } spin
                        ? spin.ToBodyFixed(state.Position, tTouchdown)
                        : state.Position;
                    snapRadius = vessel.Parent.SurfaceRadiusAt(touchdownBodyFixed);
                }
                Vec3d snapped = state.Position.Normalized() * snapRadius;
                Vec3d angular = vessel.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero;
                double impactSpeed = AtmospherePhysics.AirRelativeVelocity(
                    snapped, state.Velocity, angular).Length;
                Vec3d bodyFixed = vessel.Parent.Rotation is { } rotation
                    ? rotation.ToBodyFixed(snapped, tTouchdown)
                    : snapped;
                vessel.StepPhysics(snapped, state.Velocity, state.Mass);
                vessel.EnterLanded(bodyFixed, impactSpeed);
                RescheduleTransition(vessel);   // cancels any pending event
                (touchedDown ??= []).Add(vessel);
            }
        }

        // Safety net (physics vessels rely on it; rails vessels normally
        // hand off via their scheduled transition events instead).
        foreach (Vessel vessel in _vessels)
            UpdateSoiParent(vessel);

        if (touchedDown is not null)
            foreach (Vessel vessel in touchedDown)
                if (_vessels.Contains(vessel))   // a handler may Remove a later entry (Phase 8)
                    Touchdown?.Invoke(vessel);
    }

    /// <summary>
    /// The conic for an auto-exit, recovered from the state AT THE EXIT TICK
    /// and carrying that epoch — which is what makes the exit independent of
    /// how many ticks the surrounding chunk happened to cover.
    /// </summary>
    /// <remarks>
    /// Recovery is attempted BEFORE the exit is committed to: the parabolic
    /// band makes it throw, and a vessel that has already stopped integrating
    /// would then be left holding a state older than the clock (review
    /// wf_a03022bb). Failing here simply means no exit this substep.
    /// </remarks>
    private bool TryRecoverConic(
        Vessel vessel, in PhysicsIntegrator.PhysicsState state, long exitTick,
        out OrbitalElements elements)
    {
        try
        {
            elements = OrbitalMechanics.FromStateVectors(
                state.Position, state.Velocity, vessel.Parent.GravitationalParameter,
                _clock.ToSeconds(new SimTime(exitTick)));
            return true;
        }
        catch (InvalidOperationException) { elements = default; return false; }
        catch (ArgumentException) { elements = default; return false; }
    }

    /// <summary>Raised after a vessel touches down (Phase 7). Inspect
    /// <see cref="Vessel.TouchdownSpeed"/> — the engine records the impact
    /// and keeps the vessel LANDED; destruction rules are game-side.</summary>
    public event Action<Vessel>? Touchdown;

    /// <summary>
    /// Schedules an impulsive maneuver: at EXACTLY <paramref name="node"/>'s
    /// tick (even across 1e6x warp — step splitting) the Δv is applied in
    /// the prograde/normal/radial frame of the vessel's state at that
    /// instant, and the vessel's rails elements are replaced through this
    /// chokepoint. Rails-only; a vessel that has gone physics by then skips
    /// the burn (the handle's Fired flag still sets — inspect the vessel).
    /// Prediction of the post-burn trajectory: <see cref="ManeuverPlanner"/>.
    /// </summary>
    public SimEventHandle ScheduleManeuver(Vessel vessel, ManeuverNode node)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Rails)
            throw new InvalidOperationException("Maneuver nodes are rails-timeline constructs.");
        return Scheduler.Schedule(node.Time, $"Maneuver: {vessel.Name}",
            () => ExecuteManeuver(vessel, node));
    }

    private void ExecuteManeuver(Vessel vessel, ManeuverNode node)
    {
        // Registration guard (Phase 8, review wf_ada46826-c17): the mode
        // check below is not enough — a vessel Removed while still on rails
        // would otherwise execute the burn and re-arm a zombie transition
        // event through RescheduleTransition. Removed vessels no-op; the
        // handle's Fired flag still sets (scheduler semantics, matching the
        // rails-only skip).
        if (!_vessels.Contains(vessel))
            return;
        if (vessel.Mode != VesselMode.Rails)
            return;
        double t = _clock.CurrentSeconds;   // == the node's tick, exactly
        OrbitalState state = OrbitalMechanics.ToStateVectors(vessel.Orbit, t);
        Vec3d newVelocity = state.Velocity + ManeuverFrame.ToInertial(node.DeltaVPnr, state);
        OrbitalElements elements = OrbitalMechanics.FromStateVectors(
            state.Position, newVelocity, vessel.Parent.GravitationalParameter, t);
        vessel.EnterRails(elements);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// The radius whose inbound crossing forces RAILS → PHYSICS, or null when
    /// nothing does. Phase 7's atmosphere top is not optional (rails cannot
    /// represent drag); round 7's physics altitude sits at or above it, so
    /// the outer of the two is the one that fires.
    /// </summary>
    private double? ForcedEntryRadius(CelestialBody parent)
    {
        double? atmosphere = parent.Atmosphere is null ? null : parent.AtmosphereTopRadius;
        if (!AutoModeSwitching)
            return atmosphere;
        return atmosphere is { } top
            ? Math.Max(top, parent.PhysicsEntryRadius)
            : parent.PhysicsEntryRadius;
    }

    /// <summary>
    /// Whether a coasting PHYSICS vessel at this state may return to rails.
    /// Altitude alone is not enough: a burning vessel must stay integrated,
    /// and rails cannot represent drag (§38).
    /// </summary>
    private bool CanAutoExit(Vessel vessel, in Vec3d position)
    {
        if (!AutoModeSwitching || !vessel.ModeIsEngineManaged || vessel.ThrustNewtons != 0.0)
            return false;
        double radius = position.Length;
        return radius >= vessel.Parent.PhysicsExitRadius
            && radius >= vessel.Parent.AtmosphereTopRadius;
    }

    private void RescheduleTransition(Vessel vessel)
    {
        if (_transitionEvents.Remove(vessel, out SimEventHandle? old))
            Scheduler.Cancel(old);
        if (vessel.Mode != VesselMode.Rails)
            return;

        SimTime? soiTick = TrajectoryPredictor.NextSoiTransition(
            vessel.Parent, vessel.Orbit, _clock, _clock.Now, out CelestialBody? next);
        // Rails cannot represent drag: an orbit dipping below the parent's
        // atmosphere top forces PHYSICS at the exact entry tick (Phase 7).
        // The rule is uniform — even a zero-DragArea vessel switches, so a
        // later DragArea change can never make an in-atmosphere rails state
        // retroactively wrong.
        SimTime? entryTick = ForcedEntryRadius(vessel.Parent) is { } entryRadius
            ? TrajectoryPredictor.NextRadiusCrossing(
                vessel.Parent, vessel.Orbit, _clock, _clock.Now, entryRadius)
            : null;

        if (entryTick is { } entry && (soiTick is not { } s || entry.Ticks <= s.Ticks))
        {
            if (entry.Ticks < _clock.TickCount)
                entry = _clock.Now;
            _transitionEvents[vessel] = Scheduler.Schedule(
                entry, $"Forced physics entry: {vessel.Name} @ {vessel.Parent.Name}",
                () => OnAtmosphereEntryEvent(vessel));
            return;
        }

        if (soiTick is not { } t || next is null)
            return;
        if (t.Ticks < _clock.TickCount)
            t = _clock.Now;
        _transitionEvents[vessel] = Scheduler.Schedule(
            t, $"SOI transition: {vessel.Name} -> {next.Name}", () => OnTransitionEvent(vessel));
    }

    private void OnAtmosphereEntryEvent(Vessel vessel)
    {
        _transitionEvents.Remove(vessel);
        if (vessel.Mode == VesselMode.Rails)
            SwitchToPhysics(vessel, engineManaged: true);
    }

    private void OnTransitionEvent(Vessel vessel)
    {
        _transitionEvents.Remove(vessel);
        if (!UpdateSoiParent(vessel))
        {
            // Prediction landed a tick shy (coarse-scan edge). Re-predict;
            // the guard in RescheduleTransition keeps it in the future.
            RescheduleTransition(vessel);
        }
    }

    /// <summary>Rails → physics: evaluate the elements at the current tick,
    /// activate integration (Invariant 7 transition A). From LANDED this is
    /// TAKEOFF (Phase 7): the initial state is the surface point moving at
    /// the body's surface velocity ω × r — rotation help comes for free.</summary>
    public void SwitchToPhysics(Vessel vessel) => SwitchToPhysics(vessel, engineManaged: false);

    /// <summary>The shared body. <paramref name="engineManaged"/> false means
    /// a caller asked for physics explicitly, so automatic switching must not
    /// take it back out (§38).</summary>
    private void SwitchToPhysics(Vessel vessel, bool engineManaged)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Physics)
            throw new InvalidOperationException($"'{vessel.Name}' is already in physics mode.");
        OrbitalState state = vessel.Mode == VesselMode.Landed
            ? vessel.ParentRelativeState(_clock.CurrentSeconds)
            : OrbitalMechanics.ToStateVectors(vessel.Orbit, _clock.CurrentSeconds);
        vessel.EnterPhysics(state);
        vessel.SetModeAuthority(engineManaged);
        RescheduleTransition(vessel);   // cancels the rails transition event
    }

    /// <summary>Physics → rails: recover elements from the integrated state
    /// at the current tick (Invariant 7 transition B). Throws if the state
    /// is in the unsupported parabolic band, or inside the parent's
    /// atmosphere — rails cannot represent drag (Phase 7).</summary>
    public void SwitchToRails(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Physics)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is not in physics mode (landed vessels take off via SwitchToPhysics).");
        if (vessel.PhysicsPosition.Length < vessel.Parent.AtmosphereTopRadius)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is inside {vessel.Parent.Name}'s atmosphere — " +
                "rails cannot represent drag (Phase 7).");
        // With the policy on, a manual switch below the physics altitude
        // would be undone at the next tick. Refusing is stateless: nothing to
        // remember, nothing to save, nothing to diverge across a reload
        // (§38). Turn AutoModeSwitching off to have it your way.
        if (AutoModeSwitching
            && vessel.PhysicsPosition.Length < vessel.Parent.PhysicsEntryRadius)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is below {vessel.Parent.Name}'s physics altitude " +
                $"({vessel.Parent.PhysicsAltitude:N0} m) — automatic switching would " +
                "put it straight back. Set AutoModeSwitching = false to override.");
        OrbitalElements elements = OrbitalMechanics.FromStateVectors(
            vessel.PhysicsPosition, vessel.PhysicsVelocity,
            vessel.Parent.GravitationalParameter, _clock.CurrentSeconds);
        vessel.EnterRails(elements);
        vessel.SetModeAuthority(true);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// Replaces a RAILS vessel's elements outright — scenario setup and
    /// (Phase 5) impulsive maneuver execution. This is a chokepoint
    /// operation like the mode switches: it exists precisely so no caller
    /// ever needs another path to a vessel's orbit (Invariant 7).
    /// </summary>
    public void SetRailsOrbit(Vessel vessel, in OrbitalElements orbit)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Rails)
            throw new InvalidOperationException(
                $"'{vessel.Name}' is in physics mode; orbit replacement is a rails operation.");
        orbit.Validate();
        if (orbit.GravitationalParameter != vessel.Parent.GravitationalParameter)
            throw new ArgumentException(
                $"Orbit mu {orbit.GravitationalParameter} does not match SOI parent " +
                $"'{vessel.Parent.Name}'.", nameof(orbit));
        vessel.EnterRails(orbit);
        RescheduleTransition(vessel);
    }

    /// <summary>
    /// Splits a PHYSICS-mode vessel (Phase 8): a new debris/stage vessel is
    /// created at the source's exact position, registered, and left in
    /// PHYSICS mode; the source keeps integrating with the remaining mass.
    /// <paramref name="relativeSeparationVelocity"/> (debris minus
    /// remainder, parent-inertial frame; <see cref="Vec3d.Zero"/> allowed)
    /// is applied as a mass-weighted, momentum-conserving split:
    /// v_d = v + Δv·(m_r/m), v_r = v − Δv·(m_d/m), so
    /// m_d·v_d + m_r·v_r = m·v to FP64 rounding — a spring pushes both
    /// ways. Positions stay coincident at the split tick; the Δv separates
    /// the trajectories from the next tick on. Tick-boundary operation like
    /// every chokepoint call. Design record:
    /// docs/PROPOSAL-VESSEL-LIFECYCLE.md.
    /// </summary>
    /// <exception cref="ArgumentException">Source unregistered.</exception>
    /// <exception cref="InvalidOperationException">Source not in PHYSICS
    /// mode (staging happens under thrust; rails-mode separation is out of
    /// scope).</exception>
    /// <exception cref="ArgumentOutOfRangeException">Debris mass outside
    /// (0, source.MassKg), non-finite separation velocity, or invalid
    /// debris drag area / exhaust velocity.</exception>
    public Vessel Separate(
        Vessel source, string debrisName, double debrisMassKg,
        in Vec3d relativeSeparationVelocity,
        double debrisDragArea = 0.0, double debrisExhaustVelocity = 3000.0)
    {
        RequireRegistered(source);
        if (source.Mode != VesselMode.Physics)
            throw new InvalidOperationException(
                $"'{source.Name}' is not in physics mode — separation is a PHYSICS-only " +
                "operation (docs/PROPOSAL-VESSEL-LIFECYCLE.md).");
        if (!double.IsFinite(debrisMassKg) ||
            debrisMassKg <= 0.0 || debrisMassKg >= source.MassKg)
            throw new ArgumentOutOfRangeException(nameof(debrisMassKg), debrisMassKg,
                $"Debris mass must be finite and inside (0, {source.MassKg}).");
        if (!double.IsFinite(relativeSeparationVelocity.X) ||
            !double.IsFinite(relativeSeparationVelocity.Y) ||
            !double.IsFinite(relativeSeparationVelocity.Z))
            throw new ArgumentOutOfRangeException(nameof(relativeSeparationVelocity));

        double mass = source.MassKg;
        double remainderMass = mass - debrisMassKg;   // bit-exact by construction
        Vec3d velocity = source.PhysicsVelocity;
        Vec3d debrisVelocity =
            velocity + relativeSeparationVelocity * (remainderMass / mass);
        Vec3d remainderVelocity =
            velocity - relativeSeparationVelocity * (debrisMassKg / mass);

        // The Vessel ctor demands rails elements whose mu matches the parent,
        // and a physics-mode source's stored Orbit can be stale across SOI
        // reparenting. A deterministic circular placeholder keeps the ctor
        // honest; it is never read in PHYSICS mode (same as every physics
        // vessel's Orbit today) and round-trips through saves byte-identically.
        var placeholder = new OrbitalElements(
            source.PhysicsPosition.Length, 0.0, 0.0, 0.0, 0.0, 0.0,
            _clock.CurrentSeconds, source.Parent.GravitationalParameter);
        var debris = new Vessel(debrisName, source.Parent, placeholder,
            debrisMassKg, debrisExhaustVelocity)
        {
            DragArea = debrisDragArea,
        };
        // PHYSICS before Register, so registration never predicts (and
        // schedules) a transition event from the placeholder elements.
        debris.EnterPhysics(new OrbitalState(source.PhysicsPosition, debrisVelocity));
        Register(debris);
        source.ApplySeparationImpulse(remainderVelocity, remainderMass);
        return debris;
    }

    /// <summary>
    /// Sets a vessel's mass (and optionally vₑ) outright (Phase 8) — the
    /// primitive behind stage jettison without tracked debris, engine
    /// swaps, and any future game-side refuel. Any mode, tick-boundary.
    /// Policy-free by ratified ruling (2026-07-13): the engine does NOT
    /// enforce monotonic decrease — propellant accounting is game-side.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite or
    /// non-positive mass or exhaust velocity.</exception>
    public void SetMassProperties(Vessel vessel, double massKg,
        double? exhaustVelocity = null)
    {
        RequireRegistered(vessel);
        if (!double.IsFinite(massKg) || massKg <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(massKg), massKg,
                "Mass must be finite and > 0.");
        if (exhaustVelocity is { } ve && (!double.IsFinite(ve) || ve <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity), ve,
                "Exhaust velocity must be finite and > 0.");
        vessel.SetMassPropertiesInternal(massKg, exhaustVelocity);
    }

    /// <summary>
    /// Unregisters a vessel (Phase 8) — the inverse of
    /// <see cref="Register"/>, and what a game-side burning-up rule calls
    /// after deciding destruction. Cancels the vessel's engine-scheduled
    /// transition event (atmosphere entry / SOI). Outstanding maneuver
    /// events for it stay queued and fire as no-ops with the handle's
    /// Fired flag set (matching the rails-only skip's observable
    /// semantics). Legal from event and <see cref="Touchdown"/> callbacks —
    /// those run between integration chunks. The engine NEVER calls this
    /// itself: destruction is a game rule.
    /// </summary>
    /// <exception cref="ArgumentException">Vessel not registered (including
    /// double-removal).</exception>
    public void Remove(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (_transitionEvents.Remove(vessel, out SimEventHandle? pending))
            Scheduler.Cancel(pending);
        _vessels.Remove(vessel);
    }

    /// <summary>
    /// SOI-transition check and handoff for one vessel: exits to the
    /// grandparent when outside the parent's sphere, descends into a child
    /// body's sphere when inside one. Repeats until stable (a single tick
    /// can legitimately exit a moon AND enter another sibling at high warp).
    /// Absolute position and velocity are conserved through every handoff
    /// (acceptance b). Returns true if the parent changed.
    /// </summary>
    public bool UpdateSoiParent(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Landed)
            return false;   // on the ground = in the parent's sphere, always
        double t = _clock.CurrentSeconds;
        bool changed = false;

        // Bounded by tree depth per iteration direction; loop caps at a
        // handful of hops in any sane system.
        for (int hop = 0; hop < 16; hop++)
        {
            OrbitalState relative = vessel.ParentRelativeState(t);
            CelestialBody parent = vessel.Parent;

            CelestialBody? newParent = null;
            if (parent.Parent is not null && relative.Position.Length > parent.SoiRadius)
            {
                newParent = parent.Parent;
            }
            else
            {
                foreach (CelestialBody child in parent.Children)
                {
                    Vec3d childRelative = child.ParentRelativeState(t).Position;
                    if ((relative.Position - childRelative).Length < child.SoiRadius)
                    {
                        newParent = child;
                        break;
                    }
                }
            }

            if (newParent is null)
            {
                if (changed)
                    RescheduleTransition(vessel);   // new leg → new prediction
                return changed;
            }

            Reparent(vessel, newParent, t);
            changed = true;
        }
        throw new InvalidOperationException(
            $"SOI handoff for '{vessel.Name}' did not stabilize — system definition suspect.");
    }

    private void Reparent(Vessel vessel, CelestialBody newParent, double t)
    {
        // Compose to absolute, re-express relative to the new parent.
        OrbitalState vesselAbs = AbsoluteState(vessel, t);
        OrbitalState parentAbs = newParent.AbsoluteState(t);
        Vec3d position = vesselAbs.Position - parentAbs.Position;
        Vec3d velocity = vesselAbs.Velocity - parentAbs.Velocity;

        if (vessel.Mode == VesselMode.Physics)
        {
            vessel.ReparentPhysics(newParent, position, velocity);
        }
        else
        {
            OrbitalElements elements = OrbitalMechanics.FromStateVectors(
                position, velocity, newParent.GravitationalParameter, t);
            vessel.ReparentRails(newParent, elements);
        }
    }

    private static OrbitalState AbsoluteState(Vessel vessel, double t)
    {
        OrbitalState parent = vessel.Parent.AbsoluteState(t);
        OrbitalState local = vessel.ParentRelativeState(t);
        return new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    private void RequireRegistered(Vessel vessel)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        if (!_vessels.Contains(vessel))
            throw new ArgumentException($"Vessel '{vessel.Name}' is not registered.");
    }
}
