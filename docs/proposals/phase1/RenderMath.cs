// Phase 1 API proposal — signatures only, lives outside all csproj globs so
// main stays green. Moves into src/Engine.Rendering with implementations
// after architect approval (workflow contract: interface first).

using System.Numerics;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// Pure float-side matrix builders used by <see cref="ForwardRenderer"/> —
/// public so Engine.Rendering.Tests can pin down reversed-Z and
/// camera-relative behavior numerically without a GL context. This is where
/// the Phase 1 acceptance property ("zero jitter at 1e8 and 1e11") becomes
/// unit-testable: jitter is exactly what these functions produce if built
/// wrong.
/// </summary>
public static class RenderMath
{
    /// <summary>
    /// Model matrix for one draw, camera-relative: scale · rotation ·
    /// translation-by-<see cref="CameraRelative.ToRenderPosition"/>. The
    /// world→float crossing for the position happens inside the chokepoint,
    /// nowhere else (Invariant 2).
    /// </summary>
    public static Matrix4x4 BuildModelMatrix(in WorldTransform transform, in Vec3d cameraWorldPosition);

    /// <summary>
    /// Rotation-only view matrix (inverse camera orientation). No translation
    /// component exists by construction — the camera IS the render-space
    /// origin, which is what makes near-camera geometry precision-safe at any
    /// world magnitude.
    /// </summary>
    public static Matrix4x4 BuildViewMatrix(in QuatD cameraWorldOrientation);

    /// <summary>
    /// Infinite-far-plane perspective projection for reversed-Z (Invariant 4):
    /// depth 1.0 exactly at the near plane, approaching 0.0 at infinity.
    /// Valid only with zero-to-one clip depth (glClipControl) and GREATER
    /// depth testing, both configured by <see cref="ForwardRenderer"/> and
    /// never revisited.
    /// </summary>
    public static Matrix4x4 BuildInfiniteReversedZProjection(
        double verticalFovRadians, double aspectRatio, double nearPlaneMeters);
}
