using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// The camera as the renderer consumes it, in world space and doubles.
/// The renderer converts to float internally: position via
/// <see cref="CameraRelative"/> (every draw is expressed relative to this
/// position — Invariant 2), orientation via a rotation-only view matrix
/// (the camera sits at the render-space origin by construction, so the view
/// matrix has no translation to lose precision in).
/// </summary>
/// <param name="WorldPosition">Camera position, meters.</param>
/// <param name="WorldOrientation">Camera orientation (unit QuatD); camera
/// looks down its local −Z, +Y up (Phase 0 frame convention).</param>
/// <param name="VerticalFovRadians">Vertical field of view. Radians
/// (Invariant 8 — degrees exist only at UI display boundaries).</param>
/// <param name="NearPlaneMeters">Near clip distance. With reversed-Z and an
/// infinite far plane (Invariant 4) small values are cheap; 0.05–0.5 m is
/// the expected range for vessel-scale scenes.</param>
public readonly record struct CameraState(
    Vec3d WorldPosition,
    QuatD WorldOrientation,
    double VerticalFovRadians,
    double NearPlaneMeters);

/// <summary>
/// Everything frame-global the renderer needs at
/// <see cref="ForwardRenderer.BeginFrame"/>.
/// </summary>
/// <remarks>
/// The sun enters as a world POSITION, not a direction (architect-approved).
/// The contract's "single directional light (the sun)" is honored per
/// object: the renderer computes each draw's light direction toward the sun
/// in doubles, then narrows via the chokepoint. A single frame-global
/// direction would light planets on opposite sides of the sun from the same
/// side.
/// </remarks>
/// <param name="Camera">The active camera.</param>
/// <param name="SunWorldPosition">World-space position of the sun,
/// meters — the single light source.</param>
public readonly record struct FrameContext(
    CameraState Camera,
    Vec3d SunWorldPosition);
