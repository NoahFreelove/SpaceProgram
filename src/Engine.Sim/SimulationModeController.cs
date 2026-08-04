using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Snapshot of one vessel's touchdown, captured at the settled physics state
/// (Phase 13a addendum §3.4, decision A9). 13a's impactor is always a
/// <see cref="Vessel"/>, so "impact" and "touchdown" are the same event —
/// the engine reports these numbers and decides nothing about consequences
/// (destruction, cratering, or otherwise); that judgment is entirely
/// game-side.
/// </summary>
/// <param name="Vessel">The vessel that touched down.</param>
/// <param name="Body">The parent body it landed on
/// (<c>Vessel.Parent</c> at the touchdown tick).</param>
/// <param name="BodyFixedDirection">Unit-length body-fixed direction of the
/// touchdown point: <see cref="Vessel.LandedBodyFixedPosition"/>.Normalized()
/// — the SAME <c>Normalized()</c> call the engine performs on that exact
/// value, not an independently recomputed direction, so it is bit-identical
/// to a caller normalizing <see cref="Vessel.LandedBodyFixedPosition"/>
/// itself.</param>
/// <param name="TouchdownSpeed">Air-relative impact speed, m/s — equal to
/// <see cref="Vessel.TouchdownSpeed"/> as recorded by this same touchdown.</param>
/// <param name="VesselMassKg">The vessel's mass at the settled touchdown
/// state, kg (<c>Vessel.MassKg</c> after this touchdown's <c>StepPhysics</c>,
/// before anything else can change it).</param>
/// <param name="Tick">The exact sim tick the touchdown was detected at —
/// the substep that crossed the surface, which may be earlier than the tick
/// the enclosing <see cref="SimulationModeController.Advance"/> call ends
/// at.</param>
public readonly record struct TouchdownEventArgs(
    Vessel Vessel, CelestialBody Body, Vec3d BodyFixedDirection,
    double TouchdownSpeed, double VesselMassKg, SimTime Tick);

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
    // Debris band warp rule (13b Task 8, addendum §5.4/B16). Pending
    // exact-tick crossing predictions, mirroring _transitionEvents' shape
    // exactly — see RescheduleDebrisCrossing.
    private readonly Dictionary<Vessel, SimEventHandle> _debrisCrossingEvents = [];
    // Null until BodyStateController's constructor attaches it (once,
    // BSC → SMC — see AttachDebrisSource's remarks). ClampWarp and the
    // debris-crossing predictor are both null-safe: no source attached
    // means the debris rule simply never engages, exactly as if no
    // fields existed — every pre-13b caller and every test that builds
    // an SMC standalone.
    private Func<IReadOnlyList<DebrisField>>? _debrisSource;
    // Touchdown queue (Phase 13a addendum §3.4, decision A9): populated while
    // vessels are stepped, drained only after every vessel's state AND the
    // SOI safety net for this chunk are settled — see the drain site at the
    // end of StepBy for why, and the Touchdown event doc for the ordering
    // guarantee this gives handlers. Cleared defensively in a `finally`
    // around the drain so a handler exception (propagated, never caught)
    // cannot leave stale entries to double-fire on a later step.
    private readonly List<TouchdownEventArgs> _touchdownQueue = [];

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

    /// <summary>Debris-band warp ceiling (design record §9.3, addendum
    /// §5.4/B16) — a SEPARATE named constant from
    /// <see cref="MaxPhysicsWarpFactor"/> but pinned to the identical
    /// value "as ruled": the two clamps are independent conditions (a
    /// RAILS vessel whose orbit intersects an active debris band, vs any
    /// vessel actually integrating) that happen to share a cap. Deriving
    /// it FROM <see cref="MaxPhysicsWarpFactor"/> rather than repeating
    /// the literal makes that equality a compile-time fact instead of a
    /// comment that can drift.</summary>
    public const long MaxDebrisWarpFactor = MaxPhysicsWarpFactor;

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

    /// <summary>
    /// The warp factor <see cref="Advance"/> would actually apply. Two
    /// independent conditions can each tighten it (design record §9.3,
    /// addendum §5.4/B16): any vessel actually integrating
    /// (<see cref="AnyPhysicsVessel"/>), or any RAILS vessel whose orbit
    /// intersects an active debris band around its own parent
    /// (<see cref="AnyRailsVesselInDebrisBand"/>) — both cap at the same
    /// value, but for unrelated reasons, so they are checked and
    /// documented separately rather than folded into one condition.
    /// </summary>
    public long ClampWarp(long requestedWarpFactor)
    {
        long limit = requestedWarpFactor;
        if (AnyPhysicsVessel)
            limit = Math.Min(limit, MaxPhysicsWarpFactor);
        if (AnyRailsVesselInDebrisBand())
            limit = Math.Min(limit, MaxDebrisWarpFactor);
        return limit;
    }

    /// <summary>
    /// Whether any registered RAILS vessel's orbit intersects any ACTIVE
    /// (non-empty — an emptied field is inert, design record §9.3) debris
    /// field around the SAME parent body. Deterministic: iterates
    /// <see cref="_vessels"/> (a <see cref="List{T}"/>) against whatever
    /// <see cref="_debrisSource"/> returns (itself a <see cref="List{T}"/>
    /// under <see cref="BodyStateController._debrisFields"/>) — never a
    /// hash-ordered container. Null-safe: no attached source means the
    /// rule never engages.
    /// </summary>
    private bool AnyRailsVesselInDebrisBand()
    {
        if (_debrisSource is not { } source)
            return false;
        IReadOnlyList<DebrisField> fields = source();
        if (fields.Count == 0)
            return false;

        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Rails)
                continue;
            foreach (DebrisField field in fields)
                if (VesselOverlapsField(vessel, field))
                    return true;
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="vessel"/>'s radial interval overlaps
    /// <paramref name="field"/>'s <see cref="DebrisField.MinRadius"/>/
    /// <see cref="DebrisField.MaxRadius"/> band around the SAME parent
    /// (design record §9.3, addendum §5.4/B16): rails elliptic uses the
    /// STATIC, orbit-wide interval [periapsis, apoapsis] — conservative
    /// for the vessel's entire orbit, mirroring the always-on style of
    /// <see cref="AnyPhysicsVessel"/>'s own clamp, and correct precisely
    /// because periapsis/apoapsis never change without an orbit-changing
    /// event (a maneuver, a mode switch, an SOI handoff), every one of
    /// which already re-predicts this vessel via
    /// <see cref="RescheduleTransition"/>'s hook points. Rails hyperbolic
    /// has no finite apoapsis, so it degenerates to the single point
    /// "current radius at the clamp evaluation's tick" — genuinely
    /// time-varying over a flyby, but "conservative-enough": hyperbolic
    /// passes are brief, so a live check does not flicker the way it
    /// would matter for a returning elliptic orbit. An emptied field
    /// (<see cref="DebrisField.Particles"/>.Count == 0) never matches —
    /// checked here, once, rather than at every call site.
    /// </summary>
    private bool VesselOverlapsField(Vessel vessel, DebrisField field)
    {
        if (field.Particles.Count == 0 || !ReferenceEquals(field.Parent, vessel.Parent))
            return false;

        OrbitalElements orbit = vessel.Orbit;
        double rMin, rMax;
        if (orbit.IsHyperbolic)
        {
            double r = vessel.ParentRelativeState(_clock.CurrentSeconds).Position.Length;
            rMin = r;
            rMax = r;
        }
        else
        {
            rMin = orbit.PeriapsisRadius;
            rMax = orbit.ApoapsisRadius;
        }
        return rMin <= field.MaxRadius && field.MinRadius <= rMax;
    }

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
            // CommandedThrustNewtons, not ThrustNewtons: a vessel burning on
            // mounted thrusters is just as unrepresentable on rails (Phase 10).
            if (vessel.Mode == VesselMode.Rails && vessel.CommandedThrustNewtons != 0.0)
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
              double PeakQ, double PeakHeat, AttitudeState? Attitude)>? staged = null;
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
            // Attitude rides the SAME RK4 (Phase 10): one integrator advances
            // the whole state, so translation and rotation can never land on
            // different ticks. A vessel with no tensor never enters this path
            // and its arithmetic is untouched (decision 8).
            bool hasAttitude = vessel.Inertia is not null;
            var rigid = new PhysicsIntegrator.RigidState(
                state, vessel.Orientation, vessel.AngularVelocityBody);
            var rigidProperties = new PhysicsIntegrator.RigidProperties(
                vessel.Inertia ?? default, vessel.CenterOfMass, vessel.ThrusterSpan,
                vessel.ControlTorque, vessel.CenterOfPressure);
            long? landedAtTick = null;
            long? exitAtTick = null;
            OrbitalElements exitElements = default;
            double peakQ = 0.0;
            double peakHeat = 0.0;
            for (long i = 0; i < ticks; i++)
            {
                if (hasAttitude)
                {
                    rigid = PhysicsIntegrator.Step(
                        rigid, vessel.Parent.GravitationalParameter, rigidProperties,
                        vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity,
                        drag, dt);
                    state = rigid.Linear;
                }
                else
                {
                    state = PhysicsIntegrator.Step(
                        state, vessel.Parent.GravitationalParameter,
                        vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity,
                        drag, dt);
                }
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
            (staged ??= []).Add((vessel, state, landedAtTick, exitAtTick, exitElements,
                peakQ, peakHeat, hasAttitude ? rigid.Attitude : null));
        }

        _clock.Advance(ticks);
        // Everything below that can touch _touchdownQueue is wrapped in one
        // try/finally: whatever throws — a landing snap, UpdateSoiParent, or
        // a Touchdown handler itself (NOT caught; deterministic propagation
        // is the contract) — the finally still runs and clears the field.
        // Without this, an exception between "queue a landing" and "drain
        // the queue" would leave stale entries that a LATER, unrelated
        // StepBy call would append onto and then fire alongside its own
        // fresh ones — a cross-call double-fire (self-review, Task 7).
        try
        {
            if (staged is not null)
            {
                foreach ((Vessel vessel, PhysicsIntegrator.PhysicsState state, long? landedTick,
                          long? exitTick, OrbitalElements exitElements,
                          double peakQ, double peakHeat, AttitudeState? attitude) in staged)
                {
                    vessel.RecordAtmosphericPeaks(peakQ, peakHeat);
                    if (landedTick is not { } tick)
                    {
                        if (attitude is { } stepped)
                            vessel.StepPhysics(state.Position, state.Velocity, state.Mass, stepped);
                        else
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
                    if (attitude is { } touchdownAttitude)
                        vessel.StepPhysics(snapped, state.Velocity, state.Mass, touchdownAttitude);
                    else
                        vessel.StepPhysics(snapped, state.Velocity, state.Mass);
                    // Freeze the POSE into the rotating frame exactly as the
                    // position is frozen: from here the ground carries both, and
                    // the vessel turns with the planet at any warp (decision 7).
                    // The engine does not stand it upright — that is a game rule.
                    QuatD bodyFixedOrientation = vessel.Parent.Rotation is { } spinAtTouchdown
                        ? spinAtTouchdown.OrientationAt(tTouchdown).Conjugate() * vessel.Orientation
                        : vessel.Orientation;
                    vessel.EnterLanded(bodyFixed, impactSpeed, bodyFixedOrientation);
                    RescheduleTransition(vessel);   // cancels any pending event
                    // Queued now (this vessel's own physics numbers, right where
                    // they are all in scope); RAISED only after every vessel below
                    // is settled — see the drain below and the Touchdown doc.
                    _touchdownQueue.Add(new TouchdownEventArgs(
                        vessel, vessel.Parent, bodyFixed.Normalized(), impactSpeed,
                        vessel.MassKg, new SimTime(tick)));
                }
            }

            // Safety net (physics vessels rely on it; rails vessels normally
            // hand off via their scheduled transition events instead).
            foreach (Vessel vessel in _vessels)
                UpdateSoiParent(vessel);

            // Drain AFTER the SOI safety net above: every vessel's state for
            // this step — position, mode, SOI parent — is fully settled
            // before any handler runs (addendum §3.4).
            if (_touchdownQueue.Count > 0)
            {
                // Snapshot-then-clear BEFORE invoking anything: if a handler
                // throws (NOT caught — deterministic propagation is the
                // contract), the field is already empty, not merely "about
                // to be cleared".
                TouchdownEventArgs[] due = [.. _touchdownQueue];
                _touchdownQueue.Clear();
                foreach (TouchdownEventArgs args in due)
                    if (_vessels.Contains(args.Vessel))   // a handler may Remove a later entry (Phase 8)
                        Touchdown?.Invoke(args);
            }
        }
        finally
        {
            _touchdownQueue.Clear();
        }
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

    /// <summary>
    /// Raised once per vessel that enters LANDED during a <see cref="StepBy"/>
    /// call inside <see cref="Advance"/> (Phase 7; args upgraded to
    /// <see cref="TouchdownEventArgs"/> in Phase 13a, addendum §3.4, decision
    /// A9). Audited for this task: <c>StepBy</c> has exactly ONE call to
    /// <see cref="Vessel.EnterLanded"/> (the touchdown-snap path below), and
    /// it is unconditional — atmospheric and airless bodies alike land
    /// through it (the atmosphere-only difference is which surface radius is
    /// computed upstream, not a separate landing branch) — so this event
    /// fires for every LANDED transition reachable from stepping, with no
    /// silent gap. <see cref="Vessel.EnterLanded"/>'s only other call site
    /// is <c>SaveGame.Load</c>'s state restore, entirely outside this
    /// class and outside <c>StepBy</c>: that call replays an
    /// already-recorded touchdown from a save file rather than detecting a
    /// new one, and does NOT raise this event.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Queued while vessels are stepped; invoked only AFTER every vessel's
    /// state for the step — including the SOI safety net — is fully settled,
    /// in registration order. That ordering is what makes it safe for a
    /// handler to call <see cref="BodyStateController"/> mutators (e.g.
    /// <see cref="BodyStateController.AddCrater"/>): the handler runs
    /// entirely outside <c>StepBy</c>'s own mid-step state, so it cannot
    /// re-enter a chokepoint that is still mutating.
    /// </para>
    /// <para>
    /// Call direction is the mirror of <see cref="BodyStateController"/>'s
    /// one-way rule: that class may call into this one, never the reverse.
    /// This event is the one exception in spirit, not in code — it does not
    /// call <c>BodyStateController</c> itself, it merely notifies whatever
    /// game-side code chooses to. <see cref="SimulationModeController"/>
    /// still never references <see cref="BodyStateController"/> directly.
    /// </para>
    /// <para>
    /// Handler exceptions are NOT caught here — they propagate out of the
    /// triggering <see cref="Advance"/> call, deterministically (subscriber
    /// order = registration order = the order handlers were added). The
    /// internal queue is still cleared defensively before and after
    /// invocation, so a throwing handler cannot leave stale entries behind
    /// to double-fire on a later step.
    /// </para>
    /// </remarks>
    public event Action<TouchdownEventArgs>? Touchdown;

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
        if (!AutoModeSwitching || !vessel.ModeIsEngineManaged ||
            vessel.CommandedThrustNewtons != 0.0)
            return false;
        double radius = position.Length;
        return radius >= vessel.Parent.PhysicsExitRadius
            && radius >= vessel.Parent.AtmosphereTopRadius;
    }

    private void RescheduleTransition(Vessel vessel)
    {
        if (_transitionEvents.Remove(vessel, out SimEventHandle? old))
            Scheduler.Cancel(old);
        // Debris band crossing (13b Task 8, addendum §5.4/B16), co-located
        // HERE rather than duplicated at every call site: every hook point
        // that already re-predicts this vessel's rails transition
        // (Register, a maneuver executing, an SOI handoff, entering or
        // leaving rails, AutoModeSwitching toggling, a μ cascade's
        // RepredictForBodyChange) is exactly the set of events that can
        // invalidate a debris-crossing prediction too — an orbit change is
        // an orbit change, whichever prediction is reading it. This is
        // "the existing hook points" pin (l) asks the debris rearm to
        // reuse.
        RescheduleDebrisCrossing(vessel);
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

    /// <summary>
    /// Cancels and re-computes the pending transition prediction of EVERY
    /// registered vessel, because <paramref name="body"/> changed underneath
    /// them (Phase 13a, design record addendum §3.7 — the one additive
    /// Invariant-9 change this task makes to a completed-phase interface).
    /// Predictions are pure functions of the bodies' μ, elements and SOI
    /// radii, all of which a μ cascade rewrites; without this, a vessel would
    /// keep an SOI handoff or forced-entry event armed at a tick computed
    /// from numbers that no longer exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THIS is the SMC-side entry point <c>BodyStateController</c> calls at
    /// the end of its cascade — direction BSC → SMC, the one permitted
    /// direction between the two chokepoints (ruled; see the remarks on
    /// <see cref="BodyStateController"/>). Nothing here may call back into
    /// body mutation.
    /// </para>
    /// <para>
    /// 13a re-predicts the DETERMINISTIC SUPERSET: every registered vessel in
    /// registration order, not just those whose prediction referenced
    /// <paramref name="body"/>. Per-vessel filtering is an optimization the
    /// phase does not need, and the superset cannot be wrong — rescheduling a
    /// vessel nothing touched recomputes the identical tick from identical
    /// inputs. <paramref name="body"/> is therefore only the reason, not a
    /// filter; it is validated so the call site is still checkable.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public void RepredictForBodyChange(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        // RescheduleTransition never adds to or removes from _vessels, so
        // iterating it directly is safe and keeps registration order — the
        // scheduling order of the new events is deterministic (Invariant 6).
        foreach (Vessel vessel in _vessels)
            RescheduleTransition(vessel);
    }

    /// <summary>
    /// Wires this controller's read-only view of the LIVE debris field set
    /// (design record §9.3, addendum §5.4/B16) — called EXACTLY ONCE, by
    /// <see cref="BodyStateController"/>'s own constructor.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Post-ratification wiring decision (13b Task 8), flagged for the
    /// record.</b> The debris warp rule needs THIS controller to read
    /// <see cref="BodyStateController.DebrisFields"/> without ever holding
    /// a reference to <see cref="BodyStateController"/> itself — the
    /// one-way rule forbids it (Invariant 7, extended: SMC may never call
    /// into BSC). Neither constructor ordering solves this directly: SMC
    /// cannot be built holding a BSC (BSC does not exist yet when SMC is
    /// constructed — every demo and test builds SMC first), and BSC cannot
    /// be built without an SMC (its own constructor REQUIRES one, as the
    /// vessel chokepoint it is allowed to call into). A closure resolves
    /// the ordering problem the pointer would not: BSC's constructor,
    /// which already receives this very instance as its <c>vessels</c>
    /// parameter, hands back a delegate that reads its OWN
    /// <see cref="BodyStateController.DebrisFields"/> property — SMC ends
    /// up able to READ the field list on demand while never holding a
    /// reference to the object that owns it. The call direction is still
    /// BSC → SMC, exactly like every other wiring on this class
    /// (<see cref="RepredictForBodyChange"/>, <see cref="ReseatLandedVessels"/>).
    /// </para>
    /// <para>
    /// Null-safe throughout <see cref="ClampWarp"/> and
    /// <see cref="RescheduleDebrisCrossing"/>: a controller built without
    /// ever attaching a source — every pre-13b demo and test, and any 13b
    /// test that constructs an <see cref="SimulationModeController"/>
    /// standalone — sees the debris rule simply never engage, exactly as
    /// if no fields existed.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A source is already
    /// attached (review fix round 1) — this method's own doc claims
    /// "EXACTLY ONCE"; a second call is a wiring bug (e.g. two
    /// <see cref="BodyStateController"/> instances built over the same
    /// controller), not a legitimate re-wiring, and stays loud about it —
    /// the same house style <see cref="Register"/> uses for a duplicate
    /// vessel.</exception>
    internal void AttachDebrisSource(Func<IReadOnlyList<DebrisField>> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_debrisSource is not null)
            throw new InvalidOperationException(
                "A debris source is already attached; AttachDebrisSource may be called exactly " +
                "once (by BodyStateController's own constructor).");
        _debrisSource = source;
    }

    /// <summary>
    /// Re-predicts every registered RAILS vessel's debris band crossing
    /// (pin l) — the debris analogue of <see cref="RepredictForBodyChange"/>,
    /// called by <see cref="BodyStateController"/> whenever the FIELD SET
    /// itself changes shape: a spawn, a cap-cull that empties a field, or a
    /// transaction commit's debris step.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Post-ratification wiring decision (13b Task 8), flagged for the
    /// record.</b> A vessel's armed (or no-longer-needed) debris crossing
    /// event is a pure function of the CURRENT field list, exactly the way
    /// its rails transition is a pure function of a body's μ or atmosphere
    /// — and this is the one signal that the field list changed, mirroring
    /// <see cref="RepredictForBodyChange"/>'s role for a body mutation.
    /// Re-predicts the deterministic SUPERSET (every registered vessel, not
    /// only ones touching the changed field) for the identical reason
    /// <see cref="RepredictForBodyChange"/> does: the superset can never be
    /// wrong, only occasionally redundant, and per-vessel filtering is an
    /// optimization this call does not need.
    /// </para>
    /// <para>
    /// Calling this when nothing actually changed (or when no source is
    /// attached) is a harmless, cheap no-op — every vessel simply
    /// recomputes the identical prediction from identical inputs.
    /// </para>
    /// </remarks>
    internal void RepredictDebrisBands()
    {
        // Mirrors RepredictForBodyChange's own ordering guarantee:
        // RescheduleDebrisCrossing never adds to or removes from _vessels.
        foreach (Vessel vessel in _vessels)
            RescheduleDebrisCrossing(vessel);
    }

    /// <summary>
    /// Puts every registered LANDED vessel parented to <paramref name="body"/>
    /// back ON that body's surface of record, and returns how many actually
    /// moved (Phase 13a, adversarial find <c>wf_0b509b36-4f3</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Invariant 9, additive.</b> A second public entry point on this
    /// completed-phase interface, added for the same reason
    /// <see cref="RepredictForBodyChange"/> was: <c>BodyStateController</c>
    /// can now change a body underneath vessels that are already sitting on
    /// it. <see cref="CelestialBody.SurfaceRadiusAt"/> is THE surface — the
    /// drawn ground and the touchdown ground both read it — so a crater
    /// appearing under a landed vessel leaves that vessel hovering at the
    /// pre-crater radius (the reference bolide digs ≈6 km, which is exactly
    /// how far above its own crater floor the demo's lander was left standing)
    /// until this runs. Nothing else on this class may write a landed seat;
    /// this is the one path, and <c>BodyStateController.AddCrater</c> is its
    /// one caller (direction BSC → SMC, never the reverse).
    /// </para>
    /// <para>
    /// The body-fixed DIRECTION is preserved bit-for-bit — a crater moves the
    /// ground up or down, it does not slide anything sideways — and so are
    /// <see cref="Vessel.TouchdownSpeed"/> and
    /// <see cref="Vessel.LandedBodyFixedOrientation"/>: those record what
    /// happened at touchdown and are not re-litigated by a later terrain
    /// edit. Only the radius changes.
    /// </para>
    /// <para>
    /// <b>Unconditional, not "only where the surface moved".</b> Every landed
    /// vessel on <paramref name="body"/> is re-seated on every call, and the
    /// return value is how many that was. A conditional version was tried and
    /// rejected: no skip predicate over this representation is exactly stable,
    /// because a seat stored as <c>direction * radius</c> does not renormalize
    /// back to the same <c>direction</c> bit-for-bit, so "skip if already
    /// seated" would fire or not fire on last-ulp luck — a worse property than
    /// simply doing the same deterministic thing every time. The practical
    /// cost is that a vessel far from a new crater is re-seated onto the
    /// unchanged surface under it, moving it by a fraction of a nanometre
    /// (measured ≈2.3e-10 m); it never moves by more than the surface did.
    /// </para>
    /// </remarks>
    /// <param name="body">The body whose surface changed. Vessels landed on
    /// any OTHER body are out of scope, and RAILS/PHYSICS vessels have no
    /// landed seat to move.</param>
    /// <returns>The number of LANDED vessels on <paramref name="body"/> that
    /// were re-seated.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
    public int ReseatLandedVessels(CelestialBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        int reseated = 0;
        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Landed || !ReferenceEquals(vessel.Parent, body))
                continue;
            Vec3d direction = vessel.LandedBodyFixedPosition.Normalized();
            // EnterLanded is the existing landed-state writer and it takes all
            // three fields at once, so feeding the vessel's OWN touchdown speed
            // and body-fixed pose straight back through it preserves them
            // bit-for-bit — no new Vessel mutator, no partial write.
            vessel.EnterLanded(
                direction * body.SurfaceRadiusAt(direction),
                vessel.TouchdownSpeed, vessel.LandedBodyFixedOrientation);
            reseated++;
        }
        return reseated;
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

    /// <summary>
    /// Predicts and (re)schedules <paramref name="vessel"/>'s next debris
    /// band ENTRY as an exact-tick event (design record §9.3, addendum
    /// §5.4/B16, acceptance pin (l)) — the debris analogue of
    /// <see cref="RescheduleTransition"/>'s atmosphere-entry scheduling,
    /// called from that exact method so it shares every hook point.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why elliptic vessels almost never schedule anything, and that is
    /// correct.</b> <see cref="VesselOverlapsField"/>'s elliptic branch is
    /// the STATIC interval [periapsis, apoapsis] — a property of the fixed
    /// conic that cannot become newly true by the vessel simply continuing
    /// to orbit. If it is already true, <see cref="ClampWarp"/> is already
    /// clamped and there is nothing to wait for (this method returns
    /// immediately below). If it is false, one of exactly two things holds
    /// — periapsis is beyond the field's <see cref="DebrisField.MaxRadius"/>
    /// (the orbit never dips that low), or apoapsis is short of the
    /// field's <see cref="DebrisField.MinRadius"/> (the orbit never climbs
    /// that high) — and BOTH are permanent facts about an unperturbed
    /// Kepler conic: no future tick makes either one cross. So for an
    /// elliptic vessel not already overlapping, EVERY field's
    /// <see cref="TrajectoryPredictor.NextRadiusCrossing"/> call below
    /// correctly returns null, and nothing is ever scheduled — proven, not
    /// merely observed, and exercised by the "no overlap ever" test.
    /// </para>
    /// <para>
    /// <b>Where a real crossing exists: hyperbolic flybys.</b> A hyperbolic
    /// orbit's radius decreases monotonically to periapsis and back out to
    /// infinity — a SINGLE inbound crossing of any threshold radius on the
    /// way in. A vessel currently outside a field it is about to fly
    /// through has a genuine future tick where
    /// <see cref="TrajectoryPredictor.NextRadiusCrossing"/> against the
    /// field's <see cref="DebrisField.MaxRadius"/> (the outer edge — the
    /// first one an inbound flyby reaches) returns a real answer, and that
    /// is the tick this method schedules a no-op event at, mirroring
    /// Phase 7's forced-entry shape exactly: <see cref="Advance"/>'s
    /// EXISTING step-splitting lands the clock precisely there, and the
    /// loop's OWN re-clamp-after-events step re-evaluates
    /// <see cref="ClampWarp"/> immediately afterward with fresh state —
    /// this event's entire job is forcing that landing, nothing more.
    /// </para>
    /// <para>
    /// Applied uniformly to both regimes (no elliptic/hyperbolic branch in
    /// this method itself) precisely because the elliptic case is proven
    /// to be a harmless no-op above — one code path, not two.
    /// </para>
    /// </remarks>
    private void RescheduleDebrisCrossing(Vessel vessel)
    {
        if (_debrisCrossingEvents.Remove(vessel, out SimEventHandle? old))
            Scheduler.Cancel(old);
        if (vessel.Mode != VesselMode.Rails || _debrisSource is not { } source)
            return;

        IReadOnlyList<DebrisField> fields = source();
        if (fields.Count == 0)
            return;

        foreach (DebrisField field in fields)
            if (VesselOverlapsField(vessel, field))
                return;   // already clamped by ClampWarp; nothing to wait for

        CelestialBody parent = vessel.Parent;
        OrbitalElements orbit = vessel.Orbit;
        // Current radius, computed once: the guard below needs it for BOTH
        // regimes (a hyperbolic vessel's "radial interval" already IS this
        // single value; an elliptic vessel's current radius is bounded
        // above by its apoapsis).
        double currentRadius = vessel.ParentRelativeState(_clock.CurrentSeconds).Position.Length;
        SimTime? earliest = null;
        foreach (DebrisField field in fields)
        {
            if (field.Particles.Count == 0 || !ReferenceEquals(field.Parent, parent))
                continue;
            // Guards a false positive in TrajectoryPredictor.NextRadiusCrossing
            // itself: given "not currently overlapping" (checked above), an
            // orbit whose CURRENT radius is already below the field's outer
            // edge is NOT approaching it from outside — it is either
            // entirely below the band's inner edge (an elliptic orbit whose
            // apoapsis never reaches MinRadius, proven un-crossable — see
            // this method's own remarks) or already past the band on the
            // inner side (hyperbolic). Either way NextRadiusCrossing would
            // report "already inside" (it only tests the ONE MaxRadius
            // threshold, blind to MinRadius) and hand back a bogus
            // immediate tick. Only a vessel currently AT OR BEYOND the
            // outer edge — genuinely approaching from outside — has a real
            // entry ahead of it.
            if (currentRadius < field.MaxRadius)
                continue;
            SimTime? crossing = TrajectoryPredictor.NextRadiusCrossing(
                parent, orbit, _clock, _clock.Now, field.MaxRadius);
            if (crossing is { } c && (earliest is not { } e || c.Ticks < e.Ticks))
                earliest = c;
        }
        if (earliest is not { } tick)
            return;
        if (tick.Ticks < _clock.TickCount)
            tick = _clock.Now;
        _debrisCrossingEvents[vessel] = Scheduler.Schedule(
            tick, $"Debris band entry: {vessel.Name}", () => OnDebrisCrossingEvent(vessel));
    }

    /// <summary>
    /// Fires at the exact tick <see cref="RescheduleDebrisCrossing"/>
    /// predicted. Registration-guarded no-op (Phase 8 precedent,
    /// <see cref="ExecuteManeuver"/>'s identical guard) — there is nothing
    /// left to DO once it passes: this event's only purpose is forcing
    /// <see cref="Advance"/>'s chunk boundary onto this exact tick, and the
    /// loop's own re-clamp-after-events step reads live orbit/field state
    /// fresh immediately afterward, so <see cref="ClampWarp"/> already
    /// reflects the crossing with no help from this handler.
    /// </summary>
    private void OnDebrisCrossingEvent(Vessel vessel)
    {
        _debrisCrossingEvents.Remove(vessel);
        if (!_vessels.Contains(vessel))
            return;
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
        // Takeoff inherits the body's rotation the same way it inherits ω × r:
        // ParentRelativeAttitude returns the co-rotating pose and the parent's
        // angular velocity while LANDED, and the frozen pose on rails.
        AttitudeState attitude = vessel.ParentRelativeAttitude(_clock.CurrentSeconds);
        vessel.EnterPhysics(state, attitude);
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
    /// Forces <paramref name="vessel"/> out from under its current parent
    /// into PHYSICS around <paramref name="newParent"/> — the orphaning
    /// operation a Phase 13b transaction commit runs when it removes a
    /// vessel's world, or otherwise changes its parent chain out from under
    /// it (design record §12, spec pin k). INTERNAL: there is no game-side
    /// caller — <c>BodyTransaction.Commit</c> (Task 6) is the only one, the
    /// same one-way BSC → SMC direction every other body-triggered vessel
    /// mutation already uses (<see cref="ReseatLandedVessels"/>,
    /// <see cref="RepredictForBodyChange"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately NOT a call to <see cref="SwitchToPhysics(Vessel)"/>: that
    /// method asserts registration and a not-already-physics precondition
    /// meant for a live, ordinary caller, and reasons about
    /// <see cref="Vessel.Parent"/> as today's still-legal SOI owner. During a
    /// commit, <paramref name="vessel"/>'s CURRENT <see cref="Vessel.Parent"/>
    /// may be a body the SAME transaction just removed — still reachable as
    /// an OBJECT (see below), but not something a live-caller-shaped guard
    /// should be reasoning about.
    /// </para>
    /// <para>
    /// <b>Continuity (pin k).</b> The vessel's absolute position and
    /// velocity — including LANDED's ω×r surface-velocity term — are
    /// conserved to 1e-9 relative across the call. The OLD absolute state is
    /// composed via <paramref name="vessel"/>'s OLD parent OBJECT chain: the
    /// same private <see cref="AbsoluteState(Vessel, double)"/> helper
    /// <see cref="Reparent"/> already trusts for an ordinary live SOI
    /// handoff, which walks <see cref="CelestialBody.Parent"/> pointers
    /// directly rather than looking the old parent up BY NAME in a
    /// <see cref="StarSystem"/>'s registry (which may no longer contain it).
    /// This is why a removed body still composes correctly here: removing a
    /// body from the system unlinks it from its OWN parent's
    /// <see cref="CelestialBody.Children"/> via
    /// <see cref="CelestialBody.DetachChildInternal"/>, which by design does
    /// NOT touch the removed body's own <see cref="CelestialBody.Parent"/> —
    /// see that method's doc comment. <paramref name="newParent"/>'s absolute
    /// state is read the ordinary public way
    /// (<see cref="CelestialBody.AbsoluteState"/>): it is the SURVIVING new
    /// SOI owner, untouched by whatever removed <paramref name="vessel"/>'s
    /// old one.
    /// </para>
    /// <para>
    /// Attitude is captured via <see cref="Vessel.ParentRelativeAttitude"/>
    /// BEFORE anything mutates — LANDED's co-rotating pose is only
    /// meaningful relative to the OLD parent and mode, both about to change.
    /// </para>
    /// <para>
    /// Entry is <see cref="Vessel.EnterPhysics(in OrbitalState, in AttitudeState)"/>
    /// (mode + attitude, and — per that method's own semantics — zeroes the
    /// atmospheric peaks the same way an ordinary physics entry does, while
    /// leaving <see cref="Vessel.TouchdownSpeed"/> untouched) followed by
    /// <see cref="Vessel.ReparentPhysics"/> (the exact mutator
    /// <see cref="Reparent"/> already uses for an ordinary PHYSICS-mode SOI
    /// handoff) to fix <see cref="Vessel.Parent"/> and restate the
    /// new-parent-relative position/velocity. Mode authority is forced to
    /// engine-managed (<see cref="Vessel.SetModeAuthority"/> true): the
    /// vessel did not ask for this move, so automatic switching may act on it
    /// again exactly as it would any other engine-initiated transition
    /// (round 7, §38). <see cref="RescheduleTransition"/> cancels whatever
    /// rails transition was pending — <paramref name="vessel"/> is now
    /// PHYSICS, so nothing new is scheduled, mirroring
    /// <see cref="SwitchToPhysics(Vessel, bool)"/>'s own last line.
    /// </para>
    /// </remarks>
    /// <param name="vessel">The vessel to orphan. Assumed already registered
    /// (an ordinary live vessel) — not re-validated the way a public,
    /// live-caller-facing method would.</param>
    /// <param name="newParent">The new SOI owner, already resolved by the
    /// caller (the commit walks the post-transaction hierarchy with the same
    /// predicate <see cref="UpdateSoiParent"/> uses internally).</param>
    /// <param name="cause">Free-text, forwarded by the caller to
    /// <see cref="BodyStateController.VesselOrphaned"/> — this method itself
    /// raises nothing; it only accepts the value so Task 6 has one fewer
    /// thing to plumb around this call.</param>
    internal void OrphanVessel(Vessel vessel, CelestialBody newParent, string cause)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        ArgumentNullException.ThrowIfNull(newParent);
        ArgumentNullException.ThrowIfNull(cause);

        double t = _clock.CurrentSeconds;

        // Attitude first: LANDED's co-rotating pose reads Parent.Rotation
        // and Mode, both about to change under this vessel.
        AttitudeState attitude = vessel.ParentRelativeAttitude(t);

        // Absolute state via the OLD parent OBJECT chain (see remarks above)
        // — reusing the exact composition Reparent() already trusts for a
        // live SOI handoff, never the StarSystem registry.
        OrbitalState vesselAbsolute = AbsoluteState(vessel, t);
        OrbitalState newParentAbsolute = newParent.AbsoluteState(t);
        var relative = new OrbitalState(
            vesselAbsolute.Position - newParentAbsolute.Position,
            vesselAbsolute.Velocity - newParentAbsolute.Velocity);

        // Order between these two mutators only matters for which existing
        // mutator gets reused for which field (EnterPhysics owns mode +
        // attitude + peak resets; ReparentPhysics owns Parent + position/
        // velocity) — swapping them would leave a single-tick window where
        // Parent and Mode briefly disagree, but that window is internal to
        // this call and invisible to any external observer, so it is not a
        // correctness constraint the way the attitude-capture ordering above
        // is.
        vessel.EnterPhysics(relative, attitude);
        vessel.ReparentPhysics(newParent, relative.Position, relative.Velocity);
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
    /// Pass-through to <see cref="Vessel.RefreshDisplayOrbitInternal"/> (13b
    /// hygiene, addendum B6): <c>BodyStateController.SetMass</c>'s one-way
    /// call direction (BSC → SMC, Invariant 7 extended) means it may never
    /// touch a <see cref="Vessel"/>'s internals directly, even for a
    /// same-mode display-only field write — this hop is the discipline, not
    /// <see cref="Vessel.RefreshDisplayOrbitInternal"/>'s own accessibility
    /// (which stays <c>internal</c>; nothing about its signature changed).
    /// No membership/mode checks: <see cref="BodyStateController"/> has
    /// already done everything relevant before calling this, the same
    /// stance <see cref="SetRailsOrbit"/> takes for its own vessel. Not
    /// public — unlike <see cref="SetRailsOrbit"/>, this is never a
    /// legitimate game operation on its own.
    /// </summary>
    internal void RefreshDisplayOrbitInternal(Vessel vessel, in OrbitalElements elements) =>
        vessel.RefreshDisplayOrbitInternal(elements);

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
    /// <param name="debrisProperties">Phase 10: the debris's own centre of mass
    /// and inertia tensor. Null (the default) makes it a point mass with no
    /// attitude, exactly as before. Either way the debris inherits the source's
    /// ORIENTATION and ANGULAR VELOCITY — both halves of a rigid body do. The
    /// ω × r velocity difference between the two new centres of mass is
    /// deliberately NOT modelled: the ratified Phase 8 stance is that the
    /// halves are coincident at the split tick, and a rotational velocity split
    /// would contradict a coincident position.</param>
    public Vessel Separate(
        Vessel source, string debrisName, double debrisMassKg,
        in Vec3d relativeSeparationVelocity,
        double debrisDragArea = 0.0, double debrisExhaustVelocity = 3000.0,
        MassProperties? debrisProperties = null)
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
        if (debrisProperties is { } rigid)
        {
            if (rigid.MassKg != debrisMassKg)
                throw new ArgumentException(
                    $"Debris mass properties say {rigid.MassKg} kg but debrisMassKg is " +
                    $"{debrisMassKg} kg; one vessel cannot have two masses.",
                    nameof(debrisProperties));
            if (rigid.InertiaAboutCom is { IsInvertible: false } singular)
                throw new ArgumentException(
                    $"Debris inertia tensor {singular} is singular.", nameof(debrisProperties));
            debris.SetRigidPropertiesInternal(rigid.CenterOfMass, rigid.InertiaAboutCom);
        }
        // PHYSICS before Register, so registration never predicts (and
        // schedules) a transition event from the placeholder elements. The
        // debris inherits the source's pose and spin — one rigid body split in
        // two keeps rotating as one until something acts on a half.
        debris.EnterPhysics(
            new OrbitalState(source.PhysicsPosition, debrisVelocity),
            new AttitudeState(source.Orientation, source.AngularVelocityBody));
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
    /// Sets mass, centre of mass and inertia tensor together (Phase 10) — the
    /// Phase 8 primitive widened to the full rigid body. Any mode,
    /// tick-boundary, policy-free in the same ratified sense: increases are
    /// allowed and propellant accounting stays game-side.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THIS is where semi-definite becomes definite. A non-null tensor must be
    /// invertible; a degenerate one — a rod of point masses, which has no
    /// inertia about the rod — is refused by name here rather than producing
    /// infinite angular acceleration inside the integrator. A null tensor is
    /// accepted and means the vessel does not rotate (decision 8).
    /// </para>
    /// <para>
    /// The engine NEVER scales the tensor as mass depletes (decision 1): it
    /// cannot know how the game's tanks drain, and a uniform scale would keep
    /// the centre of mass stationary, which is precisely the effect a builder
    /// wants to feel. A game that burns off most of its mass should call this
    /// again.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Invalid mass properties or
    /// exhaust velocity.</exception>
    /// <exception cref="InvalidOperationException">A singular tensor, or
    /// clearing the tensor on a vessel that has thrusters mounted (they would
    /// produce torque with nothing to resist it). Clearing it on a SPINNING
    /// vessel is allowed and zeroes the spin — a body with no rotational
    /// inertia cannot be rotating.</exception>
    public void SetMassProperties(Vessel vessel, in MassProperties properties,
        double? exhaustVelocity = null)
    {
        RequireRegistered(vessel);
        properties.Validate();
        if (exhaustVelocity is { } ve && (!double.IsFinite(ve) || ve <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity), ve,
                "Exhaust velocity must be finite and > 0.");
        if (properties.InertiaAboutCom is { } inertia)
        {
            if (!inertia.IsInvertible)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' was given a singular inertia tensor {inertia}: it has " +
                    "no inertia about at least one axis (a point mass, or a rod of point " +
                    "masses about the rod), so its angular acceleration is undefined. Give " +
                    "at least one part real extent.");
        }
        else if (vessel.Thrusters.Count > 0)
        {
            throw new InvalidOperationException(
                $"'{vessel.Name}' has {vessel.Thrusters.Count} mounted thruster(s); clearing " +
                "its inertia tensor would leave torque with nothing to resist it. Unmount " +
                "them first with SetThrusters([]).");
        }

        vessel.SetMassPropertiesInternal(properties.MassKg, exhaustVelocity);
        vessel.SetRigidPropertiesInternal(properties.CenterOfMass, properties.InertiaAboutCom);
    }

    /// <summary>
    /// Sets orientation and body-frame angular velocity outright (Phase 10) —
    /// scenario setup, and the only way to point a craft somewhere without
    /// torquing it there. Tick-boundary, like every chokepoint call.
    /// </summary>
    /// <remarks>The orientation is normalized on entry: a non-unit input is a
    /// composition artefact, not a mistake, so it is fixed rather than
    /// refused.</remarks>
    /// <remarks>LANDED: the pose is stored BODY-FIXED, so a craft repointed on
    /// the pad keeps turning with the ground and stays exact under any warp.
    /// The angular velocity of a landed vessel is the parent's, analytically,
    /// so a non-zero spin is refused rather than silently overwritten.</remarks>
    /// <exception cref="InvalidOperationException">The vessel has no inertia
    /// tensor — attitude is not simulated for it (decision 8) — or a non-zero
    /// spin was asked of a LANDED vessel.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Non-finite input, or an
    /// orientation of zero length.</exception>
    public void SetAttitude(Vessel vessel, in QuatD orientation, in Vec3d angularVelocityBody)
    {
        RequireRegistered(vessel);
        if (vessel.Inertia is null)
            throw new InvalidOperationException(
                $"'{vessel.Name}' has no inertia tensor, so it has no attitude to set. " +
                "Give it mass properties first (SetMassProperties).");
        if (!double.IsFinite(orientation.X) || !double.IsFinite(orientation.Y) ||
            !double.IsFinite(orientation.Z) || !double.IsFinite(orientation.W))
            throw new ArgumentOutOfRangeException(nameof(orientation), orientation.ToString(),
                "Orientation must be finite.");
        if (orientation.LengthSquared <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(orientation), orientation.ToString(),
                "Orientation must have non-zero length.");
        if (!double.IsFinite(angularVelocityBody.X) || !double.IsFinite(angularVelocityBody.Y) ||
            !double.IsFinite(angularVelocityBody.Z))
            throw new ArgumentOutOfRangeException(nameof(angularVelocityBody),
                angularVelocityBody.ToString(), "Angular velocity must be finite.");

        QuatD normalized = orientation.Normalized();
        if (vessel.Mode == VesselMode.Landed)
        {
            // Adversarial review, finding 2: this used to write only the
            // PHYSICS-side fields, which the LANDED read path never consults —
            // so pointing a rocket on the pad silently did nothing, and
            // takeoff carried the touchdown pose instead. LANDED keeps its
            // pose in the rotating frame, so convert into it exactly as
            // touchdown does.
            if (angularVelocityBody != Vec3d.Zero)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' is landed, so its angular velocity is the parent's " +
                    $"(ω × r comes for free); {angularVelocityBody} cannot be imposed on it. " +
                    "Pass Vec3d.Zero, or take off first with SwitchToPhysics.");
            vessel.SetLandedOrientationInternal(
                vessel.Parent.Rotation is { } rotation
                    ? rotation.OrientationAt(_clock.CurrentSeconds).Conjugate() * normalized
                    : normalized);
        }

        vessel.SetAttitudeInternal(normalized, angularVelocityBody);
    }

    /// <summary>
    /// Mounts (or replaces) a vessel's thrusters (Phase 10). A build-time act,
    /// like mass properties — per-tick throttling is
    /// <see cref="Vessel.SetThrottle"/>, and gimballing is a re-mount. Passing
    /// an empty list unmounts everything and restores the legacy single-vector
    /// thrust path.
    /// </summary>
    /// <exception cref="InvalidOperationException">The vessel's legacy
    /// <see cref="Vessel.ThrustNewtons"/> is non-zero (the two paths are
    /// mutually exclusive, decision 2), or it has no inertia tensor to torque.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A thruster fails
    /// <see cref="Thruster.Validate"/>.</exception>
    public void SetThrusters(Vessel vessel, IReadOnlyList<Thruster> thrusters)
    {
        RequireRegistered(vessel);
        ArgumentNullException.ThrowIfNull(thrusters);
        if (thrusters.Count > 0)
        {
            if (vessel.ThrustNewtons != 0.0)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' is commanding {vessel.ThrustNewtons} N through the legacy " +
                    "thrust path; it and mounted thrusters are mutually exclusive. Zero " +
                    "ThrustNewtons first.");
            if (vessel.Inertia is null)
                throw new InvalidOperationException(
                    $"'{vessel.Name}' has no inertia tensor, so an off-centre thruster would " +
                    "have nothing to torque. Give it mass properties first.");
            foreach (Thruster thruster in thrusters)
                thruster.Validate();
        }
        vessel.SetThrustersInternal(thrusters);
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
        // Mirrors the line above exactly (review fix round 1): a debris
        // crossing event left armed on a removed vessel is a live
        // Scheduler entry closing over an object nothing else references —
        // a GC leak, AND a phantom chunk boundary that throttles every
        // OTHER vessel's warp (Advance's step-splitting has no way to know
        // the event is meaningless) until it fires, which for a vessel on
        // an elliptic orbit that was still only "approaching" may never
        // happen at all.
        if (_debrisCrossingEvents.Remove(vessel, out SimEventHandle? pendingDebris))
            Scheduler.Cancel(pendingDebris);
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
