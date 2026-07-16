using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>Quadtree address of one cubed-sphere patch: cube face 0–5,
/// subdivision depth, and (X, Y) cell in [0, 2^Depth). Phase 9.</summary>
public readonly record struct LodPatchId(int Face, int Depth, int X, int Y)
{
    /// <summary>The four children one depth down, in fixed (x, y) order —
    /// traversal order is part of the determinism contract.</summary>
    public LodPatchId Child(int i) =>
        new(Face, Depth + 1, X * 2 + (i & 1), Y * 2 + (i >> 1));
}

/// <summary>One buildable patch: a double-precision origin on the analytic
/// sphere (BODY-FIXED frame) plus its geometry as FLOAT OFFSETS from that
/// origin (PRECISION.md §31). The caller composes origin and offsets with
/// the body's world position and spin — origin in doubles through the
/// Invariant-2 conversion, offsets via the model matrix's rotation.</summary>
public sealed record LodPatch(LodPatchId Id, Vec3d OriginBodyFixed, MeshData Mesh);

/// <summary>
/// Chunked-LOD sphere geometry and patch selection (Phase 9, stage 1) —
/// pure math, no GL, fully unit-testable. Six cube-face root patches are
/// split while a patch's conservative screen-space geometric error bound
/// exceeds <see cref="SplitPixels"/>, with hysteresis (a split patch merges
/// only when its error falls below <see cref="MergePixels"/>) so a static
/// or monotone camera never oscillates. Selection is deterministic: fixed
/// traversal order, no wall-clock, no randomness (Invariant 6 applied to
/// rendering support code).
/// </summary>
/// <remarks>
/// Precision layout (PRECISION.md §31): patch vertices are computed on the
/// analytic sphere in doubles, then stored as float offsets from the patch
/// center — offsets are bounded by the patch size, so their quantization is
/// patchScale·2⁻²³ and SHRINKS with depth; precision never limits depth.
/// <see cref="MaxDepth"/> is a budget choice. Skirts: each patch edge drops
/// a ring pushed radially inward by 16× its own worst cell sagitta (+1 mm
/// floor), covering cracks against neighbors up to two LOD levels coarser;
/// the split criterion keeps live neighbor gaps under the pixel budget, so
/// skirts only need to catch what the metric already bounds.
/// </remarks>
public sealed class LodSphereGeometry
{
    /// <summary>Projected-error threshold above which a patch splits, px.</summary>
    public const double SplitPixels = 1.0;

    /// <summary>Threshold below which a previously-split patch merges, px.
    /// The gap to <see cref="SplitPixels"/> is the hysteresis band.</summary>
    public const double MergePixels = 0.45;

    private readonly double _radius;
    private readonly int _grid;
    private readonly int _maxDepth;
    private readonly int _budget;
    private readonly double[] _cellSagitta;     // worst per depth, meters
    private readonly double[] _boundRadius;     // patch bounding radius per depth
    private HashSet<LodPatchId> _splitNow = [];
    private HashSet<LodPatchId> _splitPrev = [];
    private readonly List<LodPatchId> _selected = [];

    public LodSphereGeometry(
        double radiusMeters, int gridSize = 16, int maxDepth = 20, int patchBudget = 640)
    {
        if (!double.IsFinite(radiusMeters) || radiusMeters <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (gridSize < 2 || (gridSize & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(gridSize),
                "Grid size must be even and >= 2 (skirt ring assumes shared edge parity).");
        if (maxDepth is < 0 or > 28)
            throw new ArgumentOutOfRangeException(nameof(maxDepth));
        if (patchBudget < 6)
            throw new ArgumentOutOfRangeException(nameof(patchBudget),
                "Budget below the six root patches cannot cover the sphere.");

        _radius = radiusMeters;
        _grid = gridSize;
        _maxDepth = maxDepth;
        _budget = patchBudget;
        _cellSagitta = new double[maxDepth + 1];
        _boundRadius = new double[maxDepth + 1];
        for (int d = 0; d <= maxDepth; d++)
        {
            // Conservative bounds (documented §31): cell angular size along
            // an axis is <= du = 2·2⁻ᵈ/N (d(atan u)/du <= 1), diagonal <= √2×.
            double cellDiagonalAngle = Math.Sqrt(2.0) * 2.0 * Math.Pow(0.5, d) / _grid;
            _cellSagitta[d] = _radius * (1.0 - Math.Cos(Math.Min(Math.PI, cellDiagonalAngle) / 2.0));
            double patchHalfDiagonal = Math.Min(Math.PI, Math.Sqrt(2.0) * Math.Atan(Math.Pow(0.5, d)));
            _boundRadius[d] = _radius * Math.Sin(Math.Min(Math.PI / 2.0, patchHalfDiagonal));
        }
    }

    /// <summary>Radius of the analytic sphere, meters.</summary>
    public double Radius => _radius;

    /// <summary>Vertices per patch edge (cells + 1 along each axis).</summary>
    public int GridSize => _grid;

    /// <summary>Budget-chosen maximum subdivision depth (§31).</summary>
    public int MaxDepth => _maxDepth;

    /// <summary>The patches selected by the last <see cref="Update"/>, in
    /// deterministic traversal order.</summary>
    public IReadOnlyList<LodPatchId> Selected => _selected;

    /// <summary>
    /// Reselects patches for a camera at <paramref name="cameraBodyFixed"/>
    /// (BODY-FIXED frame, meters from the body center) with
    /// <paramref name="pixelsPerRadian"/> = viewportHeightPx / verticalFovRad.
    /// Patches wholly beyond the horizon are culled. Splitting stops at
    /// <see cref="MaxDepth"/> or when the budget would be exceeded —
    /// graceful degradation, never an exception (same stance as §21's
    /// point cap).
    /// </summary>
    public void Update(in Vec3d cameraBodyFixed, double pixelsPerRadian)
    {
        if (!double.IsFinite(pixelsPerRadian) || pixelsPerRadian <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(pixelsPerRadian));

        (_splitPrev, _splitNow) = (_splitNow, _splitPrev);
        _splitNow.Clear();
        _selected.Clear();

        double cameraDistance = cameraBodyFixed.Length;
        // acos(R/|cam|) is the horizon angle from the body center; patches
        // whose center direction sits further than horizon + their angular
        // radius from the camera direction cannot show any pixel.
        double horizonAngle = cameraDistance > _radius
            ? Math.Acos(_radius / cameraDistance)
            : 0.0;
        Vec3d cameraDirection = cameraDistance > 0.0
            ? cameraBodyFixed / cameraDistance : Vec3d.UnitX;

        int leafCount = 0;
        for (int face = 0; face < 6; face++)
            Visit(new LodPatchId(face, 0, 0, 0),
                cameraBodyFixed, cameraDirection, horizonAngle, pixelsPerRadian, ref leafCount);
    }

    private void Visit(
        in LodPatchId id, in Vec3d camera, in Vec3d cameraDirection,
        double horizonAngle, double pixelsPerRadian, ref int leafCount)
    {
        Vec3d centerDirection = PatchCenterDirection(id);
        double patchAngularRadius = Math.Sqrt(2.0) * Math.Atan(Math.Pow(0.5, id.Depth));
        double angleToCamera = Math.Acos(Math.Clamp(
            Vec3d.Dot(centerDirection, cameraDirection), -1.0, 1.0));
        if (angleToCamera - patchAngularRadius > horizonAngle + 1e-9)
            return;                                   // fully beyond the horizon

        double errorPx = ProjectedErrorPixels(id, camera, pixelsPerRadian);
        double threshold = _splitPrev.Contains(id) ? MergePixels : SplitPixels;
        bool split = id.Depth < _maxDepth
                     && errorPx > threshold
                     && leafCount + 4 <= _budget;     // graceful budget stop
        if (split)
        {
            _splitNow.Add(id);
            for (int i = 0; i < 4; i++)
                Visit(id.Child(i), camera, cameraDirection,
                    horizonAngle, pixelsPerRadian, ref leafCount);
            return;
        }

        _selected.Add(id);
        leafCount++;
    }

    /// <summary>Conservative screen-space bound, px, on the worst geometric
    /// deviation between this patch's triangles and the analytic sphere,
    /// seen from <paramref name="camera"/> (body-fixed, meters).</summary>
    public double ProjectedErrorPixels(
        in LodPatchId id, in Vec3d camera, double pixelsPerRadian)
    {
        double sagitta = _cellSagitta[id.Depth];
        Vec3d center = PatchCenterDirection(id) * _radius;
        double distance = Math.Max(1.0,
            (camera - center).Length - _boundRadius[id.Depth] - sagitta);
        return sagitta / distance * pixelsPerRadian;
    }

    /// <summary>Unit direction (doubles) of the patch center on the sphere.</summary>
    public static Vec3d PatchCenterDirection(in LodPatchId id)
    {
        double cells = Math.Pow(2.0, id.Depth);
        double u = -1.0 + (id.X + 0.5) * 2.0 / cells;
        double v = -1.0 + (id.Y + 0.5) * 2.0 / cells;
        return FaceDirection(id.Face, u, v);
    }

    /// <summary>Cube-face (u, v) ∈ [−1, 1]² to unit-sphere direction, in
    /// doubles. Face bases are right-handed with right × up = outward, so
    /// the (u, v) grid winds counter-clockwise seen from outside.</summary>
    public static Vec3d FaceDirection(int face, double u, double v)
    {
        Vec3d raw = face switch
        {
            0 => new Vec3d(1.0, v, -u),     // +X
            1 => new Vec3d(-1.0, v, u),     // -X
            2 => new Vec3d(u, 1.0, -v),     // +Y
            3 => new Vec3d(u, -1.0, v),     // -Y
            4 => new Vec3d(u, v, 1.0),      // +Z
            5 => new Vec3d(-u, v, -1.0),    // -Z
            _ => throw new ArgumentOutOfRangeException(nameof(face)),
        };
        return raw.Normalized();
    }

    /// <summary>
    /// Builds one patch: origin = the patch-center point on the analytic
    /// sphere (doubles, body-fixed), vertices = float offsets from it,
    /// normals = exact radial directions, plus the skirt ring. All vertex
    /// math runs in doubles; floats appear only in the final offsets —
    /// the render-facing boundary (Invariant 1).
    /// </summary>
    public LodPatch BuildPatch(in LodPatchId id)
    {
        if ((uint)id.Face > 5 || id.Depth < 0 || id.Depth > _maxDepth
            || (uint)id.X >= (uint)(1 << id.Depth) || (uint)id.Y >= (uint)(1 << id.Depth))
            throw new ArgumentOutOfRangeException(nameof(id));

        int n = _grid;
        double cells = Math.Pow(2.0, id.Depth);
        double u0 = -1.0 + id.X * 2.0 / cells;
        double v0 = -1.0 + id.Y * 2.0 / cells;
        double step = 2.0 / cells / n;
        Vec3d origin = PatchCenterDirection(id) * _radius;

        int gridVerts = (n + 1) * (n + 1);
        int skirtVerts = 4 * (n + 1);
        var positions = new Vector3[gridVerts + skirtVerts];
        var normals = new Vector3[gridVerts + skirtVerts];
        var uvs = new Vector2[gridVerts + skirtVerts];
        var directions = new Vec3d[gridVerts];   // doubles kept for the skirt pass

        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                Vec3d direction = FaceDirection(id.Face, u0 + i * step, v0 + j * step);
                Vec3d offset = direction * _radius - origin;   // doubles first
                int k = j * (n + 1) + i;
                directions[k] = direction;
                positions[k] = CameraRelative.ToRenderDirection(offset);
                normals[k] = CameraRelative.ToRenderDirection(direction);
                uvs[k] = new Vector2(i / (float)n, j / (float)n);
            }

        // Skirt ring: edge vertices duplicated and pushed radially inward
        // far enough to cover a neighbor two LOD levels coarser (§31).
        double skirtDepth = 16.0 * _cellSagitta[id.Depth] + 1e-3;
        double skirtScale = Math.Max(0.0, 1.0 - skirtDepth / _radius);
        Span<int> edgeStart = stackalloc int[4];
        int cursor = gridVerts;
        for (int edge = 0; edge < 4; edge++)
        {
            edgeStart[edge] = cursor;
            for (int i = 0; i <= n; i++)
            {
                int k = edge switch
                {
                    0 => i,                       // v = v0 (bottom), left→right
                    1 => n * (n + 1) + i,         // v = v1 (top), left→right
                    2 => i * (n + 1),             // u = u0 (left), bottom→top
                    _ => i * (n + 1) + n,         // u = u1 (right), bottom→top
                };
                Vec3d direction = directions[k];
                Vec3d offset = direction * (_radius * skirtScale) - origin;
                positions[cursor] = CameraRelative.ToRenderDirection(offset);
                normals[cursor] = normals[k];
                uvs[cursor] = uvs[k];
                cursor++;
            }
        }

        var indices = new List<uint>(n * n * 6 + 4 * n * 12);
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                uint a = (uint)(j * (n + 1) + i);
                uint b = a + 1;
                uint c = a + (uint)(n + 1);
                uint d = c + 1;
                indices.AddRange([a, b, d, a, d, c]);   // CCW from outside
            }
        for (int edge = 0; edge < 4; edge++)
            for (int i = 0; i < n; i++)
            {
                uint top0 = edge switch
                {
                    0 => (uint)i,
                    1 => (uint)(n * (n + 1) + i),
                    2 => (uint)(i * (n + 1)),
                    _ => (uint)(i * (n + 1) + n),
                };
                uint top1 = edge switch
                {
                    0 => top0 + 1,
                    1 => top0 + 1,
                    2 => top0 + (uint)(n + 1),
                    _ => top0 + (uint)(n + 1),
                };
                uint bottom0 = (uint)(edgeStart[edge] + i);
                uint bottom1 = bottom0 + 1;
                // Skirt walls are emitted DOUBLE-SIDED (both windings):
                // backface culling is on, crack viewing direction is
                // arbitrary, and per-edge winding bookkeeping is the kind
                // of off-by-one a review finds — 2×4·N extra hidden quads
                // per patch are cheaper than being clever (§31).
                indices.AddRange([top0, top1, bottom1, top0, bottom1, bottom0]);
                indices.AddRange([top0, bottom1, top1, top0, bottom0, bottom1]);
            }

        var mesh = new MeshData(positions, normals, uvs, [.. indices]);
        return new LodPatch(id, origin, mesh);
    }
}
