using System;
using Engine.Core;

namespace Game.Core.Flight;

/// <summary>Pure steering math: turns a pointing goal and pilot input into a body torque
/// that respects the craft's available control authority.</summary>
internal static class AttitudeControl
{
    /// <summary>Body-frame rotation vector (axis × angle) that carries the nose onto a direction.</summary>
    internal static Vec3d NoseError(in QuatD orientation, in Vec3d direction)
    {
        Vec3d target = orientation.Conjugate().Rotate(direction);
        Vec3d axis = Vec3d.Cross(Vec3d.UnitY, target);
        double sin = axis.Length, cos = target.Y;
        if (sin < 1e-12) return cos >= 0 ? Vec3d.Zero : Vec3d.UnitX * Math.PI;
        return axis * (Math.Atan2(sin, cos) / sin);
    }

    /// <summary>Body-frame rotation vector that carries one attitude onto another the short way round.</summary>
    internal static Vec3d AttitudeError(in QuatD orientation, in QuatD target)
    {
        QuatD e = (orientation.Conjugate() * target).Normalized();
        if (e.W < 0) e = new(-e.X, -e.Y, -e.Z, -e.W);
        var v = new Vec3d(e.X, e.Y, e.Z); double sin = v.Length;
        return sin < 1e-12 ? Vec3d.Zero : v * (2 * Math.Atan2(sin, e.W) / sin);
    }

    /// <summary>
    /// Saturation-aware rate controller. Each axis asks for the fastest rate from
    /// which it can still brake to a stop at the goal, so a sluggish heavy stack
    /// arrives without overshoot and a nimble probe arrives quickly.
    /// </summary>
    internal static Vec3d Torque(in Vec3d error, in Vec3d angularVelocity, in InertiaTensor inertia,
        in Vec3d authority, double dt, double maxRate = .6)
    {
        double Axis(double e, double w, double i, double limit)
        {
            if (limit <= 0 || i <= 0) return 0;
            double alpha = limit / i;
            double rate = Math.Min(maxRate, Math.Min(Math.Sqrt(2 * alpha * Math.Abs(e)) * .7, Math.Abs(e) * 2.5)) * Math.Sign(e);
            return Math.Clamp((rate - w) * i / Math.Max(dt * 4, .08), -limit, limit);
        }
        return new(Axis(error.X, angularVelocity.X, inertia.Ixx, authority.X),
            Axis(error.Y, angularVelocity.Y, inertia.Iyy, authority.Y),
            Axis(error.Z, angularVelocity.Z, inertia.Izz, authority.Z));
    }
}
