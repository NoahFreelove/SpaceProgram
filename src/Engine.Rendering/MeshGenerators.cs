using System;
using System.Numerics;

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
    /// UV sphere of radius 1, poles on local ±Y. UVs: equirectangular in
    /// the engine convention (§36) — V=0 at the +Y pole (image TOP maps to
    /// the north pole), U east-positive (increasing along a prograde
    /// body's spin direction) with the +X meridian at U=0. <i>(Amended
    /// Phase 6 round 5 from the never-sampled Phase 1 mapping — no shader
    /// read UVs before textures existed, so no rendered output changed.)</i>
    /// Normals equal normalized positions exactly. Pole rows contain the
    /// usual zero-area triangles of a UV sphere; they rasterize to nothing.
    /// </summary>
    /// <param name="longitudeSegments">Segments around the equator, ≥ 3.</param>
    /// <param name="latitudeSegments">Segments pole to pole, ≥ 2.</param>
    public static MeshData UvSphere(int longitudeSegments = 48, int latitudeSegments = 24)
    {
        if (longitudeSegments < 3)
            throw new ArgumentOutOfRangeException(nameof(longitudeSegments), longitudeSegments, "Need >= 3.");
        if (latitudeSegments < 2)
            throw new ArgumentOutOfRangeException(nameof(latitudeSegments), latitudeSegments, "Need >= 2.");

        int cols = longitudeSegments + 1;   // seam column duplicated for UVs
        int rows = latitudeSegments + 1;
        var positions = new Vector3[rows * cols];
        var normals = new Vector3[rows * cols];
        var uvs = new Vector2[rows * cols];

        for (int i = 0; i < rows; i++)
        {
            double theta = Math.PI * i / latitudeSegments;   // 0 at −Y pole
            double y = -Math.Cos(theta);
            double ringRadius = Math.Sin(theta);
            for (int j = 0; j < cols; j++)
            {
                double phi = 2.0 * Math.PI * j / longitudeSegments;
                var p = new Vector3(
                    (float)(ringRadius * Math.Cos(phi)),
                    (float)y,
                    (float)(ringRadius * Math.Sin(phi)));
                int index = i * cols + j;
                positions[index] = p;
                normals[index] = p;   // unit sphere: normal == position
                // Equirect (§36): φ increases toward +Z = WEST for a
                // prograde +Y spin (ω×r at +X points to −Z), so U runs
                // opposite j; i runs south→north, so V runs opposite i.
                uvs[index] = new Vector2(
                    1f - (float)j / longitudeSegments,
                    1f - (float)i / latitudeSegments);
            }
        }

        var indices = new uint[latitudeSegments * longitudeSegments * 6];
        int w = 0;
        for (int i = 0; i < latitudeSegments; i++)
        {
            for (int j = 0; j < longitudeSegments; j++)
            {
                uint a = (uint)(i * cols + j);           // (θ, φ)
                uint b = (uint)((i + 1) * cols + j);     // (θ+, φ)
                uint c = (uint)((i + 1) * cols + j + 1); // (θ+, φ+)
                uint d = (uint)(i * cols + j + 1);       // (θ, φ+)
                // CCW from outside (∂p/∂θ × ∂p/∂φ points outward):
                indices[w++] = a; indices[w++] = b; indices[w++] = d;
                indices[w++] = b; indices[w++] = c; indices[w++] = d;
            }
        }

        return new MeshData(positions, normals, uvs, indices);
    }

    /// <summary>
    /// Cube with edge length 1 (the contract's "1 m cube vessel" at scale 1),
    /// 24 vertices (per-face normals, no smoothing), per-face UVs [0,1]².
    /// </summary>
    public static MeshData Cube()
    {
        // Per face: normal n plus tangent/bitangent (t, b) with t × b = n,
        // corners at n/2 ± t/2 ± b/2 in CCW order seen from outside.
        Span<(Vector3 N, Vector3 T, Vector3 B)> faces =
        [
            (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
            (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX),
            (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY),
            (-Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
        ];

        var positions = new Vector3[24];
        var normals = new Vector3[24];
        var uvs = new Vector2[24];
        var indices = new uint[36];

        for (int f = 0; f < 6; f++)
        {
            (Vector3 n, Vector3 t, Vector3 b) = faces[f];
            Vector3 center = n * 0.5f;
            int v = f * 4;

            positions[v + 0] = center - t * 0.5f - b * 0.5f;
            positions[v + 1] = center + t * 0.5f - b * 0.5f;
            positions[v + 2] = center + t * 0.5f + b * 0.5f;
            positions[v + 3] = center - t * 0.5f + b * 0.5f;
            for (int k = 0; k < 4; k++)
                normals[v + k] = n;
            uvs[v + 0] = new Vector2(0f, 0f);
            uvs[v + 1] = new Vector2(1f, 0f);
            uvs[v + 2] = new Vector2(1f, 1f);
            uvs[v + 3] = new Vector2(0f, 1f);

            int w = f * 6;
            indices[w + 0] = (uint)(v + 0); indices[w + 1] = (uint)(v + 1); indices[w + 2] = (uint)(v + 2);
            indices[w + 3] = (uint)(v + 0); indices[w + 4] = (uint)(v + 2); indices[w + 5] = (uint)(v + 3);
        }

        return new MeshData(positions, normals, uvs, indices);
    }
}
