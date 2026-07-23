using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>Phase 6 round 5 acceptance (c): LOD patches now carry
/// equirectangular body-fixed UVs (§36) — v = colatitude/π (v = 0 at +Y),
/// u = east-positive longitude with the +X meridian at 0, unwrapped per
/// patch around its center so no patch contains a dateline jump
/// (GL_REPEAT resolves excursions outside [0,1]). UVs derive from the
/// PRE-displacement sphere direction, so terrain never moves them.</summary>
public class LodSphereUvTests
{
    private const double TerraRadius = 6.371e6;
    private const int Grid = 16;                     // 17×17 + 4×17 skirt
    private const int GridVerts = (Grid + 1) * (Grid + 1);

    private static LodSphereGeometry Sphere() => new(TerraRadius);

    private static int CenterIndex => (Grid / 2) * (Grid + 1) + Grid / 2;

    [Fact]
    public void PlusZFaceCenter_MapsToQuarterEastAndEquator()
    {
        // Direction (0,0,1): east-positive longitude from +X toward −Z
        // puts +Z three quarters east (or a quarter west): u = 0.75;
        // the equator sits at v = 0.5.
        LodPatch patch = Sphere().BuildPatch(new LodPatchId(4, 0, 0, 0));
        Vector2 uv = patch.Mesh.Uvs[CenterIndex];
        Assert.Equal(0.75f, uv.X, 1e-6f);
        Assert.Equal(0.5f, uv.Y, 1e-6f);
    }

    [Fact]
    public void PlusXFace_UnwrapsAcrossTheDateline_NoJump()
    {
        // The +X face contains the u = 0 wrap meridian. Per-patch unwrap
        // must produce a CONTINUOUS u field around the patch center (0):
        // negative excursions instead of 0.9…→0.1 jumps.
        LodPatch patch = Sphere().BuildPatch(new LodPatchId(0, 0, 0, 0));
        Vector2[] uvs = patch.Mesh.Uvs;

        Assert.Equal(0f, uvs[CenterIndex].X, 1e-6f);
        Assert.Equal(0.5f, uvs[CenterIndex].Y, 1e-6f);

        float min = float.MaxValue, max = float.MinValue;
        for (int j = 0; j <= Grid; j++)
            for (int i = 0; i <= Grid; i++)
            {
                float u = uvs[j * (Grid + 1) + i].X;
                min = MathF.Min(min, u);
                max = MathF.Max(max, u);
                if (i > 0)
                    Assert.True(MathF.Abs(u - uvs[j * (Grid + 1) + i - 1].X) < 0.05f,
                        $"u jump at grid ({i},{j})");
                if (j > 0)
                    Assert.True(MathF.Abs(u - uvs[(j - 1) * (Grid + 1) + i].X) < 0.05f,
                        $"u jump at grid ({i},{j})");
            }
        // The face spans ±45° of longitude: u must actually go negative
        // (the unwrap left [0,1]) and stay within the face's span.
        Assert.True(min < -0.05f, $"no negative unwrap (min {min})");
        Assert.InRange(min, -0.126f, 0f);
        Assert.InRange(max, 0f, 0.126f);
    }

    [Fact]
    public void PoleFace_FiniteEverywhere_PoleAtVZero()
    {
        LodPatch patch = Sphere().BuildPatch(new LodPatchId(2, 0, 0, 0));
        foreach (Vector2 uv in patch.Mesh.Uvs)
        {
            Assert.True(float.IsFinite(uv.X) && float.IsFinite(uv.Y));
            Assert.InRange(uv.Y, 0f, 0.5f);   // +Y face: northern hemisphere
        }
        Assert.Equal(0f, patch.Mesh.Uvs[CenterIndex].Y, 1e-6f);
    }

    [Fact]
    public void PolePatch_ContainsTheUnavoidableWrapSeam()
    {
        // Review wf_6e7139d4 finding: a patch that SURROUNDS a pole spans
        // all 360° of longitude, so even after the per-patch unwrap it must
        // contain ONE adjacent-vertex u jump of ~1 (the wrap seam crossing
        // the meridian opposite the patch center) — a separate phenomenon
        // from the pinch, and the reason §36 scopes "no u jump" to
        // NON-pole-containing patches. Pin reality so the scoped claim
        // stays honest.
        LodPatch patch = Sphere().BuildPatch(new LodPatchId(2, 0, 0, 0));
        Vector2[] uvs = patch.Mesh.Uvs;
        float maxJump = 0f;
        for (int j = 0; j <= Grid; j++)
            for (int i = 0; i <= Grid; i++)
            {
                float u = uvs[j * (Grid + 1) + i].X;
                if (i > 0)
                    maxJump = MathF.Max(maxJump, MathF.Abs(u - uvs[j * (Grid + 1) + i - 1].X));
                if (j > 0)
                    maxJump = MathF.Max(maxJump, MathF.Abs(u - uvs[(j - 1) * (Grid + 1) + i].X));
            }
        Assert.InRange(maxJump, 0.8f, 1.05f);
    }

    [Fact]
    public void SkirtVertices_CopyTheirEdgeUvs()
    {
        LodPatch patch = Sphere().BuildPatch(new LodPatchId(4, 2, 1, 2));
        Vector2[] uvs = patch.Mesh.Uvs;
        // Skirt edge 0 mirrors grid row j = 0 (the BuildPatch edge order).
        for (int i = 0; i <= Grid; i++)
            Assert.Equal(uvs[i], uvs[GridVerts + i]);
    }

    [Fact]
    public void TerrainDisplacement_DoesNotMoveUvs()
    {
        // UVs anchor to the sphere direction, not the displaced vertex —
        // bitwise identical with terrain on and off, while positions differ
        // (the fixture-power half of the assertion).
        var id = new LodPatchId(0, 3, 2, 5);
        LodPatch smooth = Sphere().BuildPatch(id);
        LodPatch rugged = new LodSphereGeometry(TerraRadius,
            heightFunction: d => 3000.0 * Math.Sin(50.0 * d.X) * Math.Cos(70.0 * d.Y),
            heightAmplitude: 3000.0).BuildPatch(id);

        Assert.Equal(smooth.Mesh.Uvs, rugged.Mesh.Uvs);
        Assert.NotEqual(smooth.Mesh.Positions, rugged.Mesh.Positions);
    }

    [Fact]
    public void DeepPatch_UvSpanMatchesItsAngularFootprint()
    {
        // A depth-6 patch spans 1/64 of a face edge (~0.7° of longitude at
        // the equator): its u range must be tiny and non-degenerate — the
        // convention keeps resolving as patches subdivide.
        int cells = 1 << 6;
        LodPatch patch = Sphere().BuildPatch(new LodPatchId(4, 6, cells / 2, cells / 2));
        float min = float.MaxValue, max = float.MinValue;
        for (int k = 0; k < GridVerts; k++)
        {
            min = MathF.Min(min, patch.Mesh.Uvs[k].X);
            max = MathF.Max(max, patch.Mesh.Uvs[k].X);
        }
        Assert.True(max > min, "degenerate u span");
        Assert.InRange(max - min, 1e-5f, 0.01f);
    }
}
