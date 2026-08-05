using System;
using System.Numerics;

namespace Engine.Rendering;

/// <summary>
/// Packs already camera-relative particle centers into per-instance data for
/// the debris particle shader (13b B5): each instance is one center point,
/// three floats. Unlike <see cref="LineSegmentPacker"/> there is no
/// world-space conversion here — <c>ForwardRenderer.DrawParticles</c> takes
/// <see cref="Vector3"/> positions the CALLER has already routed through the
/// one Invariant-2 chokepoint (<c>CameraRelative.ToRenderPosition</c>); this
/// packer only ever sees floats, never a world-space double. Screen size and
/// color are per-draw uniforms, not per-instance data (the brief's
/// <c>DrawParticles(positions, sizePixels, color)</c> signature), so there is
/// nothing else to pack.
/// </summary>
public static class ParticlePacker
{
    /// <summary>Floats written per particle instance (center xyz).</summary>
    public const int FloatsPerParticle = 3;

    /// <summary>Packs <paramref name="cameraRelativePositions"/> into
    /// <paramref name="destination"/> (grown when too small, never shrunk)
    /// and returns the number of particles written — always
    /// <c>cameraRelativePositions.Length</c>; nothing is filtered (contrast
    /// <see cref="LineSegmentPacker"/>, which skips zero-length segments —
    /// a single point has no analogous degenerate case).</summary>
    public static int Pack(ReadOnlySpan<Vector3> cameraRelativePositions, ref float[] destination)
    {
        int count = cameraRelativePositions.Length;
        if (count == 0)
            return 0;

        if (destination.Length < count * FloatsPerParticle)
            destination = new float[Math.Max(
                count * FloatsPerParticle, destination.Length * 2)];

        for (int i = 0; i < count; i++)
        {
            Vector3 p = cameraRelativePositions[i];
            int o = i * FloatsPerParticle;
            destination[o + 0] = p.X;
            destination[o + 1] = p.Y;
            destination[o + 2] = p.Z;
        }
        return count;
    }
}
