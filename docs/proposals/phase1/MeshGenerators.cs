// Phase 1 API proposal — signatures only, lives outside all csproj globs so
// main stays green. Moves into src/Engine.Rendering with implementations
// after architect approval (workflow contract: interface first).

namespace Engine.Rendering;

/// <summary>
/// Procedural unit-scale geometry (contract: no asset loading before
/// Phase 6). All output is centered on the local origin, CCW-wound,
/// with outward unit normals — sized to world scale via
/// <see cref="WorldTransform.UniformScale"/>, never by baking size into
/// vertices.
/// </summary>
public static class MeshGenerators
{
    /// <summary>
    /// UV sphere of radius 1, poles on local ±Y. UVs: longitude → U [0,1),
    /// latitude → V [0,1] (V=0 at −Y pole). Normals equal normalized
    /// positions exactly.
    /// </summary>
    /// <param name="longitudeSegments">Segments around the equator, ≥ 3.</param>
    /// <param name="latitudeSegments">Segments pole to pole, ≥ 2.</param>
    public static MeshData UvSphere(int longitudeSegments = 48, int latitudeSegments = 24);

    /// <summary>
    /// Cube with edge length 1 (the contract's "1 m cube vessel" at scale 1),
    /// 24 vertices (per-face normals, no smoothing), per-face UVs [0,1]².
    /// </summary>
    public static MeshData Cube();
}
