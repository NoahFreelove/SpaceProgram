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
}
