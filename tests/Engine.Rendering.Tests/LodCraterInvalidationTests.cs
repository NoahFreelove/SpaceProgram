using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>
/// Phase 13a Task 9 (addendum §3.7/A12): the LOD invalidation surface a
/// crater-adding demo uses to drop stale cached patch buffers.
/// <see cref="LodSphereGeometry.PatchIntersectsCap"/> is pure and fully
/// headless-testable; <see cref="LodSphereRenderer.InvalidatePatchesWithin"/>
/// wraps real GL mesh buffers (<see cref="Mesh"/> is constructible only via
/// <see cref="ForwardRenderer.CreateMesh"/>, which needs a live GL context)
/// so its end-to-end behavior cannot run in this headless suite — no GL
/// context exists here, and none of the other 118 pre-existing
/// Engine.Rendering.Tests instantiate <see cref="ForwardRenderer"/> either.
/// The count it returns is exactly <c>Count(cached ids satisfying the
/// predicate)</c>, so the predicate tests below are the correctness
/// evidence for acceptance (e)'s count; the renderer method is a thin,
/// directly-inspectable wrapper (see LodSphereRenderer.cs) reusing the
/// pre-existing per-frame eviction path.
/// </summary>
public class LodCraterInvalidationTests
{
    private const double TerraRadius = 6.371e6;

    private static Vec3d Reconstruct(in Vec3d origin, Vector3 offset) =>
        origin + new Vec3d(offset.X, offset.Y, offset.Z);

    // ------------------------------------------------------------------
    // Test 1 — predicate: a cap on a face center at depth 3 intersects
    // EXACTLY the 4 patches sharing that center point as a shared corner.
    // Expected set computed by an offline Python replica of the exact
    // same formula (face directions, patch-center direction, corner
    // angular radius) enumerated over all 6 faces x 8x8 depth-3 patches —
    // see task-9 notes; margins are wide (included angle 0.1750 rad vs.
    // sum-bound 0.2250 rad; nearest excluded 0.3764 rad vs. bound 0.2151
    // rad), nowhere near the epsilon slack, so this is not a knife-edge
    // pin.
    // ------------------------------------------------------------------
    [Fact]
    public void Predicate_CapOnFaceCenterAtDepth3_IntersectsExactlyTheFourSharingPatches()
    {
        Vec3d capCenter = LodSphereGeometry.FaceDirection(4, 0.0, 0.0);   // face 4 center
        const double capRadius = 0.05;   // rad — small vs. a depth-3 cell (~0.17 rad)

        var actual = new List<LodPatchId>();
        for (int face = 0; face < 6; face++)
        {
            int cells = 1 << 3;
            for (int x = 0; x < cells; x++)
                for (int y = 0; y < cells; y++)
                {
                    var id = new LodPatchId(face, 3, x, y);
                    if (LodSphereGeometry.PatchIntersectsCap(id, capCenter, capRadius))
                        actual.Add(id);
                }
        }

        var expected = new[]
        {
            new LodPatchId(4, 3, 3, 3),
            new LodPatchId(4, 3, 3, 4),
            new LodPatchId(4, 3, 4, 3),
            new LodPatchId(4, 3, 4, 4),
        };
        Assert.Equal(4, actual.Count);   // acceptance (e) count-pin
        Assert.Equal(expected.OrderBy(i => (i.Face, i.X, i.Y)),
            actual.OrderBy(i => (i.Face, i.X, i.Y)));
    }

    // ------------------------------------------------------------------
    // Test 2 — conservativeness: every one of 200 deterministic sample
    // directions strictly inside (or on the boundary of) a cap lands in
    // some depth-7 patch; the predicate must be true for ALL of them
    // (never a false negative). No RNG: 10 concentric rings x 20 fixed
    // azimuths around the cap center, radii stepping linearly from
    // capRadius/10 up to capRadius (the boundary case).
    // ------------------------------------------------------------------
    [Fact]
    public void Predicate_IsConservative_ForADeterministicGridOfDirectionsInsideTheCap()
    {
        Vec3d capCenter = new Vec3d(1.0, 0.15, 0.1).Normalized();
        const double capRadius = 0.1;   // rad
        const int depth = 7;

        // Orthonormal tangent basis at capCenter (any stable reference
        // axis works; capCenter is far from UnitX-parallel here).
        Vec3d reference = Math.Abs(capCenter.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY;
        Vec3d e1 = Vec3d.Cross(capCenter, reference).Normalized();
        Vec3d e2 = Vec3d.Cross(capCenter, e1);

        int sampleCount = 0;
        for (int ring = 1; ring <= 10; ring++)
        {
            double theta = capRadius * ring / 10.0;
            for (int i = 0; i < 20; i++)
            {
                double phi = 2.0 * Math.PI * i / 20.0;
                Vec3d direction = (capCenter * Math.Cos(theta)
                    + (e1 * Math.Cos(phi) + e2 * Math.Sin(phi)) * Math.Sin(theta)).Normalized();
                sampleCount++;

                LodPatchId id = ContainingPatch(direction, depth);
                Assert.True(LodSphereGeometry.PatchIntersectsCap(id, capCenter, capRadius),
                    $"sample {ring}/{i} direction {direction} in patch {id} failed the cap predicate");
            }
        }
        Assert.Equal(200, sampleCount);
    }

    /// <summary>Walks the cube-sphere quadtree by construction: inverts a
    /// direction to its owning face + (u, v), then floors into the
    /// (X, Y) cell at <paramref name="depth"/> — the general (any-face)
    /// counterpart of LodSphereTests' face-4-only ContainingPatch helper.
    /// This is test-side reference logic, independent of
    /// <see cref="LodSphereGeometry.PatchIntersectsCap"/>'s implementation.</summary>
    private static LodPatchId ContainingPatch(in Vec3d direction, int depth)
    {
        (int face, double u, double v) = InvertToFaceUv(direction);
        int cells = 1 << depth;
        int x = Math.Clamp((int)((u + 1.0) / 2.0 * cells), 0, cells - 1);
        int y = Math.Clamp((int)((v + 1.0) / 2.0 * cells), 0, cells - 1);
        return new LodPatchId(face, depth, x, y);
    }

    /// <summary>Inverse of <see cref="LodSphereGeometry.FaceDirection"/>:
    /// picks the dominant axis (largest |component|) to fix the face,
    /// then reads (u, v) off the other two components per that face's
    /// raw-vector formula.</summary>
    private static (int Face, double U, double V) InvertToFaceUv(in Vec3d direction)
    {
        double ax = Math.Abs(direction.X), ay = Math.Abs(direction.Y), az = Math.Abs(direction.Z);
        if (ax >= ay && ax >= az)
            return direction.X > 0.0
                ? (0, -direction.Z / direction.X, direction.Y / direction.X)
                : (1, direction.Z / -direction.X, direction.Y / -direction.X);
        if (ay >= ax && ay >= az)
            return direction.Y > 0.0
                ? (2, direction.X / direction.Y, -direction.Z / direction.Y)
                : (3, direction.X / -direction.Y, direction.Z / -direction.Y);
        return direction.Z > 0.0
            ? (4, direction.X / direction.Z, direction.Y / direction.Z)
            : (5, -direction.X / -direction.Z, direction.Y / -direction.Z);
    }

    // ------------------------------------------------------------------
    // Test 3 — acceptance (b), math half: a patch built with a
    // crater-shaped height term samples exactly the composed surface
    // (radius + heightFunction(dir)), the same function physics would
    // read. Mirrors LodSphereTests.HeightFunction_DisplacesVertices_
    // ToTheSurfaceExactly's tolerance (float-offset quantization, PRECISION
    // .md §31): BuildPatch's own vertex math (investigated in LodSphere.cs)
    // computes `vertex = direction * SurfaceRadius(direction)` in doubles,
    // then stores `vertex - origin` as a FLOAT offset (Invariant 1's
    // render-facing boundary) — so equality is exact in the double stage
    // and bounded-by-quantization once reconstructed through the float
    // offset, not literally bit-exact after that conversion.
    // ------------------------------------------------------------------
    [Fact]
    public void PatchWithCraterHeightFunction_VerticesSitOnTheComposedSurface()
    {
        Vec3d craterCenter = new Vec3d(0.1, 0.05, 1.0).Normalized();
        const double craterRadiusMeters = 50_000.0;
        const double craterDepthMeters = 2_000.0;

        double CraterHeight(Vec3d direction)
        {
            double angle = Math.Acos(Math.Clamp(Vec3d.Dot(direction, craterCenter), -1.0, 1.0));
            double arcDistance = angle * TerraRadius;
            if (arcDistance >= craterRadiusMeters)
                return 0.0;
            double t = arcDistance / craterRadiusMeters;
            return -craterDepthMeters * (1.0 - t * t);   // paraboloid bowl, negative = depression
        }

        var geometry = new LodSphereGeometry(
            TerraRadius, heightFunction: CraterHeight, heightAmplitude: craterDepthMeters);
        var id = new LodPatchId(4, 6, 35, 33);   // contains the crater center exactly (u=0.1, v=0.05)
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

        bool sawNonZeroHeight = false;
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                Vec3d direction = LodSphereGeometry.FaceDirection(
                    id.Face, u0 + i * step, v0 + j * step);
                double height = CraterHeight(direction);
                sawNonZeroHeight |= height != 0.0;
                double expected = TerraRadius + height;
                double actual = Reconstruct(
                    patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i]).Length;
                Assert.True(Math.Abs(actual - expected) <= quantization,
                    $"vertex ({i},{j}): {actual} vs composed surface {expected}");
            }
        Assert.True(sawNonZeroHeight, "test patch must actually sample inside the crater");
    }

    // ------------------------------------------------------------------
    // Test 4 — whole-branch review finding (item 1): the cap-center guard
    // must fail CLOSED, not open, on a NaN component. `NaN <= 0.0` is
    // `false` in IEEE 754, so the ORIGINAL guard (`capCenterBodyFixed
    // .LengthSquared <= 0.0`) let a NaN-bearing cap center flow into
    // `Normalized()`/`Acos`, where it resolves to `angleBetweenCenters =
    // NaN` and the final `<=` comparison silently evaluates to `false` —
    // the predicate reports "no intersection" instead of throwing, so a
    // crater-invalidation caller would silently skip patches instead of
    // learning its cap center was garbage. The fix leads the guard with
    // `!double.IsFinite(capCenterBodyFixed.LengthSquared) ||`, mirroring
    // the very next line's pattern for `capAngularRadius` and the
    // AddCrater precedent (PRECISION §43) that a non-finite crater
    // direction must be refused, not silently propagated.
    // ------------------------------------------------------------------
    [Fact]
    public void Predicate_Throws_WhenCapCenterHasANaNComponent()
    {
        var id = new LodPatchId(0, 3, 0, 0);
        var capCenterWithNaN = new Vec3d(double.NaN, 0.0, 0.0);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => LodSphereGeometry.PatchIntersectsCap(id, capCenterWithNaN, 0.1));
    }

    // ------------------------------------------------------------------
    // Task 13 (13b B5): per-patch LOD amplitude. Root-cause of the 13a UAT
    // FPS drop: a single scalar heightAmplitude inflated EVERY patch's
    // projected-error bound (and its horizon/skirt terms) to the tallest
    // crater on the whole body, so patches nowhere near a crater still got
    // pinned at max subdivision below low altitude. amplitudeProvider lets
    // the caller (Task 14's demo) return a small/zero bound far from any
    // crater and a large bound only near one.
    // ------------------------------------------------------------------
    private const double PixelsPerRadian = 1350.0 / (Math.PI / 3.0);

    /// <summary>Exact replica of the private per-depth sagitta formula
    /// (LodSphere.cs ctor) — used to compute an INDEPENDENT expected value
    /// for <see cref="LodSphereGeometry.ProjectedErrorPixels"/>, so the
    /// provider-exactness test below does not just re-derive its own
    /// expectation from the method it is checking.</summary>
    private static double ReferenceCellSagitta(double radius, int grid, int depth)
    {
        double cellDiagonalAngle = Math.Sqrt(2.0) * 2.0 * Math.Pow(0.5, depth) / grid;
        return radius * (1.0 - Math.Cos(Math.Min(Math.PI, cellDiagonalAngle) / 2.0));
    }

    /// <summary>Exact replica of the private per-depth patch bound-radius
    /// formula (LodSphere.cs ctor) — see <see cref="ReferenceCellSagitta"/>.</summary>
    private static double ReferenceBoundRadius(double radius, int depth)
    {
        double patchHalfDiagonal = Math.Min(Math.PI, Math.Sqrt(2.0) * Math.Atan(Math.Pow(0.5, depth)));
        return 2.0 * radius * Math.Sin(Math.Min(Math.PI / 2.0, patchHalfDiagonal) / 2.0);
    }

    private static double ReferenceProjectedErrorPixels(
        in LodPatchId id, in Vec3d camera, double pixelsPerRadian,
        double radius, int grid, double amplitude)
    {
        double sagitta = ReferenceCellSagitta(radius, grid, id.Depth);
        Vec3d center = LodSphereGeometry.PatchCenterDirection(id) * radius;
        double distance = Math.Max(1.0,
            (camera - center).Length - ReferenceBoundRadius(radius, id.Depth) - sagitta - amplitude);
        return sagitta / distance * pixelsPerRadian;
    }

    // Test 5 — the ProjectedErrorPixels read site: a provider result is
    // used VERBATIM in the formula, not just added to or blended with the
    // scalar. An implementation that ignores the provider (keeps using the
    // 0.0 scalar default) computes a strictly smaller value here, so this
    // fails loudly under that sabotage.
    [Fact]
    public void AmplitudeProvider_IsUsedExactly_AtTheProjectedErrorPixelsSite()
    {
        // Depth 12 (not the shallower depths other tests use): boundRadius
        // at shallow depth is large enough (~100+ km) that a close camera
        // floors BOTH the baseline and amplified distance to the same 1 m
        // clamp, hiding the amplitude term entirely — this depth/altitude
        // combination keeps the pre-floor distance far from that clamp for
        // both, so the two are actually numerically distinguishable.
        var id = new LodPatchId(4, 12, 2000, 2000);
        Vec3d center = LodSphereGeometry.PatchCenterDirection(id) * TerraRadius;
        Vec3d camera = center.Normalized() * (TerraRadius + 2.0e5);
        const double amplitude = 50_000.0;

        // A real (if trivial) heightFunction, per 13b Task 13 review round
        // 1: the provider is now FORCED NULL when heightFunction is null
        // (mirroring the scalar's own zeroing), so exercising it requires
        // production's actual shape — a height field paired with the
        // per-patch bound describing it — not a bare sphere.
        var geometry = new LodSphereGeometry(TerraRadius,
            heightFunction: _ => 0.0, heightAmplitude: 100.0,
            amplitudeProvider: candidate => candidate.Equals(id) ? amplitude : 0.0);

        double actual = geometry.ProjectedErrorPixels(id, camera, PixelsPerRadian);
        double expected = ReferenceProjectedErrorPixels(
            id, camera, PixelsPerRadian, TerraRadius, geometry.GridSize, amplitude);

        Assert.Equal(expected, actual, 6);
        // And it must differ from the null-provider (scalar-0) baseline —
        // guards against a provider that is invoked but silently discarded.
        var baseline = new LodSphereGeometry(TerraRadius);
        Assert.True(actual > baseline.ProjectedErrorPixels(id, camera, PixelsPerRadian));
    }

    // Test 6 — null provider must reproduce the EXACT pre-existing scalar
    // behavior (the whole prior test suite depends on this).
    [Fact]
    public void NullAmplitudeProvider_ReproducesTheScalarHeightAmplitude_Exactly()
    {
        var id = new LodPatchId(2, 5, 10, 3);
        Vec3d center = LodSphereGeometry.PatchCenterDirection(id) * TerraRadius;
        Vec3d camera = center.Normalized() * (TerraRadius + 2.0e5);
        const double amplitude = 3000.0;

        var scalarOnly = new LodSphereGeometry(
            TerraRadius, heightFunction: _ => 0.0, heightAmplitude: amplitude);
        var withNullProvider = new LodSphereGeometry(
            TerraRadius, heightFunction: _ => 0.0, heightAmplitude: amplitude,
            amplitudeProvider: null);

        Assert.Equal(
            scalarOnly.ProjectedErrorPixels(id, camera, PixelsPerRadian),
            withNullProvider.ProjectedErrorPixels(id, camera, PixelsPerRadian));
    }

    /// <summary>True when <paramref name="id"/> IS <paramref name="ancestor"/>
    /// or a descendant of it (walks <see cref="LodPatchId.Parent"/>).</summary>
    private static bool IsSelfOrDescendant(in LodPatchId id, in LodPatchId ancestor)
    {
        if (id.Face != ancestor.Face || id.Depth < ancestor.Depth)
            return false;
        LodPatchId walk = id;
        while (walk.Depth > ancestor.Depth)
            walk = walk.Parent();
        return walk.Equals(ancestor);
    }

    // Test 7 — acceptance: a per-patch provider that bounds ONE region
    // (a "crater") and returns 0 everywhere else lets patches far from it
    // subdivide SHALLOWER than the crater region at an EQUAL camera
    // distance. The two regions are mirrored across the camera boresight
    // (u -> -u on the same cube face, same v), so |camera - center| is
    // identical for both by construction — any depth difference in
    // Selected is caused ONLY by the amplitude provider, nothing else.
    // This is exactly the 13a bug shape: before this task, one scalar
    // amplitude pinned BOTH regions to the same (deep) subdivision; the
    // fix is that only the crater region pays that cost now.
    [Fact]
    public void AmplitudeProvider_LetsTerrainOnlyPatches_SubdivideShallowerThanACraterAtEqualDistance()
    {
        const double craterAmplitude = 30_000.0;   // matches the 13a-reported bug magnitude
        // Depth 3, 8x8 cells: cell x=3 spans u in [-0.25, 0), x=4 spans
        // [0, 0.25) — the two cells straddling the boresight (u=0) itself,
        // and a mirror pair (x' = cells-1-x = 7-3 = 4). Anything farther
        // from the boresight (e.g. x=2) sits far enough off-axis, at this
        // altitude, that its whole depth-3 area stays an UNSPLIT leaf —
        // neither it nor any descendant of it is ever selected, which is
        // why the first cut of this test (x=2/x=5) failed with an empty
        // collection instead of the intended depth comparison.
        var craterRoot = new LodPatchId(4, 3, 3, 4);
        var terrainRoot = new LodPatchId(4, 3, 4, 4);

        double AmplitudeAt(LodPatchId candidate) =>
            IsSelfOrDescendant(candidate, craterRoot) ? craterAmplitude : 0.0;

        // Real heightFunction (13b Task 13 review round 1 — see Test 5's
        // comment): the provider is forced null without one, so a bare
        // sphere here would silently defeat the whole test.
        var geometry = new LodSphereGeometry(
            TerraRadius, patchBudget: 8192,
            heightFunction: _ => 0.0, heightAmplitude: 100.0,
            amplitudeProvider: AmplitudeAt);

        Vec3d boresight = LodSphereGeometry.FaceDirection(4, 0.0, 0.0);   // camera axis
        Vec3d camera = boresight * (TerraRadius + 50_000.0);
        geometry.Update(camera, PixelsPerRadian);

        var craterPatches = geometry.Selected.Where(p => IsSelfOrDescendant(p, craterRoot)).ToList();
        var terrainPatches = geometry.Selected.Where(p => IsSelfOrDescendant(p, terrainRoot)).ToList();
        Assert.NotEmpty(craterPatches);
        Assert.NotEmpty(terrainPatches);

        int craterMaxDepth = craterPatches.Max(p => p.Depth);
        int terrainMaxDepth = terrainPatches.Max(p => p.Depth);
        Assert.True(craterMaxDepth > terrainMaxDepth,
            $"crater region depth {craterMaxDepth} should exceed mirrored terrain-only region depth {terrainMaxDepth}");
    }

    // ------------------------------------------------------------------
    // Task 13 (13b B5): LodPatchId.Parent — the ancestor-walk primitive the
    // build-budget fallback needs. Exact inverse of Child (also pins the
    // shift direction: a bit shift the wrong way would silently pass
    // Child/Parent round-trips for even indices only).
    // ------------------------------------------------------------------
    [Fact]
    public void Parent_IsTheExactInverseOfChild_ForAllFourChildIndices()
    {
        var id = new LodPatchId(3, 4, 5, 9);
        for (int c = 0; c < 4; c++)
            Assert.Equal(id, id.Child(c).Parent());
    }

    [Fact]
    public void Parent_ComputesFaceStableDepthMinusOneHalvedCoordinates()
    {
        var id = new LodPatchId(4, 3, 5, 2);
        Assert.Equal(new LodPatchId(4, 2, 2, 1), id.Parent());
    }

    // ------------------------------------------------------------------
    // 13b Task 13 review round 1, fold-in 7 — regression pin for the
    // Parent-as-method hazard: LodPatchId.ToString() genuinely
    // StackOverflowExceptions if Parent (or any self-typed member) is ever
    // written as a PROPERTY instead of a method, because the record's
    // compiler-synthesized PrintMembers prints EVERY public property, not
    // just the positional ones, and this "parent" never bottoms out at a
    // sentinel (depth just keeps decreasing past 0). A future refactorer
    // "cleaning up" Parent() into a property — arguably the more idiomatic
    // C# shape for a no-argument getter — would silently reintroduce this;
    // this test is the tripwire (it hangs/crashes instead of failing
    // quietly, which is still strictly better than the prior state of no
    // test noticing at all).
    // ------------------------------------------------------------------
    [Fact]
    public void ToString_OnADeepPatchId_TerminatesAndNamesItsDepth()
    {
        var id = new LodPatchId(4, 15, 12345, 6789);
        string text = id.ToString();
        Assert.False(string.IsNullOrEmpty(text));
        Assert.Contains("15", text);
    }

    // ------------------------------------------------------------------
    // Task 13 (13b B5): patch-build budget + ancestor fallback. Pure,
    // GL-free (LodSphereRenderer.PlanPatchBuilds) — the same headless/GL
    // split as InvalidatePatchesWithin/Draw above: LodSphereRenderer.Draw
    // itself needs a live GL context (ForwardRenderer.CreateMesh) that does
    // not exist in this suite, so the budget/fallback DECISION is
    // extracted into this pure static method Draw() calls, and that
    // decision is what is pinned here; the actual GL upload/draw closes at
    // demo/UAT (13a precedent).
    //
    // PINNED DESIGN DECISION (root-exempt budget floor): a patch's
    // cube-face root (Depth 0) has no ancestor to fall back to, so it is
    // built unconditionally, outside the budget, the first time its face
    // has any selected descendant — see LodSphereRenderer.PlanPatchBuilds
    // remarks. This guarantees the ancestor walk below always terminates
    // at a real cached mesh, even on the very first frame ever (empty
    // cache, camera already close, deepest patches selected immediately).
    // ------------------------------------------------------------------
    private static List<LodPatchId> TenSiblingsAtDepth5(int face = 4) =>
        Enumerable.Range(0, 10).Select(x => new LodPatchId(face, 5, x, 0)).ToList();

    /// <summary>Fresh caller-owned output collections (13b Task 13 review
    /// round 1, fold-in 2: <c>PlanPatchBuilds</c> no longer allocates these
    /// itself — tests supply their own, exactly like the real caller reuses
    /// its own fields).</summary>
    private static (List<LodPatchId> ToBuild, Dictionary<LodPatchId, LodPatchId> RenderAs, HashSet<LodPatchId> Resident)
        FreshPlanBuffers() => ([], [], []);

    [Fact]
    public void PlanPatchBuilds_CapsNewNonRootBuildsAtTheBudget_AndForceBuildsTheFaceRoot()
    {
        List<LodPatchId> selected = TenSiblingsAtDepth5();
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();

        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: _ => false, patchBuildBudgetPerFrame: 8, toBuild, renderAs, resident);

        // Sabotage check: a budget-ignoring implementation builds all 10.
        Assert.Equal(8, toBuild.Count(t => t.Depth == 5));
        Assert.Contains(new LodPatchId(4, 0, 0, 0), toBuild);   // root: budget-exempt

        for (int x = 0; x < 8; x++)
            Assert.Equal(new LodPatchId(4, 5, x, 0), renderAs[new LodPatchId(4, 5, x, 0)]);

        // The last two could not be built this frame: they must render as
        // the nearest CACHED ancestor (only the root qualifies — none of
        // the built siblings are ancestors of these two), never nothing
        // and never a sibling/descendant standing in for them.
        for (int x = 8; x < 10; x++)
            Assert.Equal(new LodPatchId(4, 0, 0, 0), renderAs[new LodPatchId(4, 5, x, 0)]);

        Assert.Equal(9, resident.Count);   // root + 8 built siblings
        Assert.DoesNotContain(new LodPatchId(4, 5, 8, 0), resident);
        Assert.DoesNotContain(new LodPatchId(4, 5, 9, 0), resident);
    }

    [Fact]
    public void PlanPatchBuilds_SecondCallWithTheUpdatedCache_CompletesTheSet()
    {
        List<LodPatchId> selected = TenSiblingsAtDepth5();
        (List<LodPatchId> firstBuild, Dictionary<LodPatchId, LodPatchId> firstRenderAs, HashSet<LodPatchId> firstResident) =
            FreshPlanBuffers();

        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: _ => false, patchBuildBudgetPerFrame: 8, firstBuild, firstRenderAs, firstResident);
        var cacheAfterFrame1 = new HashSet<LodPatchId>(firstBuild);   // simulates Draw() uploading them

        (List<LodPatchId> secondBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> secondResident) =
            FreshPlanBuffers();
        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: cacheAfterFrame1.Contains, patchBuildBudgetPerFrame: 8,
            secondBuild, renderAs, secondResident);

        // Only the two stragglers remain; the root is already cached.
        Assert.Equal(2, secondBuild.Count);
        Assert.DoesNotContain(new LodPatchId(4, 0, 0, 0), secondBuild);
        Assert.Equal([new LodPatchId(4, 5, 8, 0), new LodPatchId(4, 5, 9, 0)],
            secondBuild.OrderBy(i => i.X));

        // Every selected id now resolves to itself: the set is complete,
        // nothing renders as a fallback ancestor any more.
        foreach (LodPatchId id in selected)
            Assert.Equal(id, renderAs[id]);
    }

    [Fact]
    public void PlanPatchBuilds_BudgetZero_IsLegal_BuildsOnlyTheRoots()
    {
        List<LodPatchId> selected =
        [
            new LodPatchId(4, 5, 3, 0),
            new LodPatchId(2, 6, 7, 1),
        ];
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();

        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: _ => false, patchBuildBudgetPerFrame: 0, toBuild, renderAs, resident);

        Assert.Equal(2, toBuild.Count);   // exactly the two faces' roots
        Assert.Contains(new LodPatchId(4, 0, 0, 0), toBuild);
        Assert.Contains(new LodPatchId(2, 0, 0, 0), toBuild);
        Assert.Equal(new LodPatchId(4, 0, 0, 0), renderAs[selected[0]]);
        Assert.Equal(new LodPatchId(2, 0, 0, 0), renderAs[selected[1]]);
    }

    [Fact]
    public void PlanPatchBuilds_RootDirectlySelected_IsBuilt_EvenAtZeroBudget()
    {
        List<LodPatchId> selected = [new LodPatchId(1, 0, 0, 0)];
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();

        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: _ => false, patchBuildBudgetPerFrame: 0, toBuild, renderAs, resident);

        Assert.Single(toBuild);
        Assert.Equal(new LodPatchId(1, 0, 0, 0), renderAs[new LodPatchId(1, 0, 0, 0)]);
    }

    [Fact]
    public void PlanPatchBuilds_KeepsRootsPerFaceIndependent_AcrossTwoFaces()
    {
        List<LodPatchId> selected = [new LodPatchId(4, 5, 0, 0), new LodPatchId(2, 5, 0, 0)];
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();

        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: _ => false, patchBuildBudgetPerFrame: 0, toBuild, renderAs, resident);

        Assert.Equal(new LodPatchId(4, 0, 0, 0), renderAs[new LodPatchId(4, 5, 0, 0)]);
        Assert.Equal(new LodPatchId(2, 0, 0, 0), renderAs[new LodPatchId(2, 5, 0, 0)]);
    }

    [Fact]
    public void PlanPatchBuilds_RejectsANegativeBudget()
    {
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LodSphereRenderer.PlanPatchBuilds(
                [new LodPatchId(0, 0, 0, 0)], _ => false, -1, toBuild, renderAs, resident));
    }

    [Fact]
    public void PlanPatchBuilds_EmptySelection_ProducesAnEmptyPlan()
    {
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();

        LodSphereRenderer.PlanPatchBuilds([], _ => false, 8, toBuild, renderAs, resident);

        Assert.Empty(toBuild);
        Assert.Empty(renderAs);
        Assert.Empty(resident);
    }

    [Fact]
    public void PlanPatchBuilds_ReusesCallerOwnedCollections_ClearingStalePriorContent()
    {
        // 13b Task 13 review round 1, fold-in 2: the whole point of
        // caller-owned buffers is that Draw() reuses them frame over
        // frame — this pins that PlanPatchBuilds clears them itself rather
        // than assuming an empty collection, so stale content from a PRIOR
        // frame (or a prior differently-shaped selection) cannot leak
        // through into this frame's plan.
        (List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident) =
            FreshPlanBuffers();
        toBuild.Add(new LodPatchId(5, 9, 1, 1));
        renderAs[new LodPatchId(5, 9, 1, 1)] = new LodPatchId(5, 0, 0, 0);
        resident.Add(new LodPatchId(5, 0, 0, 0));

        List<LodPatchId> selected = [new LodPatchId(1, 0, 0, 0)];
        LodSphereRenderer.PlanPatchBuilds(
            selected, isCached: _ => false, patchBuildBudgetPerFrame: 0, toBuild, renderAs, resident);

        Assert.DoesNotContain(new LodPatchId(5, 9, 1, 1), toBuild);
        Assert.DoesNotContain(new LodPatchId(5, 9, 1, 1), renderAs.Keys);
        Assert.DoesNotContain(new LodPatchId(5, 0, 0, 0), resident);
        Assert.Single(toBuild);
        Assert.Equal(new LodPatchId(1, 0, 0, 0), toBuild[0]);
    }
}
