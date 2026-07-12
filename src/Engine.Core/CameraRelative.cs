using System.Numerics;

namespace Engine.Core;

/// <summary>
/// The one and only double→float boundary in the codebase (Invariant 2).
/// Every render-facing <see cref="Vector3"/>/<see cref="Quaternion"/> is
/// produced here; no other file in Engine.Core, Engine.Sim, or
/// Engine.Rendering may cast world-space doubles to float.
/// </summary>
/// <remarks>
/// <para>
/// This is also the only file in Engine.Core that references
/// <c>System.Numerics</c>, which makes the invariant mechanically auditable:
/// <c>grep</c> for <c>float</c>/<c>Vector3</c> under /src outside this file
/// and Engine.Rendering/Platform should return nothing.
/// </para>
/// <para>
/// Precision contract (Phase 0 acceptance, PRECISION.md §1): with camera and
/// target both at magnitude ~1e9 m and 5 m apart, the double subtraction is
/// exact (Sterbenz) or within half a double-ULP of ~1e9 (≈1.2e-7 m), so the
/// narrowed result is within one FP32 ULP of the true offset. Doubles carry
/// ~1e-7 m of resolution at 1e9 m and ~1e-4 m at 1e12 m; the near-camera
/// difference is where all the precision concentrates, which is the entire
/// point of camera-relative rendering.
/// </para>
/// </remarks>
public static class CameraRelative
{
    /// <summary>
    /// THE conversion: <c>(Vector3)(worldPosition − cameraWorldPosition)</c>,
    /// subtraction performed in doubles, narrowing performed last. All
    /// geometry destined for the GPU routes through this function.
    /// </summary>
    /// <param name="worldPosition">World-space position, meters.</param>
    /// <param name="cameraWorldPosition">World-space position of the active
    /// camera, meters. The caller (Engine.Rendering's frame setup) supplies
    /// the same camera position for every conversion within a frame.</param>
    /// <returns>Camera-relative position in meters, safe for FP32.</returns>
    public static Vector3 ToRenderPosition(in Vec3d worldPosition, in Vec3d cameraWorldPosition)
    {
        double dx = worldPosition.X - cameraWorldPosition.X;
        double dy = worldPosition.Y - cameraWorldPosition.Y;
        double dz = worldPosition.Z - cameraWorldPosition.Z;
        return new Vector3((float)dx, (float)dy, (float)dz);
    }

    /// <summary>
    /// Narrows a direction or other small local-magnitude vector (unit vectors,
    /// vertex normals, camera-local offsets) to float. MUST NOT be fed absolute
    /// world positions — those go through <see cref="ToRenderPosition"/>. This
    /// differently-named method exists so misuse is visible at the call site.
    /// </summary>
    public static Vector3 ToRenderDirection(in Vec3d worldDirection) =>
        new((float)worldDirection.X, (float)worldDirection.Y, (float)worldDirection.Z);

    /// <summary>
    /// Narrows a unit rotation to a float quaternion (e.g. the camera's
    /// orientation for building the rotation-only view matrix — the
    /// camera-relative view matrix has no translation). Components pass
    /// through unchanged: a single rotation's action is convention-independent.
    /// The Hamilton-vs-System.Numerics difference appears only when COMPOSING
    /// quaternions; render-side code must not compose world rotations — it
    /// composes matrices built from converted values instead.
    /// </summary>
    public static Quaternion ToRenderRotation(in QuatD worldRotation) =>
        new((float)worldRotation.X, (float)worldRotation.Y, (float)worldRotation.Z, (float)worldRotation.W);
}
