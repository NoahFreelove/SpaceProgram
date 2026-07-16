using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>Phase 9 stage 1 headless acceptance (PRECISION.md §31): patch
/// vertex accuracy in doubles, float-offset quantization bounds, hysteresis
/// (no split+merge of the same patch in a monotone sweep), selection
/// determinism, budget/depth-cap degradation, skirt geometry, and the
/// error metric's bound property.</summary>
public class LodSphereTests
{
    private const double TerraRadius = 6.371e6;

    // Viewport 1350 px tall, 60° vertical FOV — the demo configuration.
    private const double PixelsPerRadian = 1350.0 / (Math.PI / 3.0);

    private static Vec3d Reconstruct(in Vec3d origin, Vector3 offset) =>
        origin + new Vec3d(offset.X, offset.Y, offset.Z);

    // ------------------------------------------------------------------
    // Acceptance (b): vertices equal the analytic sphere in doubles; the
    // only loss is the float-offset quantization, bounded by patch size.
    // ------------------------------------------------------------------
    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(3, 4, 7, 12)]
    [InlineData(5, 12, 4000, 95)]
    [InlineData(1, 20, 1_000_000, 524_287)]
    public void PatchVertices_SitOnTheAnalyticSphere_ToQuantizationBound(
        int face, int depth, int x, int y)
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        LodPatch patch = geometry.BuildPatch(new LodPatchId(face, depth, x, y));

        int gridVerts = (geometry.GridSize + 1) * (geometry.GridSize + 1);
        double maxOffset = 0.0;
        for (int k = 0; k < gridVerts; k++)
            maxOffset = Math.Max(maxOffset, patch.Mesh.Positions[k].Length());
        // float quantization of the largest offset component, with slack
        // for the double->float rounding of three components.
        double quantization = Math.Max(1e-9, maxOffset) * Math.Pow(2.0, -23) * 4.0;

        for (int k = 0; k < gridVerts; k++)
        {
            double radius = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[k]).Length;
            Assert.True(Math.Abs(radius - TerraRadius) <= quantization + 1e-9 * TerraRadius,
                $"vertex {k}: |r|-R = {radius - TerraRadius} vs bound {quantization}");
        }
    }

    [Fact]
    public void OffsetQuantization_ShrinksWithDepth_PrecisionNeverBindsTheCap()
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        double previous = double.MaxValue;
        foreach (int depth in new[] { 0, 5, 10, 15, 20 })
        {
            LodPatch patch = geometry.BuildPatch(
                new LodPatchId(0, depth, (1 << depth) / 2, (1 << depth) / 2));
            double maxOffset = patch.Mesh.Positions.Max(p => (double)p.Length());
            double quantization = maxOffset * Math.Pow(2.0, -23);
            Assert.True(quantization < previous, "quantization must shrink with depth");
            previous = quantization;
        }
        Assert.True(previous < 1e-5, $"depth-20 quantization {previous} m should be micrometers");
    }

    // ------------------------------------------------------------------
    // Error metric: a true upper bound on the real geometric deviation.
    // ------------------------------------------------------------------
    [Theory]
    [InlineData(0, 2, 1, 2)]
    [InlineData(2, 6, 31, 40)]
    [InlineData(4, 10, 512, 700)]
    public void ErrorMetric_BoundsMeasuredEdgeMidpointSag(int face, int depth, int x, int y)
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        var id = new LodPatchId(face, depth, x, y);
        LodPatch patch = geometry.BuildPatch(id);
        int n = geometry.GridSize;

        // Metric's sagitta at unit distance: reconstruct from the public
        // ProjectedErrorPixels at a known camera (distance formula inverts).
        Vec3d center = LodSphereGeometry.PatchCenterDirection(id) * TerraRadius;
        Vec3d camera = center.Normalized() * (TerraRadius + 1.0e5);

        double measured = 0.0;
        for (int j = 0; j <= n; j++)
            for (int i = 0; i < n; i++)
            {
                Vec3d a = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i]);
                Vec3d b = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i + 1]);
                measured = Math.Max(measured, TerraRadius - ((a + b) * 0.5).Length);
            }

        // Recover the metric's per-depth sagitta bound from a distant
        // camera (there the metric's distance term is |cam − center| to
        // 0.1% — division inverts cleanly) and assert it BOUNDS the
        // measured deviation: the metric may be conservative, never
        // optimistic. Near-camera values stay finite via the 1 m floor.
        Vec3d far = center.Normalized() * (TerraRadius * 1_000.0);
        double farPx = geometry.ProjectedErrorPixels(id, far, PixelsPerRadian);
        double boundSagitta = farPx / PixelsPerRadian * (far - center).Length;
        Assert.True(measured <= boundSagitta * 1.01,
            $"measured sag {measured} m exceeds metric bound {boundSagitta} m");
        Assert.True(double.IsFinite(
            geometry.ProjectedErrorPixels(id, camera, PixelsPerRadian)));
    }

    // ------------------------------------------------------------------
    // Acceptance (d): hysteresis — a monotone zoom never both splits and
    // merges the same patch; selection is deterministic run-to-run.
    // ------------------------------------------------------------------
    [Fact]
    public void MonotoneZoomIn_NeverMergesAnySplitPatch()
    {
        var geometry = new LodSphereGeometry(TerraRadius, patchBudget: 512);
        Vec3d direction = new Vec3d(0.3, 0.5, 0.81).Normalized();

        var everSplit = new HashSet<LodPatchId>();
        IReadOnlyList<LodPatchId> previous = [];
        foreach (double altitude in ZoomInAltitudes())
        {
            geometry.Update(direction * (TerraRadius + altitude), PixelsPerRadian);
            var current = geometry.Selected.ToList();

            foreach (LodPatchId id in previous)
                if (current.Contains(id.Child(0)))
                    everSplit.Add(id);                      // id split this step
            foreach (LodPatchId id in current)
                if (previous.Contains(id.Child(0)))
                    Assert.Fail($"patch {id} merged during a monotone zoom-in");
            previous = current;
        }
        Assert.NotEmpty(everSplit);                         // the sweep did split
    }

    [Fact]
    public void SelectionSequence_IsDeterministicAcrossRuns()
    {
        List<List<LodPatchId>> Run()
        {
            var geometry = new LodSphereGeometry(TerraRadius, patchBudget: 512);
            Vec3d direction = new Vec3d(-0.6, 0.2, 0.77).Normalized();
            var sequence = new List<List<LodPatchId>>();
            foreach (double altitude in ZoomInAltitudes())
            {
                geometry.Update(direction * (TerraRadius + altitude), PixelsPerRadian);
                sequence.Add(geometry.Selected.ToList());
            }
            return sequence;
        }

        List<List<LodPatchId>> first = Run(), second = Run();
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
            Assert.Equal(first[i], second[i]);
    }

    private static IEnumerable<double> ZoomInAltitudes()
    {
        // 1e9 m down to 5 m, 60 log-spaced steps — strictly monotone.
        for (int i = 0; i <= 60; i++)
            yield return 1.0e9 * Math.Pow(5.0 / 1.0e9, i / 60.0);
    }

    // ------------------------------------------------------------------
    // Budget and depth cap: graceful degradation, never an exception.
    // ------------------------------------------------------------------
    [Theory]                       // review wf_e321b7ba: the DFS budget
    [InlineData(6)]                // check overshot by pending siblings —
    [InlineData(24)]               // the cube-corner camera is the case the
    [InlineData(64)]               // original UnitX-only pin never exercised
    public void PatchBudget_IsAHardCap_EvenAtCubeCornerCameras(int budget)
    {
        var geometry = new LodSphereGeometry(TerraRadius, patchBudget: budget);
        Vec3d direction = new Vec3d(1.0, 1.0, 1.0).Normalized();
        foreach (double altitude in ZoomInAltitudes())
        {
            geometry.Update(direction * (TerraRadius + altitude), PixelsPerRadian);
            Assert.InRange(geometry.Selected.Count, 1, budget);
        }
    }

    // Review wf_e321b7ba: the monotone-zoom pin cannot detect hysteresis
    // removal (merges are geometrically impossible while every distance
    // shrinks). This one can: a patch split at high error must STAY split
    // when the error drops into the (Merge, Split) band, while a FRESH
    // selection at the same camera must NOT split it.
    [Fact]
    public void Hysteresis_HoldsASplitPatch_InsideTheBand()
    {
        var geometry = new LodSphereGeometry(TerraRadius, patchBudget: 4096);
        var id = ContainingPatch(ProbeDirection, 6);
        Vec3d center = LodSphereGeometry.PatchCenterDirection(id) * TerraRadius;

        double AltitudeForError(double px)
        {
            // Invert the metric along the radial through the patch center:
            // distance = sag·ppr/px + bound + sag, camera colinear with center.
            Vec3d far = center.Normalized() * (TerraRadius * 1_000.0);
            double sag = geometry.ProjectedErrorPixels(id, far, PixelsPerRadian)
                / PixelsPerRadian * (far - center).Length;
            double bound = (TerraRadius * 1_000.0 - TerraRadius)
                - (sag * PixelsPerRadian
                    / geometry.ProjectedErrorPixels(id, far, PixelsPerRadian) - sag)
                + 0.0;   // bound folded below via direct solve instead
            return sag * PixelsPerRadian / px + sag;   // distance term target
        }
        // Solve altitudes so the patch's error is ~1.3 px, then ~0.7 px.
        double altSplit = SolveAltitude(geometry, id, 1.3);
        double altBand = SolveAltitude(geometry, id, 0.7);
        Assert.True(altBand > altSplit);

        Vec3d dir = center.Normalized();
        geometry.Update(dir * (TerraRadius + altSplit), PixelsPerRadian);
        Assert.DoesNotContain(id, geometry.Selected);          // split away
        Assert.Contains(geometry.Selected, p => IsDescendant(p, id));

        geometry.Update(dir * (TerraRadius + altBand), PixelsPerRadian);
        Assert.DoesNotContain(id, geometry.Selected);          // HELD split
        Assert.Contains(geometry.Selected, p => IsDescendant(p, id));

        var fresh = new LodSphereGeometry(TerraRadius, patchBudget: 4096);
        fresh.Update(dir * (TerraRadius + altBand), PixelsPerRadian);
        Assert.Contains(id, fresh.Selected);                   // fresh: a leaf
    }

    private static double SolveAltitude(
        LodSphereGeometry geometry, in LodPatchId id, double targetPx)
    {
        Vec3d dir = LodSphereGeometry.PatchCenterDirection(id);
        double lo = 1.0, hi = 1.0e9;
        for (int i = 0; i < 200; i++)
        {
            double mid = Math.Sqrt(lo * hi);
            double px = geometry.ProjectedErrorPixels(
                id, dir * (TerraRadius + mid), PixelsPerRadian);
            if (px > targetPx) lo = mid; else hi = mid;
        }
        return Math.Sqrt(lo * hi);
    }

    private static bool IsDescendant(LodPatchId node, in LodPatchId ancestor)
    {
        if (node.Face != ancestor.Face || node.Depth <= ancestor.Depth)
            return false;
        int shift = node.Depth - ancestor.Depth;
        return node.X >> shift == ancestor.X && node.Y >> shift == ancestor.Y;
    }

    private static readonly Vec3d ProbeDirection = new Vec3d(0.2, 0.05, 1.0).Normalized();

    /// <summary>The patch at <paramref name="depth"/> containing a +Z-face
    /// direction (test helper mirrors FaceDirection's face-4 inverse).</summary>
    private static LodPatchId ContainingPatch(in Vec3d direction, int depth)
    {
        double u = direction.X / direction.Z, v = direction.Y / direction.Z;
        int cells = 1 << depth;
        int x = Math.Clamp((int)((u + 1.0) / 2.0 * cells), 0, cells - 1);
        int y = Math.Clamp((int)((v + 1.0) / 2.0 * cells), 0, cells - 1);
        return new LodPatchId(4, depth, x, y);
    }

    // ------------------------------------------------------------------
    // Review wf_e321b7ba: winding and skirt double-sidedness were unpinned
    // (an index swap hiding half the planet survived the suite).
    // ------------------------------------------------------------------
    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(1, 3, 5, 2)]
    [InlineData(2, 7, 100, 63)]
    [InlineData(3, 1, 0, 1)]
    [InlineData(4, 5, 17, 30)]
    [InlineData(5, 2, 3, 0)]
    public void GridTriangles_WindOutward_SkirtsAreDoubleSided(
        int face, int depth, int x, int y)
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        int n = geometry.GridSize;
        LodPatch patch = geometry.BuildPatch(new LodPatchId(face, depth, x, y));
        uint[] idx = patch.Mesh.Indices;

        int gridTriangles = n * n * 2;
        for (int t = 0; t < gridTriangles; t++)
            Assert.True(SignedOrientation(patch, idx, t) > 0.0,
                $"grid triangle {t} winds inward on face {face}");

        // Skirt walls sit in planes THROUGH THE ORIGIN (cube-face grid
        // lines are great circles), so an orientation-vs-radial test is
        // exactly degenerate there. Double-sidedness is combinatorial
        // instead: every skirt triangle's reversed twin must be emitted.
        var skirt = new Dictionary<(uint, uint, uint), int>();
        for (int t = gridTriangles; t < idx.Length / 3; t++)
        {
            var key = Canonical(idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]);
            skirt[key] = skirt.GetValueOrDefault(key) + 1;
        }
        Assert.NotEmpty(skirt);
        foreach (((uint a, uint b, uint c) key, int count) in skirt)
        {
            (uint, uint, uint) reversed = Canonical(key.c, key.b, key.a);
            Assert.True(skirt.GetValueOrDefault(reversed) == count,
                $"skirt triangle ({key.a},{key.b},{key.c}) lacks its reversed twin");
        }
    }

    private static (uint, uint, uint) Canonical(uint a, uint b, uint c)
    {
        // Rotation-normalize preserving cyclic order (orientation).
        if (a <= b && a <= c) return (a, b, c);
        if (b <= a && b <= c) return (b, c, a);
        return (c, a, b);
    }

    private static double SignedOrientation(LodPatch patch, uint[] idx, int triangle)
    {
        Vec3d a = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[idx[triangle * 3]]);
        Vec3d b = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[idx[triangle * 3 + 1]]);
        Vec3d c = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[idx[triangle * 3 + 2]]);
        Vec3d outwardDir = ((a + b + c) / 3.0).Normalized();
        return Vec3d.Dot(Vec3d.Cross(b - a, c - a), outwardDir);
    }

    // ------------------------------------------------------------------
    // Review wf_e321b7ba: acceptance (a)'s headline quantity, pinned — the
    // gap between a LANDED-style surface point and the drawn triangle
    // under the 5 m acceptance camera.
    // ------------------------------------------------------------------
    [Fact]
    public void GroundGap_UnderFiveMeterCamera_WithinSplitBudget()
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        Vec3d dir = ProbeDirection;
        geometry.Update(dir * (TerraRadius + 5.0), PixelsPerRadian);

        LodPatchId? containing = null;
        foreach (LodPatchId id in geometry.Selected)
            if (id.Face == 4 && Equals(ContainingPatch(dir, id.Depth), id))
                containing = id;
        Assert.NotNull(containing);
        LodPatch patch = geometry.BuildPatch(containing.Value);

        // Locate the cell triangle under dir and intersect the radial ray.
        int n = geometry.GridSize;
        int cells = 1 << containing.Value.Depth;
        double u = dir.X / dir.Z, v = dir.Y / dir.Z;
        double su = ((u + 1.0) / 2.0 * cells - containing.Value.X) * n;
        double sv = ((v + 1.0) / 2.0 * cells - containing.Value.Y) * n;
        int i = Math.Clamp((int)su, 0, n - 1), j = Math.Clamp((int)sv, 0, n - 1);
        double fu = su - i, fv = sv - j;
        Vec3d A = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i]);
        Vec3d B = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i + 1]);
        Vec3d C = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[(j + 1) * (n + 1) + i]);
        Vec3d D = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[(j + 1) * (n + 1) + i + 1]);
        (Vec3d p, Vec3d q, Vec3d r) = fu >= fv ? (A, B, D) : (A, D, C);

        Vec3d normal = Vec3d.Cross(q - p, r - p);
        double t = Vec3d.Dot(normal, p) / Vec3d.Dot(normal, dir);
        double gap = TerraRadius - t;   // triangle sits below the sphere

        // Bound: the split budget projected from the 5 m camera plus float
        // quantization slack — the acceptance (a) wording after wf_38cbf671.
        double budgetMeters = LodSphereGeometry.SplitPixels / PixelsPerRadian * 5.0;
        Assert.InRange(gap, -1e-4, budgetMeters + 1e-4);
    }

    // ------------------------------------------------------------------
    // Review wf_e321b7ba: skirts must cover the LOD deltas selection can
    // actually produce (measured 4 at defaults, 9 under starvation) — the
    // skirt depth must exceed the sagitta of a cell 10 levels coarser.
    // ------------------------------------------------------------------
    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    [InlineData(20)]
    public void SkirtDepth_CoversTenLevelCoarserNeighbors(int depth)
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        LodPatch patch = geometry.BuildPatch(
            new LodPatchId(0, depth, (1 << depth) / 3, (1 << depth) / 5));
        int n = geometry.GridSize;
        int gridVerts = (n + 1) * (n + 1);
        double skirtDepth = TerraRadius - Reconstruct(
            patch.OriginBodyFixed, patch.Mesh.Positions[gridVerts]).Length;

        int coarse = Math.Max(0, depth - 10);
        double coarseCellAngle = Math.Sqrt(2.0) * 2.0 * Math.Pow(0.5, coarse) / n;
        double coarseSagitta = TerraRadius * (1.0 - Math.Cos(coarseCellAngle / 2.0));
        Assert.True(skirtDepth >= coarseSagitta,
            $"skirt {skirtDepth} m < 10-level-coarser sagitta {coarseSagitta} m");
    }

    [Fact]
    public void DepthCap_IsReached_AndNeverExceeded_OnSurfaceCamera()
    {
        var geometry = new LodSphereGeometry(TerraRadius, maxDepth: 12, patchBudget: 2048);
        geometry.Update(new Vec3d(TerraRadius + 2.0, 0.0, 0.0), PixelsPerRadian);
        Assert.NotEmpty(geometry.Selected);
        Assert.Equal(12, geometry.Selected.Max(p => p.Depth));
    }

    [Fact]
    public void FarSideFaces_AreHorizonCulled()
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        geometry.Update(new Vec3d(TerraRadius * 100.0, 0.0, 0.0), PixelsPerRadian);
        Assert.NotEmpty(geometry.Selected);
        Assert.DoesNotContain(geometry.Selected, p => p.Face == 1);   // -X face hidden
    }

    // ------------------------------------------------------------------
    // Patch mesh integrity: validated topology, skirts strictly inside
    // the sphere, exact radial normals.
    // ------------------------------------------------------------------
    [Fact]
    public void PatchMesh_Validates_SkirtsSitInsideTheSphere()
    {
        var geometry = new LodSphereGeometry(TerraRadius);
        LodPatch patch = geometry.BuildPatch(new LodPatchId(2, 8, 100, 200));
        patch.Mesh.Validate();

        int n = geometry.GridSize;
        int gridVerts = (n + 1) * (n + 1);
        Assert.Equal(gridVerts + 4 * (n + 1), patch.Mesh.VertexCount);
        Assert.Equal(n * n * 2 + 4 * n * 4, patch.Mesh.TriangleCount);

        for (int k = gridVerts; k < patch.Mesh.VertexCount; k++)
        {
            double radius = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[k]).Length;
            Assert.True(radius < TerraRadius - 1e-4,
                $"skirt vertex {k} at {radius} not strictly inside R={TerraRadius}");
        }
        foreach (Vector3 normal in patch.Mesh.Normals)
            Assert.Equal(1.0f, normal.Length(), 3);
    }

    // ------------------------------------------------------------------
    // Phase 9b: terrain displacement — the drawn vertex IS the surface
    // function (acceptance i, first half), skirts swallow the relief.
    // ------------------------------------------------------------------
    [Fact]
    public void HeightFunction_DisplacesVertices_ToTheSurfaceExactly()
    {
        static double Height(Vec3d d) =>
            3000.0 * Math.Sin(3.0 * d.X + 2.0 * d.Y) * Math.Cos(4.0 * d.Z);
        var geometry = new LodSphereGeometry(
            TerraRadius, heightFunction: Height, heightAmplitude: 3000.0);
        var id = new LodPatchId(4, 6, 20, 33);
        LodPatch patch = geometry.BuildPatch(id);
        int n = geometry.GridSize;

        int gridVerts = (n + 1) * (n + 1);
        double maxOffset = 0.0;
        for (int k = 0; k < gridVerts; k++)
            maxOffset = Math.Max(maxOffset, patch.Mesh.Positions[k].Length());
        double quantization = maxOffset * Math.Pow(2.0, -23) * 4.0 + 1e-9 * TerraRadius;

        double cellsAcross = Math.Pow(2.0, id.Depth);
        double u0 = -1.0 + id.X * 2.0 / cellsAcross;
        double v0 = -1.0 + id.Y * 2.0 / cellsAcross;
        double step = 2.0 / cellsAcross / n;
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                Vec3d direction = LodSphereGeometry.FaceDirection(
                    id.Face, u0 + i * step, v0 + j * step);
                double expected = TerraRadius + Height(direction);
                double actual = Reconstruct(
                    patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i]).Length;
                Assert.True(Math.Abs(actual - expected) <= quantization,
                    $"vertex ({i},{j}): {actual} vs surface {expected}");
            }

        // Skirts sit below the lowest possible surface at their column.
        for (int k = gridVerts; k < patch.Mesh.VertexCount; k++)
        {
            double radius = Reconstruct(patch.OriginBodyFixed, patch.Mesh.Positions[k]).Length;
            Assert.True(radius < TerraRadius - 3000.0 + 1.0,
                $"skirt vertex {k} at {radius} above the amplitude floor");
        }
    }

    [Fact]
    public void Arguments_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(-1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(1.0, gridSize: 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(1.0, maxDepth: 40));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(1.0, patchBudget: 4));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new LodSphereGeometry(1.0, heightFunction: _ => 0.0, heightAmplitude: 0.0));

        var geometry = new LodSphereGeometry(TerraRadius);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => geometry.BuildPatch(new LodPatchId(6, 0, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => geometry.BuildPatch(new LodPatchId(0, 2, 4, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => geometry.Update(Vec3d.UnitX, double.NaN));
    }
}
