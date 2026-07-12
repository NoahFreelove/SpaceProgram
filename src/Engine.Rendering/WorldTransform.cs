using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// World-space placement of one drawable: position and rotation in doubles
/// (Invariant 1), plus a uniform scale that maps the mesh's unit-sized local
/// geometry to world meters (a unit sphere becomes a planet via
/// <c>UniformScale = radiusMeters</c>).
/// </summary>
/// <remarks>
/// Scale is a single uniform double, not a Vec3d (architect-approved).
/// Everything Phases 1–5 draw is uniformly scaled, uniform scale keeps
/// normal transformation trivial (no inverse-transpose machinery), and
/// widening to non-uniform later is an additive change. Speculative
/// generality declined per Invariant 10.
/// </remarks>
/// <param name="Position">World position, meters.</param>
/// <param name="Rotation">World orientation (unit QuatD).</param>
/// <param name="UniformScale">Local-unit → meters factor, &gt; 0.</param>
public readonly record struct WorldTransform(
    Vec3d Position,
    QuatD Rotation,
    double UniformScale)
{
    /// <summary>Identity pose at the origin, scale 1.</summary>
    public static readonly WorldTransform Identity = new(Vec3d.Zero, QuatD.Identity, 1.0);
}
