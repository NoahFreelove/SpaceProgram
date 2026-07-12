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
/// <see cref="MaxPhysicsWarpFactor"/> (4x — each warp multiple costs one
/// full RK4 substep of dt per tick, and 4 substeps/tick at 50 ticks/s is
/// the budget we accept; beyond that, put the vessel on rails). Rails
/// vessels are untouched by Advance — they are pure functions of time.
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

    public SimulationModeController(SimClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>Physics-mode warp ceiling (PRECISION.md §16).</summary>
    public const long MaxPhysicsWarpFactor = 4;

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

    /// <summary>Adds a vessel to the managed set.</summary>
    public void Register(Vessel vessel)
    {
        ArgumentNullException.ThrowIfNull(vessel);
        if (_vessels.Contains(vessel))
            throw new ArgumentException($"Vessel '{vessel.Name}' already registered.");
        _vessels.Add(vessel);
    }

    /// <summary>The warp factor <see cref="Advance"/> would actually apply.</summary>
    public long ClampWarp(long requestedWarpFactor) =>
        AnyPhysicsVessel
            ? Math.Min(requestedWarpFactor, MaxPhysicsWarpFactor)
            : requestedWarpFactor;

    /// <summary>
    /// One fixed step of the whole simulation: clamps warp, advances the
    /// clock by that many ticks, integrates every physics vessel with one
    /// RK4 substep of dt per tick, then runs SOI-transition checks for all
    /// vessels. Returns the applied warp factor.
    /// </summary>
    public long Advance(long requestedWarpFactor)
    {
        if (requestedWarpFactor < 1)
            throw new ArgumentOutOfRangeException(nameof(requestedWarpFactor));

        long applied = ClampWarp(requestedWarpFactor);
        _clock.Advance(applied);
        double dt = _clock.FixedDeltaTime;

        foreach (Vessel vessel in _vessels)
        {
            if (vessel.Mode != VesselMode.Physics)
                continue;
            var state = new PhysicsIntegrator.PhysicsState(
                vessel.PhysicsPosition, vessel.PhysicsVelocity, vessel.MassKg);
            for (long i = 0; i < applied; i++)
                state = PhysicsIntegrator.Step(
                    state, vessel.Parent.GravitationalParameter,
                    vessel.ThrustDirection, vessel.ThrustNewtons, vessel.ExhaustVelocity, dt);
            vessel.StepPhysics(state.Position, state.Velocity, state.Mass);
        }

        foreach (Vessel vessel in _vessels)
            UpdateSoiParent(vessel);
        return applied;
    }

    /// <summary>Rails → physics: evaluate the elements at the current tick,
    /// activate integration (Invariant 7 transition A).</summary>
    public void SwitchToPhysics(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Physics)
            throw new InvalidOperationException($"'{vessel.Name}' is already in physics mode.");
        OrbitalState state = OrbitalMechanics.ToStateVectors(vessel.Orbit, _clock.CurrentSeconds);
        vessel.EnterPhysics(state);
    }

    /// <summary>Physics → rails: recover elements from the integrated state
    /// at the current tick (Invariant 7 transition B). Throws if the state
    /// is in the unsupported parabolic band.</summary>
    public void SwitchToRails(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (vessel.Mode == VesselMode.Rails)
            throw new InvalidOperationException($"'{vessel.Name}' is already on rails.");
        OrbitalElements elements = OrbitalMechanics.FromStateVectors(
            vessel.PhysicsPosition, vessel.PhysicsVelocity,
            vessel.Parent.GravitationalParameter, _clock.CurrentSeconds);
        vessel.EnterRails(elements);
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
                return changed;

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
