using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// A vessel's rotational state: orientation of the body frame in the parent's
/// INERTIAL frame, and angular velocity in the BODY frame — the frame Euler's
/// equations work in, and the frame an inertia tensor is constant in. Mirrors
/// <see cref="OrbitalState"/>, which does the same job for translation.
/// </summary>
/// <remarks>
/// The body frame is the game's to define; the engine only requires that it be
/// right-handed and consistent, since thrusters carry their own body-fixed
/// directions. By documented convention −Z is the nose, mirroring the world
/// convention in PRECISION.md §1 — nothing in the engine reads it.
/// </remarks>
/// <param name="Orientation">Unit quaternion taking body-frame vectors into the
/// parent's inertial frame.</param>
/// <param name="AngularVelocityBody">ω in the body frame, rad/s.</param>
public readonly record struct AttitudeState(QuatD Orientation, Vec3d AngularVelocityBody)
{
    /// <summary>Not rotating, body frame aligned with the parent frame.</summary>
    public static readonly AttitudeState Identity = new(QuatD.Identity, Vec3d.Zero);

    /// <summary>ω in the parent's inertial frame — what a UI wants: q·ω_body.</summary>
    public Vec3d AngularVelocityWorld => Orientation.Rotate(AngularVelocityBody);
}
