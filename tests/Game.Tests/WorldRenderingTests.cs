using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Rendering;
using Game.Core.Content;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>The renderer's pure maths. Nothing here needs a GPU.</summary>
public sealed class WorldRenderingTests
{
    // Own copy: the content cache is not made for test classes running side by side.
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private static readonly AtmosphereAppearance Air = Content.Get<PlanetAppearance>("planets", "terra").Atmosphere!;
    private static readonly AtmosphereTables Terra = new(AtmosphereMedium.From(Air, 600000));

    // ---- atmosphere -----------------------------------------------------

    [Fact]
    public void VerticalTransmittanceMatchesTheClosedForm()
    {
        var medium = Terra.Medium; double top = medium.TopRadius - medium.GroundRadius; var seen = new double[3];
        Terra.SunTransmittance(medium.GroundRadius, 1, seen);
        for (int c = 0; c < 3; c++)
        {
            // Integral of an exponential layer, plus the area of the triangular absorbing layer.
            double depth = medium.Rayleigh[c] * medium.RayleighHeight * (1 - Math.Exp(-top / medium.RayleighHeight))
                + medium.MieExtinct[c] * medium.MieHeight * (1 - Math.Exp(-top / medium.MieHeight)) + medium.Absorb[c] * medium.AbsorbHalfWidth;
            Assert.Equal(Math.Exp(-depth), seen[c], 3);
        }
    }

    [Fact]
    public void TransmittanceCoordinatesRoundTrip()
    {
        foreach (double u in new[] { .02, .3, .7, .98 })
            foreach (double v in new[] { .05, .4, .95 })
            {
                var (r, mu) = Terra.FromTransmittanceUv(u, v); var (u2, v2) = Terra.ToTransmittanceUv(r, mu);
                Assert.Equal(u, u2, 9); Assert.Equal(v, v2, 9);
            }
    }

    [Fact]
    public void LowSunIsRedAndTheSunBelowTheHorizonIsGone()
    {
        double ground = Terra.Medium.GroundRadius; double[] high = new double[3], low = new double[3], set = new double[3];
        Terra.SunTransmittance(ground, 1, high); Terra.SunTransmittance(ground, .01, low); Terra.SunTransmittance(ground, -.05, set);
        Assert.True(high[2] / high[0] > .7, "an overhead sun is nearly white");
        Assert.True(low[2] / low[0] < .2, "a setting sun has lost its blue");
        Assert.All(set, value => Assert.Equal(0, value));
    }

    [Fact]
    public void TheDaySkyIsBlueAndNoBrighterThanTheSunlightThatFeedsIt()
    {
        int noon = (AtmosphereTables.IrradianceWidth - 1) * 3, midnight = 0;
        float r = Terra.Irradiance[noon], b = Terra.Irradiance[noon + 2];
        Assert.True(b > 2 * r); Assert.InRange(b, .02f, .6f);
        Assert.True(Terra.Irradiance[midnight + 2] < b * 1e-3f);
        Assert.All(Terra.Transmittance, value => Assert.InRange(value, 0f, 1f)); Assert.All(Terra.MultiScatter, value => Assert.InRange(value, 0f, 2f));
        Assert.True(Terra.ZenithLuminance(0, 1) > 20 * Terra.ZenithLuminance(35, 1), "the sky darkens on the way up");
    }

    // ---- terrain tiles --------------------------------------------------

    private static double Hills(Vec3d d) => 900 * Math.Sin(d.X * 40) * Math.Cos(d.Y * 31) + 300 * Math.Sin(d.Z * 170);
    private static readonly SurfaceShape Shape = new(600000, Hills, null, 1200, null);
    private static Vec3d Position(SurfaceTile tile, int vertex) { int at = vertex * PlanetSurface.FloatsPerVertex; return tile.Origin + new Vec3d(tile.Vertices[at], tile.Vertices[at + 1], tile.Vertices[at + 2]); }
    private static Vector3 Normal(SurfaceTile tile, int vertex) { int at = vertex * PlanetSurface.FloatsPerVertex + 3; return new(tile.Vertices[at], tile.Vertices[at + 1], tile.Vertices[at + 2]); }

    [Theory]
    [InlineData(3), InlineData(9), InlineData(14)]
    public void NeighbouringTilesShareTheirSeam(int depth)
    {
        int half = 1 << depth - 1; const int row = PlanetSurface.Grid + 1;
        var left = PlanetSurface.BuildTile(Shape, new(2, depth, half - 1, half)); var right = PlanetSurface.BuildTile(Shape, new(2, depth, half, half));
        for (int j = 0; j < row; j++)
        {
            int a = j * row + PlanetSurface.Grid, b = j * row; double size = left.BoundRadius;
            Assert.True((Position(left, a) - Position(right, b)).Length < Math.Max(1e-6, size * 1e-6), "positions meet");
            Assert.True((Normal(left, a) - Normal(right, b)).Length() < 1e-4f, "lighting meets");
        }
    }

    [Fact]
    public void TilesFollowTheGroundAndStayInsideTheirBounds()
    {
        var tile = PlanetSurface.BuildTile(Shape, new(4, 6, 20, 33)); int count = tile.Vertices.Length / PlanetSurface.FloatsPerVertex; const int surface = (PlanetSurface.Grid + 1) * (PlanetSurface.Grid + 1);
        for (int i = 0; i < count; i++)
        {
            Vec3d p = Position(tile, i); Assert.True((p - tile.Origin).Length <= tile.BoundRadius + .01);
            double altitude = p.Length - Shape.Radius, ground = Hills(p.Normalized());
            if (i < surface) { Assert.InRange(altitude - ground, -.01, .01); Assert.True(altitude <= tile.MaxHeight + .01); Assert.True(Vector3.Dot(Normal(tile, i), CameraRelative.ToRenderDirection(p.Normalized())) > .5f); }
            else Assert.True(altitude < ground, "skirts hang below the ground");
        }
    }

    [Fact]
    public void WaterIsLevelAndRemembersTheSeaFloor()
    {
        var tile = PlanetSurface.BuildTile(Shape with { Height = d => Math.Max(0, Hills(d)), SolidHeight = Hills, OceanLevel = 0 }, new(0, 5, 11, 9)); int wet = 0;
        for (int i = 0; i < (PlanetSurface.Grid + 1) * (PlanetSurface.Grid + 1); i++)
        {
            double solid = tile.Vertices[i * PlanetSurface.FloatsPerVertex + 6], altitude = Position(tile, i).Length - Shape.Radius;
            Assert.InRange(altitude - Math.Max(0, solid), -.01, .01); if (solid < -10) wet++;
        }
        Assert.True(wet > 0, "the sample tile should contain some sea");
    }

    [Fact]
    public void IndicesAreValidAndFaceOutwards()
    {
        var indices = PlanetSurface.BuildIndices(); const int row = PlanetSurface.Grid + 1; Assert.Equal(PlanetSurface.IndexCount, indices.Length);
        Assert.All(indices, i => Assert.InRange(i, 0, row * row + 4 * row - 1));
        var tile = PlanetSurface.BuildTile(Shape, new(1, 4, 3, 7));
        for (int i = 0; i < PlanetSurface.Grid * PlanetSurface.Grid * 6; i += 3)
        {
            Vec3d a = Position(tile, indices[i]), b = Position(tile, indices[i + 1]), c = Position(tile, indices[i + 2]);
            Assert.True(Vec3d.Dot(Vec3d.Cross(b - a, c - a), a) > 0);
        }
    }

    // A far crater rim once floated in the sky because the plain below it was culled: the basin in between
    // lay under the datum sphere that was assumed to hide it.
    [Fact]
    public void NothingVisibleIsEverCulledAsBeyondTheHorizon()
    {
        var shape = new SurfaceShape(200000, _ => 0, null, 5200, null); double occluder = PlanetSurface.OccluderRadius(shape); var random = new Random(7); int hidden = 0;
        Assert.Equal(194800, occluder); Assert.Equal(200000, PlanetSurface.OccluderRadius(shape with { OceanLevel = 0 }));
        for (int i = 0; i < 20000; i++)
        {
            double eyeRadius = occluder + 1 + 60000 * Math.Pow(random.NextDouble(), 4), angle = random.NextDouble() * 1.2, height = occluder + random.NextDouble() * 10400, bound = 50 + random.NextDouble() * 4000;
            var eye = new Vec3d(0, eyeRadius, 0); var origin = new Vec3d(Math.Sin(angle), Math.Cos(angle), 0) * height;
            if (!PlanetSurface.BeyondHorizon(eye, occluder, origin, bound, height)) continue;
            hidden++; double near = angle - Math.Asin(bound / height); Vec3d edge = new Vec3d(Math.Sin(near), Math.Cos(near), 0) * height, along = (edge - eye).Normalized();
            double t = Math.Clamp(-Vec3d.Dot(eye, along), 0, (edge - eye).Length); Assert.True((eye + along * t).Length < occluder, "the line of sight must hit solid ground");
        }
        Assert.True(hidden > 1000);
    }

    // ---- detail textures ------------------------------------------------

    [Fact]
    public void ShaderAndCodeAgreeOnTheDetailPattern()
    {
        string source = ShaderProgram.Load("planet.frag"); double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        Assert.Equal(PlanetSurface.DetailOctaves, int.Parse(Regex.Match(source, @"OCTAVES = (\d+)").Groups[1].Value, CultureInfo.InvariantCulture));
        var scale = Regex.Match(source, @"BASE = ([\d.]+), RATIO = ([\d.]+)"); Assert.Equal((PlanetSurface.DetailBase, PlanetSurface.DetailRatio), (Number(scale.Groups[1].Value), Number(scale.Groups[2].Value)));
        var turns = Regex.Matches(source, @"^\s+mat3\(([-\d., ]+)\)", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Split(',').Select(x => Number(x.Trim())).ToArray()).ToArray();
        var expected = PlanetSurface.Turns.Select(t => t.SelectMany(c => new[] { c.X, c.Y, c.Z }).ToArray()).ToArray(); Assert.Equal(expected, turns);
        foreach (var t in PlanetSurface.Turns)
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) Assert.Equal(i == j ? 1 : 0, Vec3d.Dot(t[i], t[j]), 12);
    }

    [Fact]
    public void DetailIsContinuousAcrossTileOrigins()
    {
        Vec3d a = new(412345.678, -301234.5, 310987.25), step = new(37.5, -12.25, 88); Span<Vector3> first = stackalloc Vector3[PlanetSurface.DetailOctaves], second = stackalloc Vector3[PlanetSurface.DetailOctaves];
        PlanetSurface.DetailOrigins(a, first); PlanetSurface.DetailOrigins(a + step, second);
        for (int k = 0; k < PlanetSurface.DetailOctaves; k++)
        {
            // The same point reached from either origin must land on the same texel, up to whole tiles.
            var t = PlanetSurface.Turns[k % 3]; double period = PlanetSurface.DetailBase * Math.Pow(PlanetSurface.DetailRatio, k); Vec3d moved = (t[0] * step.X + t[1] * step.Y + t[2] * step.Z) / period;
            foreach (double miss in new[] { first[k].X + moved.X - second[k].X, first[k].Y + moved.Y - second[k].Y, first[k].Z + moved.Z - second[k].Z }) Assert.Equal(0, miss - Math.Round(miss), 5);
        }
    }

    [Fact]
    public void EveryShaderIncludeResolves()
    {
        foreach (string name in typeof(SceneRenderer).Assembly.GetManifestResourceNames().Where(n => Regex.IsMatch(n, @"\.(vert|frag|comp)$")))
        { string text = ShaderProgram.Load(name); Assert.StartsWith("#version 460", text); Assert.DoesNotContain("#include", text); Assert.Contains("void main()", text); }
    }

    // ---- sky and rings --------------------------------------------------

    [Fact]
    public void TheNightSkyIsRepeatableAndGathersTowardsTheGalaxy()
    {
        const int n = 6000; float[] sky = StarCatalog.Create(42, n); Assert.Equal(sky, StarCatalog.Create(42, n)); Assert.NotEqual(sky, StarCatalog.Create(43, n));
        int near = 0, bright = 0;
        for (int i = 0; i < n; i++)
        {
            var d = new Vector3(sky[i * 7], sky[i * 7 + 1], sky[i * 7 + 2]); Assert.Equal(1, d.Length(), 4); if (Math.Abs(Vec3d.Dot(new(d.X, d.Y, d.Z), StarCatalog.GalacticPole)) < .25) near++;
            if (sky[i * 7 + 3] > StarCatalog.Flux(3)) bright++;
        }
        Assert.True(near > n * .32, "an even sky would hold a quarter there"); Assert.InRange(bright, 1, n / 50);
    }

    [Fact]
    public void HotStarsAreBlueAndCoolStarsAreRed()
    {
        var cool = StarCatalog.Blackbody(3000); var warm = StarCatalog.Blackbody(6500); var hot = StarCatalog.Blackbody(20000);
        Assert.True(cool.X > 2 * cool.Z); Assert.True(hot.Z > 1.4f * hot.X); Assert.InRange(warm.Z / warm.X, .8f, 1.25f);
    }

    [Fact]
    public void RingsAreRepeatableAndEndSoftly()
    {
        int seed = SceneRenderer.StableHash("Goliath"); Assert.Equal(seed, SceneRenderer.StableHash("Goliath")); Assert.NotEqual(seed, SceneRenderer.StableHash("Sable"));
        float[] rings = SceneRenderer.BuildRingProfile((ulong)seed, 1024); Assert.Equal(rings, SceneRenderer.BuildRingProfile((ulong)seed, 1024));
        Assert.All(rings, value => Assert.InRange(value, 0f, 1f)); Assert.True(rings[0] < .05f && rings[^1] < .05f); Assert.True(rings.Max() > .8f);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3090/PCIe/SSE2", RenderQuality.High), InlineData("AMD Radeon RX 6700 XT (radeonsi, navi22)", RenderQuality.High), InlineData("AMD Radeon Graphics (radeonsi, renoir)", RenderQuality.Medium)]
    [InlineData("Mesa Intel(R) Graphics (RKL GT1)", RenderQuality.Low), InlineData("Mesa Intel(R) Arc(tm) A750 Graphics (DG2)", RenderQuality.Medium), InlineData("llvmpipe (LLVM 20.1.2, 256 bits)", RenderQuality.Low)]
    public void SuggestedQualityFitsTheDevice(string device, RenderQuality expected) => Assert.Equal(expected, SceneRenderer.SuggestQuality(device));

    // ---- shipped looks --------------------------------------------------

    public static TheoryData<string> Bodies => ["sun", "terra", "luna", "cinder", "veil", "rust", "goliath", "rime", "forge", "murk", "sable", "pebble", "dray", "anvil", "morsel", "waif", "hush"];

    [Theory, MemberData(nameof(Bodies))]
    public void ShippedAppearancesArePhysicallySane(string id)
    {
        var look = Content.Get<PlanetAppearance>("planets", id); Assert.Equal(id, look.Id);
        foreach (var color in new[] { look.LowColor, look.MidColor, look.HighColor, look.CliffColor, look.PoleColor }) { Assert.Equal(3, color.Length); Assert.All(color, value => Assert.InRange(value, 0f, 1f)); }
        if (look.Rings is { } rings) Assert.True(1 < rings.InnerRadius && rings.InnerRadius < rings.OuterRadius);
        if (look.Atmosphere is not { } air) return;
        Assert.True(air.HeightMeters >= 4 * air.ScaleHeightMeters, "a lower ceiling would cut the air off at a visible edge");
        var tables = new AtmosphereTables(AtmosphereMedium.From(air, 500000)); Assert.All(tables.Transmittance.Concat(tables.MultiScatter).Concat(tables.Irradiance), value => Assert.True(float.IsFinite(value) && value >= 0));
    }
}
