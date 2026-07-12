// Phase 1 API proposal — signatures only, lives outside all csproj globs so
// main stays green. Moves into src/Engine.Rendering with implementations
// after architect approval (workflow contract: interface first).

using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// World-space placement of one drawable: position and rotation in doubles
/// (Invariant 1), plus a uniform scale that maps the mesh's unit-sized local
/// geometry to world meters (a unit sphere becomes a planet via
/// <c>UniformScale = radiusMeters</c>).
/// </summary>
/// <remarks>
/// DECISION POINT (flagged for architect review): scale is a single uniform
/// double, not a Vec3d. Everything Phases 1–5 draw is uniformly scaled
/// (spheres by radius, the cube vessel 1:1), uniform scale keeps normal
/// transformation trivial (no inverse-transpose machinery), and widening to
/// non-uniform later is an additive change. Speculative generality declined
/// per Invariant 10.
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
    public static readonly WorldTransform Identity;
}
