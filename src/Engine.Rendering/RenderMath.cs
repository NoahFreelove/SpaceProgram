using System;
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
    public static Matrix4x4 BuildModelMatrix(in WorldTransform transform, in Vec3d cameraWorldPosition)
    {
        Vector3 renderPosition = CameraRelative.ToRenderPosition(transform.Position, cameraWorldPosition);
        Quaternion rotation = CameraRelative.ToRenderRotation(transform.Rotation);
        return Matrix4x4.CreateScale((float)transform.UniformScale)
             * Matrix4x4.CreateFromQuaternion(rotation)
             * Matrix4x4.CreateTranslation(renderPosition);
    }

    /// <summary>
    /// Rotation-only view matrix (inverse camera orientation; the input must
    /// be unit). No translation component exists by construction — the camera
    /// IS the render-space origin, which is what makes near-camera geometry
    /// precision-safe at any world magnitude.
    /// </summary>
    public static Matrix4x4 BuildViewMatrix(in QuatD cameraWorldOrientation) =>
        Matrix4x4.CreateFromQuaternion(
            CameraRelative.ToRenderRotation(cameraWorldOrientation.Conjugate()));

    /// <summary>
    /// Projects a camera-relative position to normalized device coordinates
    /// ([−1, 1]², y up). Returns false for points at or behind the camera
    /// plane (w ≤ 0) — the caller must not place labels for those. Pure and
    /// GL-free so screen-space placement is unit-testable (Phase 3 labels
    /// and Ap/Pe markers ride on this).
    /// </summary>
    public static bool TryProjectToNdc(
        Vector3 renderPosition, in Matrix4x4 view, in Matrix4x4 projection, out Vector2 ndc)
    {
        Vector4 clip = Vector4.Transform(
            Vector4.Transform(new Vector4(renderPosition, 1f), view), projection);
        if (clip.W <= 1e-9f)
        {
            ndc = default;
            return false;
        }
        ndc = new Vector2(clip.X / clip.W, clip.Y / clip.W);
        return true;
    }

    /// <summary>
    /// Infinite-far-plane perspective projection for reversed-Z (Invariant 4):
    /// depth 1.0 exactly at the near plane, approaching 0.0 at infinity.
    /// Valid only with zero-to-one clip depth (glClipControl) and GREATER
    /// depth testing, both configured by <see cref="ForwardRenderer"/> and
    /// never revisited. Layout (row-vector): M33 = 0, M34 = −1, M43 = near.
    /// Derivation in PRECISION.md §7.
    /// </summary>
    public static Matrix4x4 BuildInfiniteReversedZProjection(
        double verticalFovRadians, double aspectRatio, double nearPlaneMeters)
    {
        if (verticalFovRadians is <= 0.0 or >= Math.PI || !double.IsFinite(verticalFovRadians))
            throw new ArgumentOutOfRangeException(nameof(verticalFovRadians));
        if (aspectRatio <= 0.0 || !double.IsFinite(aspectRatio))
            throw new ArgumentOutOfRangeException(nameof(aspectRatio));
        if (nearPlaneMeters <= 0.0 || !double.IsFinite(nearPlaneMeters))
            throw new ArgumentOutOfRangeException(nameof(nearPlaneMeters));

        double tanHalf = Math.Tan(verticalFovRadians * 0.5);
        float m11 = (float)(1.0 / (tanHalf * aspectRatio));
        float m22 = (float)(1.0 / tanHalf);

        return new Matrix4x4(
            m11, 0f, 0f, 0f,
            0f, m22, 0f, 0f,
            0f, 0f, 0f, -1f,
            0f, 0f, (float)nearPlaneMeters, 0f);
    }
}
