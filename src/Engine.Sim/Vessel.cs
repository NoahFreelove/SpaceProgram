using System;
using System.Collections.Generic;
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
    /// <summary>Bounded local-meter ground samples; empty retains point contact.</summary>
    public IReadOnlyList<Vec3d> GroundContactPoints { get; private set; } = Array.Empty<Vec3d>();
    internal double GroundContactExtent { get; private set; }
    internal void SetGroundContactPointsInternal(IReadOnlyList<Vec3d> points)
    {
        if (points.Count > 1024) throw new ArgumentOutOfRangeException(nameof(points));
        var copy = new Vec3d[points.Count]; double extent = 0;
        for (int i = 0; i < copy.Length; i++)
        {
            var p = points[i];
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z) || p.Length > 10000)
                throw new ArgumentOutOfRangeException(nameof(points), "Ground samples must be finite and within 10 km of the origin.");
            copy[i] = p; extent = Math.Max(extent, p.Length);
        }
        GroundContactPoints = Array.AsReadOnly(copy); GroundContactExtent = extent;
    }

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
    public string Name { get; internal set; }

    /// <summary>The body whose sphere of influence the vessel is in.
    /// Changes only via SOI handoff inside the mode controller.</summary>
    public CelestialBody Parent { get; private set; }

    /// <summary>Current propagation mode. Changes only via the chokepoint.</summary>
    public VesselMode Mode { get; private set; } = VesselMode.Rails;

    /// <summary>Nobody is flying this one: while it coasts on rails, a debris
    /// band across its orbit does not hold the whole world to
    /// <see cref="SimulationModeController.MaxDebrisWarpFactor"/>. Nothing
    /// strikes a craft on rails either way, so the flag changes how fast time
    /// may go by and no state. Set by the game each time; not saved.</summary>
    public bool Unattended { get; set; }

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
    /// <remarks>The legacy single-vector path. It and mounted
    /// <see cref="Thrusters"/> are MUTUALLY EXCLUSIVE (Phase 10 decision 2):
    /// setting a non-zero value on a vessel with thrusters throws rather than
    /// being silently ignored. Migration is one thruster at the centre of
    /// mass.</remarks>
    /// <exception cref="InvalidOperationException">Non-zero while thrusters
    /// are mounted.</exception>
    public double ThrustNewtons
    {
        get => _thrustNewtons;
        set
        {
            if (!double.IsFinite(value) || value < 0.0)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (value != 0.0 && _thrusters.Count > 0)
                throw new InvalidOperationException(
                    $"'{Name}' has {_thrusters.Count} mounted thruster(s); the legacy " +
                    "thrust command and thrusters are mutually exclusive. Throttle the " +
                    "thrusters instead, or unmount them with SetThrusters([]).");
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

    /// <summary>
    /// Collision radius, meters (Phase 13b, addendum B18) — the vessel's half
    /// of the swept debris narrowphase's contact test, which hits when the
    /// closest approach over an RK4 substep is under
    /// <c>CollisionRadius + particle.RadiusMeters</c> (design record §9.5).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ordinary vessels derive radius live from <see cref="DragArea"/> as
    /// sqrt(A/π); zero area gives zero extent. Phase 13d authored impactors
    /// instead carry an explicit radius independent of drag area. This
    /// internal scenario override round-trips in save v10 and does not add
    /// a public vessel-size mutator.
    /// </para>
    /// </remarks>
    public double CollisionRadius => ScenarioCollisionRadius ?? Math.Sqrt(DragArea / Math.PI);
    internal double? ScenarioCollisionRadius { get; private set; }
    internal void SetScenarioCollisionRadius(double? radius)
    {
        if (radius is { } value && (!double.IsFinite(value) || value <= 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        ScenarioCollisionRadius = radius;
    }

    private Vec3d? _centerOfPressure;

    /// <summary>
    /// Body-fixed centre of pressure, meters from the body-frame origin, or
    /// null (the default) to apply drag at the centre of mass exactly as
    /// Phase 7 does. When set, drag acts here and its offset from the centre of
    /// mass produces aerodynamic torque — what makes a capsule fly retrograde
    /// and a nose-heavy rocket flip (Phase 10 decision 3).
    /// </summary>
    /// <remarks>
    /// Game-supplied and publicly settable, like <see cref="DragArea"/>, which
    /// is the same kind of aerodynamic property. Only the TORQUE varies with
    /// attitude: <see cref="DragArea"/> stays the scalar Cd·A, so a capsule
    /// feels the same drag broadside as nose-on (stated simplification).
    /// Ignored on a vessel with no <see cref="Inertia"/> — nothing to torque.
    /// </remarks>
    public Vec3d? CenterOfPressure
    {
        get => _centerOfPressure;
        set
        {
            if (value is { } cop &&
                (!double.IsFinite(cop.X) || !double.IsFinite(cop.Y) || !double.IsFinite(cop.Z)))
                throw new ArgumentOutOfRangeException(nameof(value), cop.ToString(),
                    "Centre of pressure must be finite.");
            _centerOfPressure = value;
        }
    }

    private AerodynamicShape? _aerodynamics;

    /// <summary>
    /// Attitude-dependent aerodynamics, or null (the default) for the scalar
    /// <see cref="DragArea"/> model. When set it replaces the DragArea and
    /// <see cref="CenterOfPressure"/> force; DragArea still sizes
    /// <see cref="CollisionRadius"/>. Game-supplied like both of those, and
    /// likewise ignored on a vessel with no <see cref="Inertia"/>.
    /// </summary>
    public AerodynamicShape? Aerodynamics
    {
        get => _aerodynamics;
        set { value?.Validate(); _aerodynamics = value; }
    }

    private Vec3d _controlTorque;

    /// <summary>
    /// Commanded body-frame control torque, N·m — what RCS thrusters and
    /// reaction wheels produce. Applied as given: the engine does NOT cap it,
    /// because authority limits are game policy, the same ratified stance as
    /// propellant accounting (Phase 10 decision 4). A game builds SAS on top of
    /// this; the engine ships no controller.
    /// </summary>
    /// <remarks>Ignored on a vessel with no <see cref="Inertia"/>.</remarks>
    public Vec3d ControlTorque
    {
        get => _controlTorque;
        set
        {
            if (!double.IsFinite(value.X) || !double.IsFinite(value.Y) || !double.IsFinite(value.Z))
                throw new ArgumentOutOfRangeException(nameof(value), value.ToString(),
                    "Control torque must be finite.");
            _controlTorque = value;
        }
    }

    // ---- Phase 10: rigid-body state -------------------------------------

    /// <summary>Body-fixed offset from the body-frame origin to the centre of
    /// mass, meters. Default <see cref="Vec3d.Zero"/> — a point mass whose
    /// origin IS its centre. Set only through the chokepoint.</summary>
    /// <remarks><see cref="PhysicsPosition"/> is the position of the CENTRE OF
    /// MASS, so the body-frame origin sits at
    /// <c>PhysicsPosition − Orientation·CenterOfMass</c>. Placing the mesh
    /// there is the game's job; changing this offset moves the model relative
    /// to the trajectory, never the trajectory relative to the world.</remarks>
    public Vec3d CenterOfMass { get; private set; }

    /// <summary>
    /// Inertia tensor about <see cref="CenterOfMass"/>, body frame, or NULL
    /// when the game has not given this vessel rotational inertia.
    /// </summary>
    /// <remarks>
    /// Null is the default and means ATTITUDE IS NOT SIMULATED: orientation
    /// stays constant, angular velocity stays zero, and the integrator's
    /// rotational branch is never entered — which is why every pre-Phase-10
    /// vessel keeps bit-identical behaviour by construction rather than merely
    /// by test (Phase 10 decision 8).
    /// </remarks>
    public InertiaTensor? Inertia { get; private set; }

    private readonly List<Thruster> _thrusters = [];

    /// <summary>Mounted thrusters, in mount order. Empty by default. Mounting
    /// is a build-time act through the chokepoint; per-tick throttling is
    /// <see cref="SetThrottle"/>.</summary>
    public IReadOnlyList<Thruster> Thrusters => _thrusters;

    /// <summary>Allocation-free view for the integrator. Valid only between
    /// mounts — the chokepoint is the only thing that re-mounts, and it never
    /// does so mid-integration.</summary>
    internal ReadOnlySpan<Thruster> ThrusterSpan =>
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_thrusters);

    /// <summary>Orientation of the body frame in the parent's inertial frame.
    /// Advances only in PHYSICS; frozen on rails; analytic (co-rotating) while
    /// LANDED — read it through <see cref="ParentRelativeAttitude"/>, which
    /// applies those rules.</summary>
    public QuatD Orientation { get; private set; } = QuatD.Identity;

    /// <summary>ω in the BODY frame, rad/s — the frame Euler's equations work
    /// in. Meaningful as stored only in PHYSICS; see
    /// <see cref="ParentRelativeAttitude"/>.</summary>
    public Vec3d AngularVelocityBody { get; private set; }

    /// <summary>Orientation at the PREVIOUS tick — the other endpoint for
    /// render interpolation, mirroring
    /// <see cref="PreviousPhysicsPosition"/>.</summary>
    public QuatD PreviousOrientation { get; private set; } = QuatD.Identity;

    /// <summary>Body-fixed orientation while <see cref="Mode"/> is
    /// <see cref="VesselMode.Landed"/>: the pose frozen into the parent's
    /// rotating frame at touchdown, exactly as
    /// <see cref="LandedBodyFixedPosition"/> freezes the position.</summary>
    public QuatD LandedBodyFixedOrientation { get; private set; } = QuatD.Identity;

    /// <summary>
    /// Total commanded thrust, N, across BOTH paths: the legacy scalar, or the
    /// sum over throttled thrusters when any are mounted. Round 7's automatic
    /// switching reads THIS, not <see cref="ThrustNewtons"/>, so a vessel
    /// burning on thrusters still implies PHYSICS and still blocks the
    /// automatic return to rails.
    /// </summary>
    public double CommandedThrustNewtons
    {
        get
        {
            if (_thrusters.Count == 0)
                return _thrustNewtons;
            double total = 0.0;
            foreach (Thruster thruster in _thrusters)
                total += thruster.ThrustNewtons;
            return total;
        }
    }

    /// <summary>
    /// Per-tick throttle command for mounted thruster <paramref name="index"/>.
    /// Public like <see cref="ThrustNewtons"/>: it is a command, not a state
    /// mutation.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Index out of range, or
    /// throttle non-finite or outside [0, 1] — validated, never silently
    /// clamped.</exception>
    public void SetThrottle(int index, double throttle)
    {
        if (index < 0 || index >= _thrusters.Count)
            throw new ArgumentOutOfRangeException(nameof(index), index,
                $"'{Name}' has {_thrusters.Count} mounted thruster(s).");
        if (!double.IsFinite(throttle) || throttle < 0.0 || throttle > 1.0)
            throw new ArgumentOutOfRangeException(nameof(throttle), throttle,
                "Throttle must be within [0, 1].");
        _thrusters[index] = _thrusters[index] with { Throttle = throttle };
    }

    /// <summary>Body-fixed surface position while <see cref="Mode"/> is
    /// <see cref="VesselMode.Landed"/> (Phase 7). Set only via the
    /// chokepoint at touchdown.</summary>
    public Vec3d LandedBodyFixedPosition { get; private set; }

    /// <summary>Air-relative impact speed recorded at the most recent
    /// touchdown, m/s. The engine never destroys vessels — whether this
    /// speed was survivable is a game rule (Phase 7 design record).</summary>
    public double TouchdownSpeed { get; private set; }

    /// <summary>What a LANDED vessel lies on when that is not the ground: a
    /// spent stage, another craft. Empty for one on the ground and in every
    /// other mode. Set only by <see cref="SimulationModeController.SettleOn"/>,
    /// which says what becomes of it.</summary>
    public IReadOnlyList<Vessel> RestsOn { get; private set; } = [];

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

    /// <summary>
    /// Attitude at a given time, with the same mode semantics as
    /// <see cref="ParentRelativeState"/> (Phase 10).
    /// </summary>
    /// <remarks>
    /// <para>
    /// RAILS: frozen. Rails is an analytic conic and torque-free rotation of an
    /// asymmetric body has no closed form, so orientation is held constant and
    /// angular velocity is preserved as a VALUE — a vessel that goes on rails
    /// spinning comes back spinning (decision 6). Said out loud rather than
    /// pretending the engine tumbles a rails vessel correctly.
    /// </para>
    /// <para>
    /// LANDED: analytic. The body-fixed pose carried by the parent's spin, at
    /// the parent's angular velocity — a rocket on the pad turns with the
    /// planet. Exact at any warp, the attitude analogue of the ratified ω × r
    /// surface-velocity rule (decision 7).
    /// </para>
    /// <para>
    /// PHYSICS: the integrated state at the current tick;
    /// <paramref name="timeSeconds"/> is ignored by design, exactly as in
    /// <see cref="ParentRelativeState"/>. Use
    /// <see cref="InterpolatedAttitude"/> for rendering.
    /// </para>
    /// </remarks>
    public AttitudeState ParentRelativeAttitude(double timeSeconds) =>
        Inertia is null
            // No rotational inertia means attitude is not simulated at all
            // (decision 8) — not "simulated and happening to be identity". A
            // point-mass vessel reports the identity pose in every mode,
            // including LANDED, so nothing about it can silently start
            // rotating.
            ? AttitudeState.Identity
            : Mode switch
            {
                VesselMode.Landed when Parent.Rotation is { } rotation =>
                    LandedAttitude(rotation, timeSeconds),
                VesselMode.Landed => new AttitudeState(LandedBodyFixedOrientation, Vec3d.Zero),
                _ => new AttitudeState(Orientation, AngularVelocityBody),
            };

    private AttitudeState LandedAttitude(in BodyRotation rotation, double timeSeconds)
    {
        QuatD orientation = rotation.OrientationAt(timeSeconds) * LandedBodyFixedOrientation;
        // The parent's ω is an inertial-frame vector; Euler's equations and
        // every stored angular velocity here are body-frame, so express it in
        // the vessel's frame.
        Vec3d angularVelocityBody = orientation.Conjugate().Rotate(rotation.AngularVelocity);
        return new AttitudeState(orientation, angularVelocityBody);
    }

    /// <summary>Render-side helper: parent-relative position blended between
    /// the previous and current tick (physics mode).</summary>
    public Vec3d InterpolatedPhysicsPosition(double alpha) =>
        Vec3d.Lerp(PreviousPhysicsPosition, PhysicsPosition, alpha);

    /// <summary>Render-side helper: orientation slerped between the previous
    /// and current tick, angular velocity taken at the current tick (it is not
    /// what gets drawn). Pairs with
    /// <see cref="InterpolatedPhysicsPosition"/>.</summary>
    public AttitudeState InterpolatedAttitude(double alpha) =>
        new(QuatD.Slerp(PreviousOrientation, Orientation, alpha), AngularVelocityBody);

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

    internal void EnterPhysics(in OrbitalState state) =>
        EnterPhysics(state, new AttitudeState(Orientation, AngularVelocityBody));

    /// <summary>Physics entry carrying an explicit attitude — takeoff hands in
    /// the co-rotating pose, save/load hands in the stored one, and rails entry
    /// hands in the frozen one (which is what the overload above passes).</summary>
    internal void EnterPhysics(in OrbitalState state, in AttitudeState attitude)
    {
        PhysicsPosition = state.Position;
        PhysicsVelocity = state.Velocity;
        PreviousPhysicsPosition = state.Position;
        AttitudeState entering = Admissible(attitude);
        Orientation = entering.Orientation;
        PreviousOrientation = entering.Orientation;
        AngularVelocityBody = entering.AngularVelocityBody;
        PeakDynamicPressure = 0.0;
        PeakHeatFluxProxy = 0.0;
        Mode = VesselMode.Physics;
        RestsOn = [];
    }

    internal void EnterRails(in OrbitalElements elements)
    {
        Orbit = elements;
        Mode = VesselMode.Rails;
        RestsOn = [];
    }

    internal void EnterLanded(in Vec3d bodyFixedPosition, double touchdownSpeed)
        => EnterLanded(bodyFixedPosition, touchdownSpeed, QuatD.Identity);

    internal void EnterLanded(
        in Vec3d bodyFixedPosition, double touchdownSpeed, in QuatD bodyFixedOrientation)
    {
        LandedBodyFixedPosition = bodyFixedPosition;
        LandedBodyFixedOrientation = bodyFixedOrientation;
        TouchdownSpeed = touchdownSpeed;
        Mode = VesselMode.Landed;
        RestsOn = [];
    }

    /// <summary>Follows <see cref="EnterLanded(in Vec3d, double, in QuatD)"/>, which puts it on the ground.</summary>
    internal void RestOnInternal(IEnumerable<Vessel> supports) => RestsOn = [.. supports];

    /// <summary>Moves a landed vessel without asking the ground.</summary>
    internal void MoveLandedInternal(in Vec3d bodyFixedPosition) => LandedBodyFixedPosition = bodyFixedPosition;

    internal void StepPhysics(in Vec3d position, in Vec3d velocity, double mass)
    {
        PreviousPhysicsPosition = PhysicsPosition;
        PhysicsPosition = position;
        PhysicsVelocity = velocity;
        MassKg = mass;
    }

    /// <summary>The rigid step: linear state plus attitude, committed together
    /// so the two can never land on different ticks.</summary>
    internal void StepPhysics(
        in Vec3d position, in Vec3d velocity, double mass, in AttitudeState attitude)
    {
        StepPhysics(position, velocity, mass);
        PreviousOrientation = Orientation;
        Orientation = attitude.Orientation;
        AngularVelocityBody = attitude.AngularVelocityBody;
    }

    internal void ReparentRails(CelestialBody newParent, in OrbitalElements newElements)
    {
        Parent = newParent;
        Orbit = newElements;
    }

    /// <summary>
    /// Rewrites ONLY <see cref="Orbit"/> — <see cref="Mode"/>, the physics
    /// state (<see cref="PhysicsPosition"/>/<see cref="PhysicsVelocity"/>),
    /// and the landed state (<see cref="LandedBodyFixedPosition"/>/
    /// <see cref="TouchdownSpeed"/>/<see cref="LandedBodyFixedOrientation"/>)
    /// are all untouched (13b hygiene, addendum B6, post-ratification —
    /// flagged in the task report). <see cref="Orbit"/> is authoritative
    /// only in RAILS; in PHYSICS and LANDED it is display/save state that
    /// nonetheless carries a μ, kept in step with the parent's current one
    /// by <see cref="BodyStateController.SetMass"/> — reached only through
    /// <see cref="SimulationModeController.RefreshDisplayOrbitInternal(Vessel, in OrbitalElements)"/>,
    /// never directly: <c>BodyStateController</c>'s call direction is
    /// one-way into the vessel chokepoint (Invariant 7), the same rule
    /// <see cref="SimulationModeController.SetRailsOrbit"/> already keeps
    /// for a RAILS vessel's elements. Before this mutator existed, a PHYSICS or
    /// LANDED vessel's <see cref="Orbit"/> kept whatever μ was frozen at
    /// mode entry until the NEXT save/load — <c>OrbitDto.ToElements</c>
    /// always applies the parent's CURRENT μ, so a reload silently rewrote
    /// the displayed elements out from under a live session (the 13a-ledgered
    /// 9% <c>Period</c> jump). Not <see cref="EnterPhysics"/> or
    /// <see cref="EnterLanded"/> — those are mode transitions; this is a
    /// same-mode field update, the same shape as
    /// <see cref="SetAttitudeInternal"/> or <see cref="SetLandedOrientationInternal"/>
    /// below.
    /// </summary>
    internal void RefreshDisplayOrbitInternal(in OrbitalElements elements) => Orbit = elements;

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

    /// <summary>Moves the tracked point of a rigid body; both interpolation ends move so the craft does not appear to jump.</summary>
    internal void ShiftInternal(in Vec3d offset, in Vec3d previousOffset, in Vec3d velocity)
    {
        PhysicsPosition += offset;
        PreviousPhysicsPosition += previousOffset;
        PhysicsVelocity += velocity;
    }

    /// <summary>Impulse at a parent-relative point plus a free twist, both in parent-inertial axes. Without a tensor only
    /// the linear part has an effect.</summary>
    internal void ApplyImpulseInternal(in Vec3d impulse, in Vec3d point, in Vec3d twist)
    {
        PhysicsVelocity += impulse / MassKg;
        if (Inertia is { } inertia)
            AngularVelocityBody += inertia.Solve(Orientation.Conjugate().Rotate(Vec3d.Cross(point - PhysicsPosition, impulse) + twist));
    }

    /// <summary>Angular momentum about the vessel's own centre of mass, parent-inertial axes.</summary>
    internal Vec3d SpinMomentum() => Inertia is { } inertia ? Orientation.Rotate(inertia.Multiply(AngularVelocityBody)) : Vec3d.Zero;

    internal void SetSpinInternal(in Vec3d angularVelocityBody) => AngularVelocityBody = Inertia is null ? Vec3d.Zero : angularVelocityBody;

    internal void SetMassPropertiesInternal(double massKg, double? exhaustVelocity)
    {
        MassKg = massKg;
        if (exhaustVelocity is { } ve)
            ExhaustVelocity = ve;
    }

    // ---- Phase 10 chokepoint-only mutators ------------------------------

    /// <summary>The rigid half of a mass-properties update: centre of mass and
    /// inertia tensor. Mass and vₑ still go through
    /// <see cref="SetMassPropertiesInternal"/> — the engine never scales the
    /// tensor as mass depletes (decision 1), so these are genuinely separate
    /// acts.</summary>
    internal void SetRigidPropertiesInternal(in Vec3d centerOfMass, in InertiaTensor? inertia)
    {
        CenterOfMass = centerOfMass;
        Inertia = inertia;
        if (inertia is null)
        {
            // Clearing the tensor clears the whole attitude, pose included —
            // not just the spin. ParentRelativeAttitude already reports
            // AttitudeState.Identity for a tensor-less vessel in every mode,
            // so leaving a pose in the field made it unobservable state that
            // SaveGame nonetheless wrote out, and save→load→save stopped being
            // byte-identical (adversarial review, finding 1).
            AttitudeState entering = Admissible(default);
            Orientation = entering.Orientation;
            PreviousOrientation = entering.Orientation;
            AngularVelocityBody = entering.AngularVelocityBody;
        }
    }

    /// <summary>Decision 8 in ONE place: a vessel with no rotational inertia
    /// has no attitude — identity pose, zero spin — whatever a caller hands
    /// in. Every write path routes through here, so no entry (separation from
    /// a spinning source, a save file, a mass-property change) can leave a
    /// tensor-less vessel holding an attitude that
    /// <see cref="ParentRelativeAttitude"/> would refuse to report.</summary>
    private AttitudeState Admissible(in AttitudeState attitude) =>
        Inertia is null ? AttitudeState.Identity : attitude;

    internal void SetThrustersInternal(IReadOnlyList<Thruster> thrusters)
    {
        _thrusters.Clear();
        _thrusters.AddRange(thrusters);
    }

    internal void SetAttitudeInternal(in QuatD orientation, in Vec3d angularVelocityBody)
    {
        AttitudeState entering = Admissible(new AttitudeState(orientation, angularVelocityBody));
        Orientation = entering.Orientation;
        PreviousOrientation = entering.Orientation;
        AngularVelocityBody = entering.AngularVelocityBody;
    }

    /// <summary>Writes the LANDED body-fixed pose: what
    /// <see cref="SimulationModeController.SetAttitude"/> repoints a craft on
    /// the ground with, and the save-load restore path for schema v6,
    /// alongside <see cref="EnterLanded"/>.</summary>
    internal void SetLandedOrientationInternal(in QuatD bodyFixedOrientation) =>
        LandedBodyFixedOrientation = bodyFixedOrientation;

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
