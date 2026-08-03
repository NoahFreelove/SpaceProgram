using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13a ratified acceptance (b): <b>the drawn ground IS the physics
/// ground.</b> This is the only test in the suite that can actually say so —
/// it drives the REAL <see cref="LodSphereGeometry.BuildPatch"/> from the REAL
/// <see cref="CelestialBody.SurfaceRadiusAt"/> of a body whose crater arrived
/// through the REAL <see cref="BodyStateController.AddCrater"/> chokepoint,
/// and then puts a vessel on that ground through the REAL touchdown path.
/// </summary>
/// <remarks>
/// <para>
/// Adversarial find <c>wf_0b509b36-4f3</c>: the previous automated pin
/// (<c>LodCraterInvalidationTests.PatchWithCraterHeightFunction_VerticesSitOn
/// TheComposedSurface</c>) fed a test-local crater delegate into
/// <see cref="LodSphereGeometry"/> and then compared the vertices against that
/// SAME delegate. It is an identity by construction — it was proven unable to
/// fail, since nothing in <c>Engine.Sim</c> appeared on either side of the
/// comparison. It stays where it is (it pins the renderer's own displacement
/// math); this file pins the CROSSING.
/// </para>
/// <para>
/// Engine.Rendering is referenced by this TEST project only — see the
/// justification in Engine.Sim.Tests.csproj. Nothing here needs a GL context:
/// <see cref="LodSphereGeometry"/> is pure CPU geometry, and
/// <see cref="LodPatch.Mesh"/> is plain <see cref="MeshData"/>.
/// </para>
/// <para>
/// <b>Why the double-stage reconstruction.</b> <c>BuildPatch</c> computes
/// <c>vertex = direction * surfaceRadius(direction)</c> in DOUBLES, then
/// stores <c>vertex − OriginBodyFixed</c> as a <see cref="Vector3"/> float
/// offset (Invariant 1's render-facing boundary). Recovering the world
/// position therefore means <c>OriginBodyFixed + (Vec3d)offset</c>, and the
/// agreement bound is the float quantization of that offset — the same
/// methodology, constants included, as
/// <c>LodSphereTests.HeightFunction_DisplacesVertices_ToTheSurfaceExactly</c>
/// and PRECISION §31.
/// </para>
/// </remarks>
public class CraterRenderPhysicsAgreementTests
{
    // Star -> Homeworld -> Moon, the same shape TouchdownEventTests lands on:
    // an airless, rotating moon, so a vessel reaches the ground through the
    // ordinary forced-physics-entry + touchdown path with no drag modelling in
    // the way.
    private const string SystemJson = """
    {
      "name": "Star", "mu": 1.32712440018e20, "radius": 6.96e8,
      "children": [
        {
          "name": "Homeworld", "mu": 3.986004418e14, "radius": 6.371e6,
          "orbit": { "a": 1.496e11, "e": 0.0167, "i": 0.0, "raan": 0.0,
                     "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
          "rotation": { "period": 86164.0, "epochAngle": 0.0, "epoch": 0.0 },
          "children": [
            {
              "name": "Moon", "mu": 4.9048695e12, "radius": 1.7374e6,
              "orbit": { "a": 3.844e8, "e": 0.0, "i": 0.0, "raan": 0.0,
                         "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0.0 },
              "rotation": { "period": 2360591.5, "epochAngle": 0.0, "epoch": 0.0 }
            }
          ]
        }
      ]
    }
    """;

    private sealed record World(
        StarSystem System, SimClock Clock, SimulationModeController Vessels,
        BodyStateController Bodies);

    private static World NewWorld()
    {
        StarSystem system = StarSystem.LoadFromJson(SystemJson);
        var clock = new SimClock(0.02);
        var vessels = new SimulationModeController(clock);
        return new World(system, clock, vessels,
            new BodyStateController(system, clock, vessels, 0UL));
    }

    /// <summary>Addendum A11's reference-class bolide: 2.5e15 kg at 7900 m/s
    /// against g = 9.81 m/s². Radius ≈29.8 km, depth ≈6.0 km, rim ≈1.5 km —
    /// a crater big enough that "did the renderer see it" is unmistakable.</summary>
    private static Crater Bolide(in Vec3d direction) =>
        CraterScaling.FromImpact(direction, 2.5e15, 7900.0, 9.81);

    private static Vec3d Reconstruct(in Vec3d origin, Vector3 offset) =>
        origin + new Vec3d(offset.X, offset.Y, offset.Z);

    /// <summary>Inverse of <see cref="LodSphereGeometry.FaceDirection"/>
    /// (copied from <c>LodCraterInvalidationTests.InvertToFaceUv</c>): dominant
    /// axis fixes the face, the other two components give (u, v).</summary>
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

    private static LodPatchId ContainingPatch(in Vec3d direction, int depth)
    {
        (int face, double u, double v) = InvertToFaceUv(direction);
        int cells = 1 << depth;
        int x = Math.Clamp((int)((u + 1.0) / 2.0 * cells), 0, cells - 1);
        int y = Math.Clamp((int)((v + 1.0) / 2.0 * cells), 0, cells - 1);
        return new LodPatchId(face, depth, x, y);
    }

    /// <summary>The geometry object a game-side caller builds: the renderer
    /// never references Engine.Sim, so the composed surface reaches it as a
    /// delegate closing over <see cref="CelestialBody.SurfaceRadiusAt"/>.
    /// THIS is the crossing acceptance (b) is about.</summary>
    private static LodSphereGeometry GeometryFor(CelestialBody body, in Crater crater) =>
        new(body.Radius,
            heightFunction: d => body.SurfaceRadiusAt(d) - body.Radius,
            heightAmplitude: crater.DepthMeters + crater.RimHeightMeters);

    private static Vessel LandOn(CelestialBody body, SimulationModeController vessels)
    {
        Vec3d position = new(body.Radius + 500.0, 0.0, 0.0);
        Vec3d wind = body.Rotation!.Value.SurfaceVelocityAt(position);
        var vessel = new Vessel("Bolide", body, OrbitalMechanics.FromStateVectors(
            position, wind, body.GravitationalParameter, 0.0), massKg: 500.0);
        vessels.Register(vessel);
        long safety = 0;
        while (vessel.Mode != VesselMode.Landed && safety++ < 200_000)
            vessels.Advance(1);
        Assert.Equal(VesselMode.Landed, vessel.Mode);
        return vessel;
    }

    [Theory]
    [InlineData(4)]     // patch ≈170 km across: the whole crater and its rim
    [InlineData(8)]     // ≈10.7 km: the bowl
    [InlineData(12)]    // ≈666 m: the floor
    [InlineData(20)]    // ≈2.6 m: the deep end, where a vessel actually stands
    public void PatchVertices_MatchSurfaceRadiusAt_AcrossDepths(int depth)
    {
        World world = NewWorld();
        CelestialBody moon = world.System["Moon"];
        Vec3d center = new Vec3d(0.13, 0.29, 1.0).Normalized();
        Crater crater = Bolide(center);
        world.Bodies.AddCrater(moon, crater);        // through the chokepoint
        Assert.Single(moon.Craters);

        LodSphereGeometry geometry = GeometryFor(moon, crater);
        LodPatchId id = ContainingPatch(center, depth);
        LodPatch patch = geometry.BuildPatch(id);
        int n = geometry.GridSize;
        int gridVerts = (n + 1) * (n + 1);

        // Float-offset quantization bound, identical methodology to
        // LodSphereTests.HeightFunction_DisplacesVertices_ToTheSurfaceExactly.
        double maxOffset = 0.0;
        for (int k = 0; k < gridVerts; k++)
            maxOffset = Math.Max(maxOffset, patch.Mesh.Positions[k].Length());
        double quantization = maxOffset * Math.Pow(2.0, -23) * 4.0 + 1e-9 * moon.Radius;

        double cellsAcross = Math.Pow(2.0, id.Depth);
        double u0 = -1.0 + id.X * 2.0 / cellsAcross;
        double v0 = -1.0 + id.Y * 2.0 / cellsAcross;
        double step = 2.0 / cellsAcross / n;

        double lowest = double.PositiveInfinity, highest = double.NegativeInfinity;
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                Vec3d direction = LodSphereGeometry.FaceDirection(
                    id.Face, u0 + i * step, v0 + j * step);
                // The expectation comes from Engine.Sim, the vertex from
                // Engine.Rendering. Neither side is the other's definition.
                double expected = moon.SurfaceRadiusAt(direction);
                double actual = Reconstruct(
                    patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i]).Length;
                Assert.True(Math.Abs(actual - expected) <= quantization,
                    $"depth {depth} vertex ({i},{j}): drawn {actual:R} m vs physics " +
                    $"{expected:R} m (bound {quantization:R} m)");
                lowest = Math.Min(lowest, actual);
                highest = Math.Max(highest, actual);
            }

        // Non-triviality: the crater is VISIBLE in the drawn geometry. Without
        // this, an implementation where CraterProfile.Evaluate returns 0 would
        // satisfy every assertion above — both sides would agree on a perfect
        // sphere. Every patch above contains the crater center, so every one
        // must show the floor; only the widest also reaches the raised rim.
        // Depth 4's cells are ≈10.7 km wide, so its grid straddles rather than
        // lands on the floor's minimum; the deeper patches sample the floor
        // itself. Either threshold is unreachable on a crater-free sphere,
        // where every vertex would sit at exactly the datum.
        double floorFraction = depth >= 8 ? 0.9 : 0.5;
        Assert.True(lowest <= moon.Radius - floorFraction * crater.DepthMeters,
            $"depth {depth}: the drawn floor only reached {moon.Radius - lowest:R} m down, " +
            $"against a crater depth of {crater.DepthMeters:R} m");
        if (depth == 4)
            Assert.True(highest > moon.Radius + 1.0,
                $"depth {depth}: no drawn vertex rose above the datum, so the rim " +
                $"(+{crater.RimHeightMeters:R} m) never reached the renderer");
    }

    [Fact]
    public void LandedVessel_SitsOnTheDrawnSurface_WithinOneMillimetre()
    {
        // Ratified acceptance (b)'s sharp end, end to end: land through the
        // real touchdown path, excavate a crater under the vessel through the
        // real chokepoint (which re-seats it — adversarial finding 4), then
        // ask the RENDERER's mesh where the ground is along the vessel's own
        // body-fixed direction and require the two to agree to 1 mm.
        World world = NewWorld();
        CelestialBody moon = world.System["Moon"];
        Vessel vessel = LandOn(moon, world.Vessels);

        Vec3d direction = vessel.LandedBodyFixedPosition.Normalized();
        Crater crater = Bolide(direction);
        world.Bodies.AddCrater(moon, crater);
        Assert.Equal(VesselMode.Landed, vessel.Mode);

        double vesselRadius = vessel.LandedBodyFixedPosition.Length;
        Assert.True(moon.Radius - vesselRadius > 0.9 * crater.DepthMeters,
            $"the vessel should be standing on the crater floor, but sits only " +
            $"{moon.Radius - vesselRadius:R} m below the datum");

        // Depth 20 puts the patch ≈2.6 m across and its cells ≈16 cm, so the
        // triangulated mesh's sag against the analytic bowl is nanometres —
        // three orders inside the 1 mm pin, i.e. the pin measures agreement,
        // not tessellation.
        LodSphereGeometry geometry = GeometryFor(moon, crater);
        Vec3d landedDirection = vessel.LandedBodyFixedPosition.Normalized();
        double drawnRadius = DrawnRadiusAlong(geometry, landedDirection, depth: 20);

        Assert.True(Math.Abs(vesselRadius - drawnRadius) < 1.0e-3,
            $"the vessel stands at {vesselRadius:R} m but the drawn ground under it is at " +
            $"{drawnRadius:R} m — {Math.Abs(vesselRadius - drawnRadius):R} m apart, pin is 1 mm");
    }

    /// <summary>Where the DRAWN mesh actually is along <paramref name="direction"/>:
    /// the ray from the body centre is intersected against the real triangles
    /// of the patch containing that direction (and its eight neighbours, so a
    /// direction landing on a patch seam still finds a hit). This is the
    /// rendered surface, tessellation and all — not the analytic function the
    /// renderer was handed.</summary>
    private static double DrawnRadiusAlong(
        LodSphereGeometry geometry, in Vec3d direction, int depth)
    {
        LodPatchId center = ContainingPatch(direction, depth);
        int cells = 1 << depth;
        int n = geometry.GridSize;
        double best = double.NaN;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = center.X + dx, y = center.Y + dy;
                if (x < 0 || y < 0 || x >= cells || y >= cells)
                    continue;
                LodPatch patch = geometry.BuildPatch(new LodPatchId(center.Face, depth, x, y));
                for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        Vec3d a = Reconstruct(
                            patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i]);
                        Vec3d b = Reconstruct(
                            patch.OriginBodyFixed, patch.Mesh.Positions[j * (n + 1) + i + 1]);
                        Vec3d c = Reconstruct(
                            patch.OriginBodyFixed, patch.Mesh.Positions[(j + 1) * (n + 1) + i]);
                        Vec3d d = Reconstruct(
                            patch.OriginBodyFixed, patch.Mesh.Positions[(j + 1) * (n + 1) + i + 1]);
                        if (RayHits(direction, a, b, d, out double t1))
                            best = double.IsNaN(best) ? t1 : Math.Max(best, t1);
                        if (RayHits(direction, a, d, c, out double t2))
                            best = double.IsNaN(best) ? t2 : Math.Max(best, t2);
                    }
            }
        Assert.False(double.IsNaN(best),
            "no drawn triangle lies along the vessel's body-fixed direction");
        return best;
    }

    /// <summary>
    /// Ray-triangle intersection from the body centre along
    /// <paramref name="direction"/>, returning the hit RADIUS in
    /// <paramref name="radius"/>.
    /// </summary>
    /// <remarks>
    /// Not textbook Möller–Trumbore: that form carries the ray origin (here
    /// 1.7e6 m from the triangle) into the barycentric arithmetic, and against
    /// triangle edges of ≈0.16 m the cancellation destroys the result — the
    /// first version of this helper reported "no triangle along that
    /// direction" for a direction that provably passes through one. Instead
    /// the hit is solved as a DISPLACEMENT from the near vertex: with
    /// <c>base = ‖a‖</c> and <c>w = base·direction − a</c> (a small vector,
    /// two large nearly-parallel terms cancelling to ≈0.1 m with ≈1.7e-10 m of
    /// residual error), solve <c>w + δ·direction = α·e₁ + β·e₂</c> by Cramer's
    /// rule and report <c>base + δ</c>. Every quantity in the solve is
    /// patch-scale, which is the same reason Invariant 2 subtracts the camera
    /// position before anything reaches float.
    /// </remarks>
    private static bool RayHits(
        in Vec3d direction, in Vec3d a, in Vec3d b, in Vec3d c, out double radius)
    {
        radius = double.NaN;
        Vec3d e1 = b - a, e2 = c - a;
        Vec3d normal = Vec3d.Cross(e1, e2);
        double det = Vec3d.Dot(direction, normal);
        if (Math.Abs(det) < 1e-30)
            return false;
        double inv = 1.0 / det;
        double baseRadius = a.Length;
        Vec3d w = direction * baseRadius - a;
        double alpha = Vec3d.Dot(direction, Vec3d.Cross(w, e2)) * inv;
        double beta = Vec3d.Dot(direction, Vec3d.Cross(e1, w)) * inv;
        // Barycentric slack of 1e-4. A direction landing exactly on a patch
        // seam (which the fixture's does — its v is exactly the patch's lower
        // edge) computes to a few 1e-7 outside on BOTH neighbours, so a tight
        // tolerance reports "no triangle" for a direction that provably passes
        // through one. 1e-4 of a ≈0.21 m edge is 2e-5 m of lateral slack, and
        // on ground sloping at most ≈0.2 that is 4e-6 m of radius error —
        // 250x inside the 1 mm pin this helper feeds.
        const double slack = 1e-4;
        if (alpha < -slack || beta < -slack || alpha + beta > 1.0 + slack)
            return false;
        radius = baseRadius - Vec3d.Dot(w, normal) * inv;
        return true;
    }
}
