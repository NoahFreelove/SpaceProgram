using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Fixed-step RK4 for a rigid single-body vessel in PHYSICS mode:
/// two-body gravity from the current SOI parent + a thrust vector +
/// mass depletion (Phase 4). Parent-relative state throughout
/// (Invariant 3); deterministic: same state + same command → bit-identical
/// step (Invariant 6). Numerical characterization in PRECISION.md §16.
/// </summary>
public static class PhysicsIntegrator
{
    /// <summary>The integrated state: parent-relative position and velocity
    /// (meters, meters/second) plus vessel mass (kilograms).</summary>
    public readonly record struct PhysicsState(Vec3d Position, Vec3d Velocity, double Mass);

    /// <summary>
    /// Everything the drag force needs about the current SOI parent and the
    /// vessel (Phase 7): the atmosphere profile, the body radius (altitude
    /// reference), the body's angular-velocity vector (zero when it does
    /// not rotate — the air then sits still in the inertial frame), and the
    /// vessel's Cd·A product. Drag per RK4 stage:
    /// a = −½·ρ(h)·|v_rel|·v_rel·DragArea/m with v_rel = v − ω × r.
    /// </summary>
    public readonly record struct DragEnvironment(
        AtmosphereModel Atmosphere,
        double BodyRadius,
        Vec3d BodyAngularVelocity,
        double DragArea);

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
        if (state.Mass <= 0.0 || !double.IsFinite(state.Mass))
            throw new ArgumentOutOfRangeException(nameof(state), state.Mass, "Mass must be finite and > 0.");
        if (thrustNewtons < 0.0 || !double.IsFinite(thrustNewtons))
            throw new ArgumentOutOfRangeException(nameof(thrustNewtons));
        if (exhaustVelocity <= 0.0 || !double.IsFinite(exhaustVelocity))
            throw new ArgumentOutOfRangeException(nameof(exhaustVelocity));
        if (dtSeconds <= 0.0 || !double.IsFinite(dtSeconds))
            throw new ArgumentOutOfRangeException(nameof(dtSeconds));

        Vec3d thrustDir = thrustDirection;   // locals are capturable; in-params are not
        DragEnvironment? dragEnv = drag;
        bool hasDrag = dragEnv is { DragArea: > 0.0 };
        if (hasDrag && (!double.IsFinite(dragEnv!.Value.DragArea) ||
                        !double.IsFinite(dragEnv.Value.BodyRadius) ||
                        dragEnv.Value.BodyRadius <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(drag), "Drag needs finite DragArea and BodyRadius > 0.");
        double massFlow = thrustNewtons > 0.0 ? thrustNewtons / exhaustVelocity : 0.0;
        if (state.Mass - massFlow * dtSeconds <= 0.0)
            throw new InvalidOperationException(
                $"Thrust {thrustNewtons} N over {dtSeconds} s would deplete the vessel " +
                $"(mass {state.Mass} kg, flow {massFlow} kg/s).");

        (Vec3d dp1, Vec3d dv1, double dm1) = Derivative(state.Position, state.Velocity, state.Mass);
        (Vec3d dp2, Vec3d dv2, double dm2) = Derivative(
            state.Position + dp1 * (dtSeconds * 0.5),
            state.Velocity + dv1 * (dtSeconds * 0.5),
            state.Mass + dm1 * (dtSeconds * 0.5));
        (Vec3d dp3, Vec3d dv3, double dm3) = Derivative(
            state.Position + dp2 * (dtSeconds * 0.5),
            state.Velocity + dv2 * (dtSeconds * 0.5),
            state.Mass + dm2 * (dtSeconds * 0.5));
        (Vec3d dp4, Vec3d dv4, double dm4) = Derivative(
            state.Position + dp3 * dtSeconds,
            state.Velocity + dv3 * dtSeconds,
            state.Mass + dm3 * dtSeconds);

        double sixth = dtSeconds / 6.0;
        return new PhysicsState(
            state.Position + (dp1 + 2.0 * dp2 + 2.0 * dp3 + dp4) * sixth,
            state.Velocity + (dv1 + 2.0 * dv2 + 2.0 * dv3 + dv4) * sixth,
            state.Mass + (dm1 + 2.0 * (dm2 + dm3) + dm4) * sixth);

        (Vec3d, Vec3d, double) Derivative(in Vec3d position, in Vec3d velocity, double mass)
        {
            double r = position.Length;
            if (r <= 0.0)
                throw new InvalidOperationException(
                    "Radius reached zero — state at the parent's center has no defined " +
                    "gravity (review wf_54df589b-40a: fail loudly, never NaN silently).");
            Vec3d acceleration = position * (-mu / (r * r * r));
            if (thrustNewtons > 0.0)
                acceleration += thrustDir * (thrustNewtons / mass);
            if (hasDrag)
            {
                DragEnvironment env = dragEnv!.Value;
                double density = env.Atmosphere.DensityAt(r - env.BodyRadius);
                if (density > 0.0)
                {
                    Vec3d airRelative = AtmospherePhysics.AirRelativeVelocity(
                        position, velocity, env.BodyAngularVelocity);
                    acceleration -= airRelative *
                        (0.5 * density * airRelative.Length * env.DragArea / mass);
                }
            }
            return (velocity, acceleration, -massFlow);
        }
    }
}
