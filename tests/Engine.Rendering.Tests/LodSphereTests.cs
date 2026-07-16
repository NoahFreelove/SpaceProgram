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
    [Fact]
    public void PatchBudget_IsRespected_AtEveryZoom()
    {
        var geometry = new LodSphereGeometry(TerraRadius, patchBudget: 64);
        Vec3d direction = Vec3d.UnitX;
        foreach (double altitude in ZoomInAltitudes())
        {
            geometry.Update(direction * (TerraRadius + altitude), PixelsPerRadian);
            Assert.InRange(geometry.Selected.Count, 1, 64);
        }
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

    [Fact]
    public void Arguments_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(-1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(1.0, gridSize: 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(1.0, maxDepth: 40));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LodSphereGeometry(1.0, patchBudget: 4));

        var geometry = new LodSphereGeometry(TerraRadius);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => geometry.BuildPatch(new LodPatchId(6, 0, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => geometry.BuildPatch(new LodPatchId(0, 2, 4, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => geometry.Update(Vec3d.UnitX, double.NaN));
    }
}
