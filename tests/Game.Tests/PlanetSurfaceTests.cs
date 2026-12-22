using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>The rendered surface against the simulated one, on the real worlds.</summary>
public class PlanetSurfaceTests
{
    private const double PixelsPerRadian = 900 / (Math.PI / 3);

    /// <summary>What the renderer does over several frames: select, build, learn, select again.</summary>
    internal static (LodSphereGeometry Lod, Dictionary<LodPatchId, LodPatch> Patches, Vec3d Camera) Settle(CelestialBody body, double latitude, double longitude, double height)
    {
        Func<Vec3d, double> ground = d => body.SurfaceRadiusAt(d) - body.Radius;
        double amplitude = body.Terrain!.Value.AmplitudeMeters + Math.Abs(body.SeaLevelAltitude ?? 0);
        var lod = new LodSphereGeometry(body.Radius, heightFunction: ground, heightAmplitude: amplitude, terrainRoughness: LodSphereGeometry.EstimateRoughness(body.Radius, ground));
        Vec3d direction = Geography.Direction(latitude, longitude), camera = direction * (body.SurfaceRadiusAt(direction) + height);
        var patches = new Dictionary<LodPatchId, LodPatch>();
        for (int frame = 0; frame < 12; frame++)
        {
            lod.Update(camera, PixelsPerRadian);
            foreach (var patch in lod.Selected.Where(id => !patches.ContainsKey(id)).ToArray().AsParallel().Select(id => lod.BuildPatch(id)).ToArray()) { patches[patch.Id] = patch; lod.Learn(patch); }
        }
        return (lod, patches, camera);
    }

    [Theory]
    [InlineData("Luna", 5, -30)]
    [InlineData("Terra", 0, 136.6)]
    [InlineData("Terra", 11, 90)]
    [InlineData("Rust", 18, -108)]
    [InlineData("Pebble", 4, -88)]
    public void Ground_under_a_lander_is_drawn_within_centimetres(string name, double latitude, double longitude)
    {
        var body = TestWorld.World.Build()[name];
        var (lod, patches, camera) = Settle(body, latitude, longitude, 20);
        Assert.InRange(lod.Selected.Count, 50, 640);
        Vec3d here = camera.Normalized(), east = Vec3d.Cross(Vec3d.UnitY, here).Normalized(), north = Vec3d.Cross(here, east);
        double worst = 0; int hits = 0;
        for (int i = 0; i < 60; i++)
        {
            double angle = i * 2.4, reach = 12.0 * i / 60;
            Vec3d d = (here * body.Radius + east * (reach * Math.Cos(angle)) + north * (reach * Math.Sin(angle))).Normalized();
            foreach (var id in lod.Selected) if (Drawn(patches[id], d) is { } radius) { worst = Math.Max(worst, Math.Abs(radius - body.SurfaceRadiusAt(d))); hits++; break; }
        }
        Assert.True(hits > 55, $"Only {hits} of 60 rays hit the drawn ground.");
        Assert.True(worst < .3, $"Drawn ground is {worst:F2} m from the ground that craft touch.");
    }

    [Theory]
    [InlineData("Luna", 5, -30, 20)]
    [InlineData("Luna", 5, -30, 20000)]
    [InlineData("Terra", 11, 90, 3000)]
    [InlineData("Terra", 11, 90, 150000)]
    [InlineData("Forge", 14, 24, 4000)]
    public void Skirts_cover_every_seam_between_neighbouring_patches(string name, double latitude, double longitude, double height)
    {
        var body = TestWorld.World.Build()[name];
        var (lod, patches, _) = Settle(body, latitude, longitude, height);
        int n = lod.GridSize, seams = 0;
        foreach (var id in lod.Selected)
        {
            var patch = patches[id]; double cells = Math.Pow(2, id.Depth), step = 2.0 / cells / n;
            for (int edge = 0; edge < 4; edge++)
                for (int i = 1; i < n; i++)
                {
                    var (x, y) = edge switch { 0 => (i, 0), 1 => (i, n), 2 => (0, i), _ => (n, i) };
                    var (outX, outY) = edge switch { 0 => (0, -1), 1 => (0, 1), 2 => (-1, 0), _ => (1, 0) };
                    double u = -1 + 2.0 * id.X / cells + (x + outX * 1e-4) * step, v = -1 + 2.0 * id.Y / cells + (y + outY * 1e-4) * step;
                    if (Math.Abs(u) >= 1 || Math.Abs(v) >= 1) continue;
                    Vec3d across = LodSphereGeometry.FaceDirection(id.Face, u, v);
                    LodPatch? other = null;
                    foreach (var candidate in lod.Selected)
                    {
                        double c = Math.Pow(2, candidate.Depth);
                        if (candidate.Face == id.Face && candidate != id && candidate.X == (int)Math.Floor((u + 1) / 2 * c) && candidate.Y == (int)Math.Floor((v + 1) / 2 * c)) { other = patches[candidate]; break; }
                    }
                    if (other is null || Drawn(other, across) is not { } theirs) continue;
                    int top = y * (n + 1) + x, skirt = (n + 1) * (n + 1) + edge * (n + 1) + i;
                    double mine = Radius(patch, top), bottom = Radius(patch, skirt);
                    Assert.True(theirs > bottom, $"{id} hangs {mine - bottom:F1} m of skirt over a {mine - theirs:F1} m step to {other.Id}.");
                    seams++;
                }
        }
        Assert.True(seams > 1000, $"Only checked {seams} seams.");
    }

    private static Vec3d Wide(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static double Radius(LodPatch patch, int vertex) => (patch.OriginBodyFixed + Wide(patch.Mesh.Positions[vertex])).Length;

    /// <summary>Radius at which a ray from the centre of the body crosses the patch's triangles, skirts excluded.</summary>
    private static double? Drawn(LodPatch patch, in Vec3d d)
    {
        // The ray leaves the origin: solve in patch-local coordinates to keep millimetres.
        double along = Vec3d.Dot(patch.OriginBodyFixed, d); Vec3d start = d * along - patch.OriginBodyFixed;
        var indices = patch.Mesh.Indices; int cells = indices.Length;
        for (int i = 0; i + 2 < 16 * 16 * 6 && i < cells; i += 3)
        {
            Vec3d a = Wide(patch.Mesh.Positions[(int)indices[i]]), e1 = Wide(patch.Mesh.Positions[(int)indices[i + 1]]) - a, e2 = Wide(patch.Mesh.Positions[(int)indices[i + 2]]) - a;
            Vec3d p = Vec3d.Cross(d, e2); double det = Vec3d.Dot(e1, p); if (Math.Abs(det) < 1e-12) continue;
            Vec3d t = start - a; double u = Vec3d.Dot(t, p) / det; if (u < -1e-3 || u > 1.001) continue;
            Vec3d q = Vec3d.Cross(t, e1); double v = Vec3d.Dot(d, q) / det; if (v < -1e-3 || u + v > 1.001) continue;
            return along + Vec3d.Dot(e2, q) / det;
        }
        return null;
    }
}
