using System;
using System.Numerics;
using Engine.Core;

namespace Engine.Platform;

/// <summary>
/// The device-free half of 3D audio placement: the world-double → AL-float
/// conversions, isolated as pure functions so the precision behaviour can be
/// pinned without opening an audio device (PRECISION.md §37).
/// </summary>
/// <remarks>
/// <para>
/// OpenAL takes <c>float[3]</c> positions, so the same catastrophe Invariant 2
/// exists to prevent applies here: at 1e11 m the float ULP is ~8 km, and a
/// listener and a source 5 m apart would land on the same coordinate. The fix
/// is the same fix — <b>the AL listener sits at the origin permanently</b> and
/// every source is placed relative to it through
/// <see cref="CameraRelative.ToRenderPosition"/>, the one double→float
/// crossing in the codebase.
/// </para>
/// <para>
/// <see cref="AudioSystem.Update"/> is the only production caller.
/// </para>
/// </remarks>
public static class AudioScene
{
    /// <summary>
    /// Where a source sits relative to the listener, in metres, in world axes
    /// (the offset is not rotated — the listener's own orientation is handed
    /// to AL separately by <see cref="ListenerOrientation"/>).
    /// </summary>
    public static Vector3 ListenerRelativePosition(in Vec3d sourceWorld, in Vec3d listenerWorld) =>
        CameraRelative.ToRenderPosition(sourceWorld, listenerWorld);

    /// <summary>
    /// Source velocity relative to the listener, in m/s. All relative motion
    /// is carried on the source and the AL listener is left at rest: absolute
    /// heliocentric velocities (~3e4 m/s) would push AL's doppler ratio past
    /// its clamp on both sides, and only the relative radial rate is physical
    /// anyway (PRECISION.md §37).
    /// </summary>
    public static Vector3 RelativeVelocity(in Vec3d sourceWorldVelocity, in Vec3d listenerWorldVelocity) =>
        CameraRelative.ToRenderDirection(sourceWorldVelocity - listenerWorldVelocity);

    /// <summary>
    /// Fills AL's six-float listener orientation (forward xyz then up xyz).
    /// Both vectors are normalized and orthogonalized in double before
    /// narrowing; <paramref name="up"/> is Gram–Schmidt'd against
    /// <paramref name="forward"/>, and if the two are parallel (a camera
    /// looking straight along its own up axis) a deterministic perpendicular
    /// is substituted rather than emitting a degenerate basis.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="forward"/> has zero
    /// length — there is no sensible facing to substitute.</exception>
    public static void ListenerOrientation(in Vec3d forward, in Vec3d up, Span<float> atUp6)
    {
        if (atUp6.Length < 6)
            throw new ArgumentException($"orientation needs 6 floats, got {atUp6.Length}", nameof(atUp6));

        double forwardLength = forward.Length;
        if (forwardLength == 0.0 || !double.IsFinite(forwardLength))
            throw new ArgumentException("listener forward vector must be finite and non-zero", nameof(forward));

        Vec3d f = forward / forwardLength;
        Vec3d u = up - f * Vec3d.Dot(up, f);

        // Parallel (or zero) up: pick the world axis least aligned with f and
        // build a perpendicular from it. Deterministic, so a camera passing
        // through the degenerate pose does not produce a random flip.
        if (u.Length <= 1e-12 * Math.Max(1.0, up.Length))
        {
            double ax = Math.Abs(f.X), ay = Math.Abs(f.Y), az = Math.Abs(f.Z);
            Vec3d axis = ax <= ay && ax <= az ? Vec3d.UnitX : ay <= az ? Vec3d.UnitY : Vec3d.UnitZ;
            u = axis - f * Vec3d.Dot(axis, f);
        }

        u = u.Normalized();

        atUp6[0] = (float)f.X; atUp6[1] = (float)f.Y; atUp6[2] = (float)f.Z;
        atUp6[3] = (float)u.X; atUp6[4] = (float)u.Y; atUp6[5] = (float)u.Z;
    }
}
