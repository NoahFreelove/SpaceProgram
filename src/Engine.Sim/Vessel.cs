using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Which propagation regime a vessel is in (Invariant 7).</summary>
public enum VesselMode
{
    /// <summary>Analytic Kepler propagation — valid at any warp.</summary>
    Rails,

    /// <summary>RK4-integrated — warp-limited, thrust-capable.</summary>
    Physics,

    /// <summary>On the surface, fixed in the parent's rotating frame —
    /// analytic like rails, valid at any warp (Phase 7).</summary>
    Landed,
}

/// <summary>
/// A vessel: rails elements OR integrated physics state, always relative to
/// the current SOI parent (Invariant 3). ALL mode/parent mutation happens
/// inside <see cref="SimulationModeController"/> (Invariant 7) — the
/// mutators here are <c>internal</c> so no game code can bypass the
/// chokepoint; from outside this assembly the vessel is read-only except
/// for the thrust command.
/// </summary>
public sealed class Vessel
{
    public Vessel(
        string name, CelestialBody parent, OrbitalElements orbit,
        double massKg = 1000.0, double exhaustVelocity = 3000.0)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Vessel needs a name.", nameof(name));
        if (!double.IsFinite(massKg) || massKg <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(massKg));
        if (!double.IsFinite(exhaustVelocity) || exhaustVelocity <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity));
        orbit.Validate();
        if (orbit.GravitationalParameter != parent.GravitationalParameter)
            throw new ArgumentException(
                $"Orbit mu {orbit.GravitationalParameter} does not match parent " +
                $"'{parent.Name}' mu {parent.GravitationalParameter}.", nameof(orbit));

        Name = name;
        Parent = parent;
        Orbit = orbit;
        MassKg = massKg;
        ExhaustVelocity = exhaustVelocity;
        ThrustDirection = Vec3d.UnitX;
    }

    /// <summary>Display name.</summary>
    public string Name { get; }

    /// <summary>The body whose sphere of influence the vessel is in.
    /// Changes only via SOI handoff inside the mode controller.</summary>
    public CelestialBody Parent { get; private set; }

    /// <summary>Current propagation mode. Changes only via the chokepoint.</summary>
    public VesselMode Mode { get; private set; } = VesselMode.Rails;

    /// <summary>Rails elements around <see cref="Parent"/>. Meaningful only
    /// in <see cref="VesselMode.Rails"/>.</summary>
    public OrbitalElements Orbit { get; private set; }

    /// <summary>Parent-relative position at the current tick, meters.
    /// Meaningful only in <see cref="VesselMode.Physics"/>.</summary>
    public Vec3d PhysicsPosition { get; private set; }

    /// <summary>Parent-relative velocity at the current tick, m/s.
    /// Meaningful only in <see cref="VesselMode.Physics"/>.</summary>
    public Vec3d PhysicsVelocity { get; private set; }

    /// <summary>Parent-relative position at the PREVIOUS tick — the other
    /// endpoint for render interpolation in physics mode.</summary>
    public Vec3d PreviousPhysicsPosition { get; private set; }

    /// <summary>Current mass, kg. Depletes while thrusting (ṁ = −T/vₑ);
    /// mutable outright only via the chokepoint's
    /// <c>SetMassProperties</c> / <c>Separate</c> (Phase 8).</summary>
    public double MassKg { get; private set; }

    /// <summary>Effective exhaust velocity vₑ, m/s. Changes only via the
    /// chokepoint's <c>SetMassProperties</c> (Phase 8 — engine swaps are a
    /// staging concern; the public surface stays get-only).</summary>
    public double ExhaustVelocity { get; private set; }

    private double _thrustNewtons;

    /// <summary>Thrust command: magnitude, N, ≥ 0. The game sets this (and
    /// <see cref="ThrustDirection"/>) before ticks; it is the ONLY sim input
    /// a vessel takes from outside.</summary>
    public double ThrustNewtons
    {
        get => _thrustNewtons;
        set
        {
            if (!double.IsFinite(value) || value < 0.0)
                throw new ArgumentOutOfRangeException(nameof(value));
            _thrustNewtons = value;
        }
    }

    /// <summary>Thrust command: unit direction in the parent's inertial
    /// frame. Held constant within each tick.</summary>
    public Vec3d ThrustDirection { get; set; }

    private double _dragArea;

    /// <summary>Cd·A product, m², ≥ 0 (Phase 7). Game-supplied like the
    /// thrust command; 0 (the default) means the vessel feels no drag.</summary>
    public double DragArea
    {
        get => _dragArea;
        set
        {
            if (!double.IsFinite(value) || value < 0.0)
                throw new ArgumentOutOfRangeException(nameof(value));
            _dragArea = value;
        }
    }

    /// <summary>Body-fixed surface position while <see cref="Mode"/> is
    /// <see cref="VesselMode.Landed"/> (Phase 7). Set only via the
    /// chokepoint at touchdown.</summary>
    public Vec3d LandedBodyFixedPosition { get; private set; }

    /// <summary>Air-relative impact speed recorded at the most recent
    /// touchdown, m/s. The engine never destroys vessels — whether this
    /// speed was survivable is a game rule (Phase 7 design record).</summary>
    public double TouchdownSpeed { get; private set; }

    /// <summary>Peak dynamic pressure q = ½·ρ·v², Pa, seen since this
    /// vessel last entered PHYSICS mode (Phase 8). Updated per RK4 substep
    /// while inside an atmosphere — independent of <see cref="DragArea"/>,
    /// mirroring the uniform forced-entry rule — so 4× warp cannot skip a
    /// between-frame peak. Zeroed on physics entry; frozen on mode exit
    /// for post-mortem reads. Whether the peak was survivable is a game
    /// rule, same stance as <see cref="TouchdownSpeed"/>.</summary>
    public double PeakDynamicPressure { get; private set; }

    /// <summary>Peak stagnation heat-flux proxy √ρ·v³ (PRECISION.md §24
    /// units) seen since the last physics entry (Phase 8). Same update,
    /// zeroing, and freezing rules as <see cref="PeakDynamicPressure"/>.</summary>
    public double PeakHeatFluxProxy { get; private set; }

    /// <summary>
    /// Parent-relative state. Rails: analytic evaluation at
    /// <paramref name="timeSeconds"/> (any time, any warp). Landed:
    /// analytic too — the body-fixed point rotated by the parent's spin,
    /// moving at ω × r. Physics: the integrated state, which exists ONLY at
    /// the current tick — <paramref name="timeSeconds"/> is ignored there
    /// by design; use <see cref="InterpolatedPhysicsPosition"/> for
    /// rendering.
    /// </summary>
    public OrbitalState ParentRelativeState(double timeSeconds) =>
        Mode switch
        {
            VesselMode.Rails => OrbitalMechanics.ToStateVectors(Orbit, timeSeconds),
            VesselMode.Landed when Parent.Rotation is { } rotation =>
                LandedState(rotation, timeSeconds),
            VesselMode.Landed =>
                new OrbitalState(LandedBodyFixedPosition, Vec3d.Zero),
            _ => new OrbitalState(PhysicsPosition, PhysicsVelocity),
        };

    private OrbitalState LandedState(in BodyRotation rotation, double timeSeconds)
    {
        Vec3d position = rotation.ToParentRelative(LandedBodyFixedPosition, timeSeconds);
        return new OrbitalState(position, rotation.SurfaceVelocityAt(position));
    }

    /// <summary>Render-side helper: parent-relative position blended between
    /// the previous and current tick (physics mode).</summary>
    public Vec3d InterpolatedPhysicsPosition(double alpha) =>
        Vec3d.Lerp(PreviousPhysicsPosition, PhysicsPosition, alpha);

    /// <summary>Absolute (root-centered) position, composed on demand
    /// (Invariant 3).</summary>
    public Vec3d AbsolutePosition(double timeSeconds) =>
        Parent.AbsolutePosition(timeSeconds) + ParentRelativeState(timeSeconds).Position;

    // ---- chokepoint-only mutators (Invariant 7) -------------------------

    /// <summary>
    /// Whether the ENGINE owns this vessel's mode (round 7, §38). True by
    /// default and for every engine-initiated transition; an explicit
    /// <see cref="SimulationModeController.SwitchToPhysics"/> clears it — the
    /// caller asked for physics, so the engine will not take it away again.
    /// <see cref="SimulationModeController.SwitchToRails"/> hands ownership
    /// back. Saved, so a reload cannot change who owns what.
    /// </summary>
    public bool ModeIsEngineManaged { get; private set; } = true;

    internal void SetModeAuthority(bool engineManaged) => ModeIsEngineManaged = engineManaged;

    internal void EnterPhysics(in OrbitalState state)
    {
        PhysicsPosition = state.Position;
        PhysicsVelocity = state.Velocity;
        PreviousPhysicsPosition = state.Position;
        PeakDynamicPressure = 0.0;
        PeakHeatFluxProxy = 0.0;
        Mode = VesselMode.Physics;
    }

    internal void EnterRails(in OrbitalElements elements)
    {
        Orbit = elements;
        Mode = VesselMode.Rails;
    }

    internal void EnterLanded(in Vec3d bodyFixedPosition, double touchdownSpeed)
    {
        LandedBodyFixedPosition = bodyFixedPosition;
        TouchdownSpeed = touchdownSpeed;
        Mode = VesselMode.Landed;
    }

    internal void StepPhysics(in Vec3d position, in Vec3d velocity, double mass)
    {
        PreviousPhysicsPosition = PhysicsPosition;
        PhysicsPosition = position;
        PhysicsVelocity = velocity;
        MassKg = mass;
    }

    internal void ReparentRails(CelestialBody newParent, in OrbitalElements newElements)
    {
        Parent = newParent;
        Orbit = newElements;
    }

    internal void ReparentPhysics(CelestialBody newParent, in Vec3d position, in Vec3d velocity)
    {
        Parent = newParent;
        PhysicsPosition = position;
        PreviousPhysicsPosition = position;
        PhysicsVelocity = velocity;
    }

    // ---- Phase 8 chokepoint-only mutators -------------------------------

    /// <summary>Separation recoil on the remaining stage: new velocity and
    /// mass, position untouched (the halves are coincident at the split
    /// tick). NOT EnterPhysics — the source stays in PHYSICS and its
    /// atmospheric peaks survive the split.</summary>
    internal void ApplySeparationImpulse(in Vec3d velocity, double massKg)
    {
        PhysicsVelocity = velocity;
        MassKg = massKg;
    }

    internal void SetMassPropertiesInternal(double massKg, double? exhaustVelocity)
    {
        MassKg = massKg;
        if (exhaustVelocity is { } ve)
            ExhaustVelocity = ve;
    }

    /// <summary>Folds one substep's atmospheric readouts into the running
    /// peaks (monotone max — order-independent within a chunk).</summary>
    internal void RecordAtmosphericPeaks(double dynamicPressure, double heatFluxProxy)
    {
        if (dynamicPressure > PeakDynamicPressure)
            PeakDynamicPressure = dynamicPressure;
        if (heatFluxProxy > PeakHeatFluxProxy)
            PeakHeatFluxProxy = heatFluxProxy;
    }

    /// <summary>Save-load restore of frozen peaks (schema v3). Called after
    /// the mode is established — EnterPhysics zeroes them first.</summary>
    internal void RestorePeaks(double dynamicPressure, double heatFluxProxy)
    {
        PeakDynamicPressure = dynamicPressure;
        PeakHeatFluxProxy = heatFluxProxy;
    }
}
