using System;
using System.Numerics;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// Packs a world-space polyline into per-segment instance data for the
/// anti-aliased line shader (Phase 6 round 3): each segment is one instance
/// of six floats — its two endpoints, already camera-relative (Invariant 2:
/// every point routes through <see cref="CameraRelative.ToRenderPosition"/>;
/// no world-space float ever reaches the GPU). Zero-length segments —
/// consecutive points that convert to the identical camera-relative float
/// position, e.g. a spliced vessel sample coinciding with a base sample —
/// are skipped: the vertex shader could not orient a quad for them.
/// </summary>
public static class LineSegmentPacker
{
    /// <summary>Floats written per segment instance (endpoint A xyz,
    /// endpoint B xyz).</summary>
    public const int FloatsPerSegment = 6;

    /// <summary>Packs <paramref name="worldPoints"/> into
    /// <paramref name="destination"/> (grown when too small, never shrunk)
    /// and returns the number of segments written. <paramref name="closeLoop"/>
    /// appends the last→first segment.</summary>
    public static int Pack(
        ReadOnlySpan<Vec3d> worldPoints, in Vec3d cameraWorldPosition,
        bool closeLoop, ref float[] destination)
    {
        if (worldPoints.Length < 2)
            return 0;

        int maxSegments = worldPoints.Length - 1 + (closeLoop ? 1 : 0);
        if (destination.Length < maxSegments * FloatsPerSegment)
            destination = new float[Math.Max(
                maxSegments * FloatsPerSegment, destination.Length * 2)];

        Vector3 previous = CameraRelative.ToRenderPosition(worldPoints[0], cameraWorldPosition);
        int segments = 0;
        for (int i = 1; i <= worldPoints.Length; i++)
        {
            if (i == worldPoints.Length && !closeLoop)
                break;
            Vector3 current = CameraRelative.ToRenderPosition(
                worldPoints[i == worldPoints.Length ? 0 : i], cameraWorldPosition);
            if (current != previous)
            {
                int o = segments * FloatsPerSegment;
                destination[o + 0] = previous.X;
                destination[o + 1] = previous.Y;
                destination[o + 2] = previous.Z;
                destination[o + 3] = current.X;
                destination[o + 4] = current.Y;
                destination[o + 5] = current.Z;
                segments++;
            }
            previous = current;
        }
        return segments;
    }
}
