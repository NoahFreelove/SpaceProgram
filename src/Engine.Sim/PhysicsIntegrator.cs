using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Fixed-step RK4 for a rigid vessel in PHYSICS mode: two-body gravity from the
/// current SOI parent + thrust + mass depletion (Phase 4), atmospheric drag
/// (Phase 7), and — when the game has given the vessel an inertia tensor —
/// Euler's equations and quaternion kinematics for attitude (Phase 10).
/// Parent-relative state throughout (Invariant 3); deterministic: same state +
/// same command → bit-identical step (Invariant 6). Numerical characterization
/// in PRECISION.md §16 and §39.
/// </summary>
/// <remarks>
/// ONE core advances everything, so there is no second timestep to reason about
/// and attitude cannot drift out of step with translation. The Phase 4/7
/// overloads forward into that core with no rigid body attached, taking exactly
/// the same arithmetic path they always did — pinned to the bits by
/// <c>LegacyIntegratorGoldenTests</c>, whose constants were captured before this
/// file was touched.
/// </remarks>
public static class PhysicsIntegrator
{
    /// <summary>The integrated linear state: parent-relative position and
    /// velocity (meters, meters/second) plus vessel mass (kilograms).</summary>
    /// <remarks>Position is the position of the vessel's CENTRE OF MASS. For a
    /// point mass those coincide, which is why Phase 10 changes nothing here;
    /// with a body-fixed centre-of-mass offset the body-frame ORIGIN sits at
    /// <c>Position − Orientation·CenterOfMass</c>, and placing the mesh there is
    /// the game's job.</remarks>
    public readonly record struct PhysicsState(Vec3d Position, Vec3d Velocity, double Mass);

    /// <summary>Position/velocity/mass PLUS orientation and body-frame angular
    /// velocity — the full rigid state (Phase 10).</summary>
    public readonly record struct RigidState(
        PhysicsState Linear, QuatD Orientation, Vec3d AngularVelocityBody)
    {
        /// <summary>The rotational half as the sim-facing record.</summary>
        public AttitudeState Attitude => new(Orientation, AngularVelocityBody);
    }

    /// <summary>
    /// Everything the drag force needs about the current SOI parent and the
    /// vessel (Phase 7): the atmosphere profile, the body radius (altitude
    /// reference), the body's angular-velocity vector (zero when it does not
    /// rotate — the air then sits still in the inertial frame), and the
    /// vessel's Cd·A product. Drag per RK4 stage:
    /// a = −½·ρ(h)·|v_rel|·v_rel·DragArea/m with v_rel = v − ω × r.
    /// </summary>
    public readonly record struct DragEnvironment(
        AtmosphereModel Atmosphere,
        double BodyRadius,
        Vec3d BodyAngularVelocity,
        double DragArea);

    /// <summary>
    /// Everything rotation needs about the vessel for one step, held constant
    /// across it (commands change only at tick boundaries — determinism).
    /// </summary>
    /// <remarks>
    /// A <c>ref struct</c> so the thruster span costs no allocation on the
    /// per-substep path and no hidden mutable state exists for determinism to
    /// trip over (ratified sub-decision).
    /// </remarks>
    public readonly ref struct RigidProperties
    {
        /// <summary>Inertia tensor about the centre of mass, body frame. Must be
        /// invertible — the chokepoint refuses anything else.</summary>
        public InertiaTensor Inertia { get; }

        /// <summary>Body-fixed offset from the body-frame origin to the centre
        /// of mass, meters. Thruster and drag arms are measured against it.</summary>
        public Vec3d CenterOfMass { get; }

        /// <summary>Mounted thrusters with their current throttles.</summary>
        public ReadOnlySpan<Thruster> Thrusters { get; }

        /// <summary>Commanded body-frame control torque, N·m (RCS, reaction
        /// wheels). Applied as given — authority limits are game policy.</summary>
        public Vec3d ControlTorque { get; }

        /// <summary>Body-fixed centre of pressure, or null to apply drag at the
        /// centre of mass (Phase 7 behaviour, zero aerodynamic torque).</summary>
        public Vec3d? CenterOfPressure { get; }

        /// <summary>Attitude-dependent aerodynamics replacing the scalar drag
        /// force, or null for the Phase 7 model.</summary>
        public AerodynamicShape? Aerodynamics { get; }

        public RigidProperties(
            in InertiaTensor inertia, in Vec3d centerOfMass,
            ReadOnlySpan<Thruster> thrusters, in Vec3d controlTorque,
            in Vec3d? centerOfPressure, AerodynamicShape? aerodynamics = null)
        {
            Aerodynamics = aerodynamics;
            Inertia = inertia;
            CenterOfMass = centerOfMass;
            Thrusters = thrusters;
            ControlTorque = controlTorque;
            CenterOfPressure = centerOfPressure;
        }

        /// <summary>Total commanded thrust across the mounted thrusters, N.</summary>
        public double TotalThrustNewtons
        {
            get
            {
                double total = 0.0;
                foreach (Thruster thruster in Thrusters)
                    total += thruster.ThrustNewtons;
                return total;
            }
        }
    }

    /// <summary>
    /// One RK4 step of length <paramref name="dtSeconds"/>.
    /// </summary>
    /// <param name="state">State at the start of the step. Mass must be &gt; 0.</param>
    /// <param name="mu">Gravitational parameter of the CURRENT SOI parent, m³/s².</param>
    /// <param name="thrustDirection">Unit thrust direction in the parent's
    /// inertial frame, held constant across the step (commands change only
    /// at tick boundaries — determinism). Ignored when
    /// <paramref name="thrustNewtons"/> is 0.</param>
    /// <param name="thrustNewtons">Thrust magnitude, N, ≥ 0.</param>
    /// <param name="exhaustVelocity">Effective exhaust velocity vₑ, m/s;
    /// mass flow is ṁ = −T/vₑ (Tsiolkovsky bookkeeping).</param>
    /// <param name="dtSeconds">Step length, seconds, &gt; 0.</param>
    /// <exception cref="InvalidOperationException">The step would deplete
    /// the entire vessel mass — fuel accounting is game-side (later phases);
    /// the engine refuses to integrate a non-physical state.</exception>
    public static PhysicsState Step(
        in PhysicsState state, double mu,
        in Vec3d thrustDirection, double thrustNewtons, double exhaustVelocity,
        double dtSeconds) =>
        Step(state, mu, thrustDirection, thrustNewtons, exhaustVelocity, null, dtSeconds);

    /// <summary>
    /// One RK4 step with optional atmospheric drag (Phase 7). The Phase 4
    /// overload above forwards here with no atmosphere; its behavior is
    /// bit-identical to before (the drag branch is never entered), so the
    /// completed-phase API stays intact (Invariant 9 — addition, not
    /// change).
    /// </summary>
    /// <param name="drag">Drag context, or null for vacuum. A zero
    /// <see cref="DragEnvironment.DragArea"/> also disables drag.</param>
    public static PhysicsState Step(
        in PhysicsState state, double mu,
        in Vec3d thrustDirection, double thrustNewtons, double exhaustVelocity,
        in DragEnvironment? drag,
        double dtSeconds)
    {
        var rigid = new RigidState(state, QuatD.Identity, Vec3d.Zero);
        var none = new RigidProperties(
            InertiaTensor.Zero, Vec3d.Zero, ReadOnlySpan<Thruster>.Empty,
            Vec3d.Zero, null);
        return Integrate(rigid, mu, none, hasAttitude: false,
            thrustDirection, thrustNewtons, exhaustVelocity, drag, dtSeconds).Linear;
    }

    /// <summary>
    /// One RK4 step of the FULL rigid body (Phase 10): translation exactly as
    /// above, plus ω̇ = I⁻¹(τ − ω × Iω) and q̇ = ½·q⊗(ω, 0), with torque summed
    /// from the mounted thrusters' arms about the centre of mass, the commanded
    /// control torque, and — when a centre of pressure is set — the drag force
    /// acting off-centre.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Thrust comes from EITHER the mounted thrusters (body-fixed, torque
    /// producing) or the legacy <paramref name="thrustNewtons"/> /
    /// <paramref name="thrustDirection"/> pair (parent-inertial, through the
    /// centre of mass, zero torque) — never both. The chokepoint enforces that;
    /// here, a non-empty thruster span simply wins.
    /// </para>
    /// <para>
    /// Gravity acts at the centre of mass and produces no torque (uniform-field
    /// assumption; gravity-gradient torque is out of scope). The quaternion is
    /// renormalized once per COMPLETED step, not per stage.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">Depletion, radius zero, or a
    /// singular inertia tensor.</exception>
    public static RigidState Step(
        in RigidState state, double mu, in RigidProperties body,
        in Vec3d thrustDirection, double thrustNewtons, double exhaustVelocity,
        in DragEnvironment? drag,
        double dtSeconds) =>
        Integrate(state, mu, body, hasAttitude: true,
            thrustDirection, thrustNewtons, exhaustVelocity, drag, dtSeconds);

    internal static PhysicsState StepWithWindowGravity(
        in PhysicsState state, double mu, in Vec3d thrustDirection, double thrustNewtons,
        double exhaustVelocity, in DragEnvironment? drag, double dtSeconds, NBodyGravityContext gravity)
    {
        var none = new RigidProperties(InertiaTensor.Zero, Vec3d.Zero,
            ReadOnlySpan<Thruster>.Empty, Vec3d.Zero, null);
        return Integrate(new RigidState(state, QuatD.Identity, Vec3d.Zero), mu, none, false,
            thrustDirection, thrustNewtons, exhaustVelocity, drag, dtSeconds, gravity).Linear;
    }

    internal static RigidState StepWithWindowGravity(
        in RigidState state, double mu, in RigidProperties body, in Vec3d thrustDirection,
        double thrustNewtons, double exhaustVelocity, in DragEnvironment? drag,
        double dtSeconds, NBodyGravityContext gravity) =>
        Integrate(state, mu, body, true, thrustDirection, thrustNewtons, exhaustVelocity, drag, dtSeconds, gravity);

    private static RigidState Integrate(
        in RigidState state, double mu, in RigidProperties body, bool hasAttitude,
        in Vec3d thrustDirection, double thrustNewtons, double exhaustVelocity,
        in DragEnvironment? drag,
        double dtSeconds, NBodyGravityContext? windowGravity = null)
    {
        PhysicsState linear = state.Linear;
        if (linear.Mass <= 0.0 || !double.IsFinite(linear.Mass))
            throw new ArgumentOutOfRangeException(nameof(state), linear.Mass, "Mass must be finite and > 0.");
        if (thrustNewtons < 0.0 || !double.IsFinite(thrustNewtons))
            throw new ArgumentOutOfRangeException(nameof(thrustNewtons));
        if (exhaustVelocity <= 0.0 || !double.IsFinite(exhaustVelocity))
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity));
        if (dtSeconds <= 0.0 || !double.IsFinite(dtSeconds))
            throw new ArgumentOutOfRangeException(nameof(dtSeconds));

        Vec3d thrustDir = thrustDirection;
        DragEnvironment? dragEnv = drag;
        bool hasDrag = dragEnv is { DragArea: > 0.0 } || (dragEnv is not null && hasAttitude && body.Aerodynamics is not null);
        if (hasDrag && (!double.IsFinite(dragEnv!.Value.DragArea) ||
                        !double.IsFinite(dragEnv.Value.BodyRadius) ||
                        dragEnv.Value.BodyRadius <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(drag), "Drag needs finite DragArea and BodyRadius > 0.");

        // Thrusters win over the legacy pair when mounted; the chokepoint has
        // already refused the ambiguous combination.
        bool useThrusters = hasAttitude && body.Thrusters.Length > 0;
        double massFlow;
        if (useThrusters)
        {
            massFlow = 0.0;
            foreach (Thruster thruster in body.Thrusters)
                massFlow += thruster.MassFlow;
        }
        else
        {
            massFlow = thrustNewtons > 0.0 ? thrustNewtons / exhaustVelocity : 0.0;
        }
        if (linear.Mass - massFlow * dtSeconds <= 0.0)
            throw new InvalidOperationException(
                $"Thrust {(useThrusters ? body.TotalThrustNewtons : thrustNewtons)} N over " +
                $"{dtSeconds} s would deplete the vessel (mass {linear.Mass} kg, flow {massFlow} kg/s).");

        // Body-frame thrust force, constant across the step (throttles and
        // mounts are tick-boundary data).
        Vec3d thrustForceBody = Vec3d.Zero;
        if (useThrusters)
            foreach (Thruster thruster in body.Thrusters)
                thrustForceBody += thruster.Direction * thruster.ThrustNewtons;

        var stage = new StageContext(
            mu, thrustDir, thrustNewtons, massFlow, hasDrag, dragEnv,
            hasAttitude, useThrusters, thrustForceBody, body, windowGravity);

        Derivatives d1 = Derivative(stage, linear.Position, linear.Velocity, linear.Mass,
            state.Orientation, state.AngularVelocityBody, 0);
        Derivatives d2 = Derivative(stage,
            linear.Position + d1.Position * (dtSeconds * 0.5),
            linear.Velocity + d1.Velocity * (dtSeconds * 0.5),
            linear.Mass + d1.Mass * (dtSeconds * 0.5),
            state.Orientation + d1.Orientation * (dtSeconds * 0.5),
            state.AngularVelocityBody + d1.AngularVelocity * (dtSeconds * 0.5), .5);
        Derivatives d3 = Derivative(stage,
            linear.Position + d2.Position * (dtSeconds * 0.5),
            linear.Velocity + d2.Velocity * (dtSeconds * 0.5),
            linear.Mass + d2.Mass * (dtSeconds * 0.5),
            state.Orientation + d2.Orientation * (dtSeconds * 0.5),
            state.AngularVelocityBody + d2.AngularVelocity * (dtSeconds * 0.5), .5);
        Derivatives d4 = Derivative(stage,
            linear.Position + d3.Position * dtSeconds,
            linear.Velocity + d3.Velocity * dtSeconds,
            linear.Mass + d3.Mass * dtSeconds,
            state.Orientation + d3.Orientation * dtSeconds,
            state.AngularVelocityBody + d3.AngularVelocity * dtSeconds, 1);

        double sixth = dtSeconds / 6.0;
        var steppedLinear = new PhysicsState(
            linear.Position + (d1.Position + 2.0 * d2.Position + 2.0 * d3.Position + d4.Position) * sixth,
            linear.Velocity + (d1.Velocity + 2.0 * d2.Velocity + 2.0 * d3.Velocity + d4.Velocity) * sixth,
            linear.Mass + (d1.Mass + 2.0 * (d2.Mass + d3.Mass) + d4.Mass) * sixth);

        if (!hasAttitude)
            return new RigidState(steppedLinear, state.Orientation, state.AngularVelocityBody);

        // Renormalized ONCE per completed step: per-stage normalization would
        // distort the very derivative estimates it is meant to protect (§39).
        QuatD orientation =
            (state.Orientation +
             (d1.Orientation + 2.0 * d2.Orientation + 2.0 * d3.Orientation + d4.Orientation) * sixth)
            .Normalized();
        Vec3d omega = state.AngularVelocityBody +
            (d1.AngularVelocity + 2.0 * d2.AngularVelocity + 2.0 * d3.AngularVelocity + d4.AngularVelocity) * sixth;
        return new RigidState(steppedLinear, orientation, omega);
    }

    /// <summary>One stage's derivatives. Rotational members stay zero when the
    /// vessel has no attitude.</summary>
    private readonly record struct Derivatives(
        Vec3d Position, Vec3d Velocity, double Mass, QuatD Orientation, Vec3d AngularVelocity);

    /// <summary>Everything constant across the four stages.</summary>
    private readonly ref struct StageContext(
        double mu, in Vec3d thrustDirection, double thrustNewtons, double massFlow,
        bool hasDrag, in DragEnvironment? drag, bool hasAttitude, bool useThrusters,
        in Vec3d thrustForceBody, in RigidProperties body, NBodyGravityContext? windowGravity)
    {
        public readonly double Mu = mu;
        public readonly Vec3d ThrustDirection = thrustDirection;
        public readonly double ThrustNewtons = thrustNewtons;
        public readonly double MassFlow = massFlow;
        public readonly bool HasDrag = hasDrag;
        public readonly DragEnvironment? Drag = drag;
        public readonly bool HasAttitude = hasAttitude;
        public readonly bool UseThrusters = useThrusters;
        public readonly Vec3d ThrustForceBody = thrustForceBody;
        public readonly RigidProperties Body = body;
        public readonly NBodyGravityContext? WindowGravity = windowGravity;
    }

    private static Derivatives Derivative(
        in StageContext ctx, in Vec3d position, in Vec3d velocity, double mass,
        in QuatD orientation, in Vec3d angularVelocity, double fraction)
    {
        Vec3d relativePosition = position, relativeVelocity = velocity;
        if (ctx.WindowGravity is { RootCoordinates: true } rootGravity)
        {
            OrbitalState parent = rootGravity.ParentState(fraction);
            relativePosition -= parent.Position; relativeVelocity -= parent.Velocity;
        }
        double r = relativePosition.Length;
        if (r <= 0.0)
            throw new InvalidOperationException(
                "Radius reached zero — state at the parent's center has no defined " +
                "gravity (review wf_54df589b-40a: fail loudly, never NaN silently).");
        Vec3d acceleration = ctx.WindowGravity is { } gravity ? gravity.Acceleration(position, fraction)
            : position * (-ctx.Mu / (r * r * r));
        if (ctx.UseThrusters)
        {
            // Body-fixed thrust: the world direction is derived from attitude,
            // which is the entire point of the phase.
            acceleration += orientation.Rotate(ctx.ThrustForceBody) / mass;
        }
        else if (ctx.ThrustNewtons > 0.0)
        {
            acceleration += ctx.ThrustDirection * (ctx.ThrustNewtons / mass);
        }

        Vec3d dragForceWorld = Vec3d.Zero, aerodynamicTorque = Vec3d.Zero;
        if (ctx.HasDrag && ctx.HasAttitude && ctx.Body.Aerodynamics is { } shape)
        {
            DragEnvironment env = ctx.Drag!.Value;
            double density = env.Atmosphere.DensityAt(r - env.BodyRadius);
            if (density > 0.0)
            {
                Vec3d air = orientation.Conjugate().Rotate(AtmospherePhysics.AirRelativeVelocity(
                    relativePosition, relativeVelocity, env.BodyAngularVelocity));
                (Vec3d force, aerodynamicTorque) = shape.Evaluate(density, air, angularVelocity, ctx.Body.CenterOfMass);
                acceleration += orientation.Rotate(force) / mass;
            }
        }
        else if (ctx.HasDrag)
        {
            DragEnvironment env = ctx.Drag!.Value;
            double density = env.Atmosphere.DensityAt(r - env.BodyRadius);
            if (density > 0.0)
            {
                Vec3d airRelative = AtmospherePhysics.AirRelativeVelocity(
                    relativePosition, relativeVelocity, env.BodyAngularVelocity);
                acceleration -= airRelative *
                    (0.5 * density * airRelative.Length * env.DragArea / mass);
                // Force, for the aerodynamic torque only. Computed separately so
                // the acceleration expression above stays the Phase 7 one to the
                // bit.
                if (ctx.HasAttitude && ctx.Body.CenterOfPressure is not null)
                    dragForceWorld = airRelative *
                        -(0.5 * density * airRelative.Length * env.DragArea);
            }
        }

        if (!ctx.HasAttitude)
            // default, NOT QuatD.Identity: this is a DERIVATIVE, and the
            // derivative of "nothing is rotating" is the zero quaternion.
            // Identity's W = 1 would perturb every stage's orientation —
            // harmless today only because the no-attitude path never reads it.
            return new Derivatives(velocity, acceleration, -ctx.MassFlow, default, Vec3d.Zero);

        Vec3d com = ctx.Body.CenterOfMass;
        Vec3d torque = ctx.Body.ControlTorque;
        if (ctx.Body.Aerodynamics is not null)
            torque += aerodynamicTorque;
        if (ctx.UseThrusters)
            foreach (Thruster thruster in ctx.Body.Thrusters)
                torque += Vec3d.Cross(
                    thruster.Position - com, thruster.Direction * thruster.ThrustNewtons);
        if (ctx.Body.CenterOfPressure is { } cop && dragForceWorld != Vec3d.Zero)
            torque += Vec3d.Cross(cop - com, orientation.Conjugate().Rotate(dragForceWorld));

        // Euler's equations in the body frame, where the tensor is constant:
        // I·ω̇ = τ − ω × (I·ω).
        Vec3d angularAcceleration = ctx.Body.Inertia.Solve(
            torque - Vec3d.Cross(angularVelocity, ctx.Body.Inertia.Multiply(angularVelocity)));

        return new Derivatives(
            velocity, acceleration, -ctx.MassFlow,
            orientation.Derivative(angularVelocity), angularAcceleration);
    }
}
