using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Body-fixed aerodynamic coefficients of a craft whose long axis is body +Y.
/// Set on <see cref="Vessel.Aerodynamics"/>, it replaces the scalar
/// <see cref="Vessel.DragArea"/> force with one that depends on attitude and
/// produces lift, weathercocking and rotational damping.
/// </summary>
/// <remarks>
/// <para>
/// Evaluated inside every RK4 stage rather than as a force the game holds over
/// a tick: a restoring moment applied half a tick late pumps energy into the
/// oscillation it is meant to stop (PRECISION.md §64).
/// </para>
/// <para>
/// Every area is already multiplied by its coefficient (m²). With u the unit
/// direction of motion through the air in body axes and Q = ½ρV²:
/// axial force −Q·A·u.Y·|u.Y|, crossflow −Q·C·s·(u.X, 0, u.Z) with
/// s = √(u.X²+u.Z²), and lift slope −Q·|u.Y|·(Lx·u.X, 0, Lz·u.Z).
/// Compressibility is the game's business: it rescales these per tick.
/// </para>
/// </remarks>
/// <param name="ForwardArea">Cd·A flying nose first.</param>
/// <param name="BackwardArea">Cd·A flying tail first.</param>
/// <param name="CrossflowArea">Cd·A flying broadside.</param>
/// <param name="LiftSlopeX">dCN/dα·S for sideslip along body X, per radian.</param>
/// <param name="LiftSlopeZ">dCN/dα·S for sideslip along body Z, per radian.</param>
/// <param name="AxialCenter">Where axial drag acts, body-frame metres.</param>
/// <param name="CrossflowCenter">Where broadside drag acts.</param>
/// <param name="LiftCenter">Where the lift slope acts.</param>
/// <param name="PitchDamping">Σ slope·arm², m⁴: resists pitch and yaw rates.</param>
/// <param name="RollDamping">As <paramref name="PitchDamping"/>, about the long axis.</param>
/// <param name="TrailingArea">Cd·A of a trailing drag device such as a parachute.</param>
/// <param name="TrailingPoint">Where that device is attached.</param>
public readonly record struct AerodynamicShape(
    double ForwardArea, double BackwardArea, double CrossflowArea,
    double LiftSlopeX, double LiftSlopeZ,
    Vec3d AxialCenter, Vec3d CrossflowCenter, Vec3d LiftCenter,
    double PitchDamping, double RollDamping,
    double TrailingArea, Vec3d TrailingPoint)
{
    /// <summary>Body-frame force and torque about the centre of mass.</summary>
    public (Vec3d Force, Vec3d Torque) Evaluate(
        double density, in Vec3d airVelocityBody, in Vec3d angularVelocityBody, in Vec3d centerOfMass)
    {
        double speed = airVelocityBody.Length;
        if (density <= 0.0 || speed <= 0.0)
            return (Vec3d.Zero, Vec3d.Zero);
        double half = 0.5 * density, y = airVelocityBody.Y, absY = Math.Abs(y);
        double side = Math.Sqrt(airVelocityBody.X * airVelocityBody.X + airVelocityBody.Z * airVelocityBody.Z);

        var axial = new Vec3d(0.0, -half * y * absY * (y >= 0.0 ? ForwardArea : BackwardArea), 0.0);
        double cross = -half * side * CrossflowArea;
        var crossflow = new Vec3d(cross * airVelocityBody.X, 0.0, cross * airVelocityBody.Z);
        var lift = new Vec3d(-half * absY * LiftSlopeX * airVelocityBody.X, 0.0, -half * absY * LiftSlopeZ * airVelocityBody.Z);
        double damping = -half * speed;
        Vec3d force = axial + crossflow + lift;
        Vec3d torque = Vec3d.Cross(AxialCenter - centerOfMass, axial)
            + Vec3d.Cross(CrossflowCenter - centerOfMass, crossflow)
            + Vec3d.Cross(LiftCenter - centerOfMass, lift)
            + new Vec3d(damping * PitchDamping * angularVelocityBody.X, damping * RollDamping * angularVelocityBody.Y,
                damping * PitchDamping * angularVelocityBody.Z);
        if (TrailingArea > 0.0)
        {
            Vec3d arm = TrailingPoint - centerOfMass;
            Vec3d local = airVelocityBody + Vec3d.Cross(angularVelocityBody, arm);
            Vec3d pull = local * (-half * local.Length * TrailingArea);
            force += pull; torque += Vec3d.Cross(arm, pull);
        }
        return (force, torque);
    }

    /// <summary>Refuses non-finite values and negative areas, slopes or damping.</summary>
    public void Validate()
    {
        static bool Bad(double v) => !double.IsFinite(v) || v < 0.0;
        static bool BadPoint(in Vec3d v) => !double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z);
        if (Bad(ForwardArea) || Bad(BackwardArea) || Bad(CrossflowArea) || Bad(LiftSlopeX) || Bad(LiftSlopeZ) ||
            Bad(PitchDamping) || Bad(RollDamping) || Bad(TrailingArea) ||
            BadPoint(AxialCenter) || BadPoint(CrossflowCenter) || BadPoint(LiftCenter) || BadPoint(TrailingPoint))
            throw new ArgumentOutOfRangeException(nameof(AerodynamicShape), "Aerodynamic coefficients must be finite and >= 0.");
    }
}
