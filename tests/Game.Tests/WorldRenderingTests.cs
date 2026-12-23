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

    private sealed class Hilly(Func<Vec3d, double> height, double amplitude) : IGround
    {
        internal List<(Vec3d, double)>? Changes; internal int Samples;
        public double Amplitude => amplitude;
        public GroundSample Sample(in Vec3d direction, double smallestMeters) { System.Threading.Interlocked.Increment(ref Samples); return new(height(direction)) { Moisture = .25f, Wood = 1, Wild = 0, Cracks = .5f }; }
        public IReadOnlyList<(Vec3d Direction, double RadiusMeters)>? ChangesSince(IGround earlier) => Changes;
    }
    private static double Hills(Vec3d d) => 900 * Math.Sin(d.X * 40) * Math.Cos(d.Y * 31) + 300 * Math.Sin(d.Z * 170);
    private static readonly SurfaceShape Shape = new(600000, new Hilly(Hills, 1200), null);
    private const int Side = 65, Rim = TerrainTile.Row * TerrainTile.Row;
    private static TileData Built(SurfaceShape shape, in LodPatchId id, int side = Side) { var tile = new TileData(); TerrainTile.Build(tile, shape, id, side); return tile; }
    /// <summary>A vertex as drawn: morph 0 has the parent's shape, 1 the tile's own.</summary>
    private static Vec3d Position(TileData tile, int vertex, double morph = 1)
    {
        int at = vertex * TerrainTile.FloatsPerVertex; var v = tile.Vertices; Vec3d p = tile.Origin + new Vec3d(v[at], v[at + 1], v[at + 2]); return p + p.Normalized() * (v[at + 4] * (1 - morph));
    }
    private static Vec3d Normal(TileData tile, int i, int j)
    { int at = (j * tile.Side + i) * 2; const double unit = TerrainTile.SteepestSlope / 32767; return (tile.East * (tile.Slopes[at] * unit) + tile.North * (tile.Slopes[at + 1] * unit) + tile.Up).Normalized(); }

    [Theory]
    [InlineData(3), InlineData(9), InlineData(13)]
    public void NeighbouringTilesShareTheirSeam(int depth)
    {
        int half = 1 << depth - 1; const int row = TerrainTile.Row; var left = Built(Shape, new(2, depth, half - 1, half)); var right = Built(Shape, new(2, depth, half, half)); double size = left.BoundRadius;
        for (int j = 0; j < row; j++)
        {
            int a = j * row + TerrainTile.Grid, b = j * row; Assert.True((Position(left, a) - Position(right, b)).Length < Math.Max(1e-4, size * 1e-6), "positions meet");
            Assert.True((Position(left, a, 0) - Position(right, b, 0)).Length < Math.Max(1e-3, size * 1e-6), "and still do half way through a change of detail");
        }
        for (int j = 0; j < Side; j++) Assert.True((Normal(left, Side - 1, j) - Normal(right, 0, j)).Length < 2e-3, "lighting meets");
    }

    [Theory]
    [InlineData(33), InlineData(65)]
    public void TilesFollowTheGroundAndStayInsideTheirBounds(int side)
    {
        var tile = Built(Shape, new(4, 6, 20, 33), side);
        for (int i = 0; i < TerrainTile.VertexCount; i++)
        {
            Vec3d p = Position(tile, i); foreach (double morph in new[] { 0.0, 1 }) Assert.True((Position(tile, i, morph) - tile.Origin).Length <= tile.BoundRadius + .01);
            double altitude = p.Length - Shape.Radius, ground = Hills(p.Normalized());
            if (i < Rim) { Assert.InRange(altitude - ground, -.01, .01); Assert.True(altitude <= tile.MaxHeight + .01); } else Assert.True(altitude < ground, "skirts hang below the ground");
        }
        // Slopes agree with the height function itself.
        for (int j = 0; j < side; j += 8)
            for (int i = 0; i < side; i += 8)
            {
                double u = -1 + (20 + i / (side - 1.0)) / 32, v = -1 + (33 + j / (side - 1.0)) / 32; Vec3d At(double du, double dv) { var d = LodSphereGeometry.FaceDirection(4, u + du, v + dv); return d * (Shape.Radius + Hills(d)); }
                const double e = 1e-5; var expected = Vec3d.Cross(At(e, 0) - At(-e, 0), At(0, e) - At(0, -e)).Normalized(); Assert.True(Vec3d.Dot(expected, Normal(tile, i, j)) > .9995);
            }
    }

    [Fact]
    public void ANewTileStartsOutInItsParentsShape()
    {
        var parent = Built(Shape, new(4, 6, 20, 33)); const int row = TerrainTile.Row, half = TerrainTile.Grid / 2;
        for (int c = 0; c < 4; c++)
        {
            var child = Built(Shape, parent.Id.Child(c)); int x = (c & 1) * half, y = (c >> 1) * half;
            for (int j = 0; j < row; j++)
                for (int i = 0; i < row; i++)
                {
                    int a = (y + j / 2) * row + x + i / 2, b = (y + (j + 1) / 2) * row + x + (i + 1) / 2; Vec3d expected = (Position(parent, a) + Position(parent, b)) * .5, start = Position(child, j * row + i, 0);
                    Assert.True((start - expected).Length < .05 + child.BoundRadius * 1e-3 && Math.Abs(start.Length - expected.Length) < .02, "on the parent's triangle");
                }
        }
    }

    [Fact]
    public void WaterIsLevelAndRemembersTheSeaFloor()
    {
        var tile = Built(Shape with { OceanLevel = 0 }, new(0, 5, 11, 9)); int wet = 0;
        for (int i = 0; i < Rim; i++)
        {
            double solid = tile.Vertices[i * TerrainTile.FloatsPerVertex + 3], altitude = Position(tile, i).Length - Shape.Radius;
            Assert.InRange(altitude - Math.Max(0, solid), -.01, .01); if (solid < -10) wet++;
        }
        Assert.True(wet > 0, "the sample tile should contain some sea");
    }

    [Fact]
    public void GroundCoverReachesTheMap()
    {
        var tile = Built(Shape, new(3, 4, 3, 5)); for (int i = 0; i < Side * Side; i++) Assert.Equal((64, 182, 255, 0, 128), (tile.Cover[i * 4], tile.Cover[i * 4 + 1], tile.Cover[i * 4 + 2], tile.Cover[i * 4 + 3], tile.Rock[i * 4 + 2]));
    }

    [Fact]
    public void IndicesAreValidAndFaceOutwards()
    {
        var indices = TerrainTile.BuildIndices(); Assert.Equal(TerrainTile.IndexCount, indices.Length); Assert.All(indices, i => Assert.InRange(i, 0, TerrainTile.VertexCount - 1)); var tile = Built(Shape, new(1, 4, 3, 7));
        for (int i = 0; i < TerrainTile.Grid * TerrainTile.Grid * 6; i += 3)
        {
            Vec3d a = Position(tile, indices[i]), b = Position(tile, indices[i + 1]), c = Position(tile, indices[i + 2]);
            Assert.True(Vec3d.Dot(Vec3d.Cross(b - a, c - a), a) > 0);
        }
    }

    // ---- choosing tiles ---------------------------------------------------

    /// <summary>Runs selection with every order filled at once, until nothing more is wanted.</summary>
    private static PlanetSurface Settled(SurfaceShape shape, Vec3d eye, PlanetSurface? surface = null, int slots = 100000)
    {
        surface ??= new(shape); int free = slots - surface.Resident; Vector4 inside = new(0, 0, 0, 1); var orders = new List<TileOrder>();
        for (int frame = 1; frame < 60; frame++)
        {
            orders.Clear(); surface.Reshape(shape); surface.Update(eye, [inside, inside, inside, inside], 1000, 24, 1, frame, orders); if (orders.Count == 0) return surface;
            foreach (var order in orders) surface.Accept(Built(order.Shape, order.Id, 33), () => free-- > 0 ? free : -1, _ => free++);
        }
        Assert.Fail("selection never settled"); return surface;
    }

    [Fact]
    public void VisibleTilesCoverTheGroundExactlyOnceAndRefineTowardsTheCamera()
    {
        Vec3d eye = new Vec3d(.3, .8, .5).Normalized() * 603000; var surface = Settled(Shape, eye); var drawn = surface.Visible; Assert.True(drawn.Count is > 60 and < 3000, $"{drawn.Count} tiles");
        // No tile may be an ancestor of another.
        var ids = drawn.Select(t => t.Id).ToHashSet(); Assert.Equal(drawn.Count, ids.Count);
        foreach (var id in ids) for (var up = id; up.Depth > 0;) { up = up.Parent(); Assert.DoesNotContain(up, ids); }
        // Every direction near the camera is covered.
        var random = new Random(3);
        for (int i = 0; i < 300; i++)
        {
            var d = (eye.Normalized() + new Vec3d(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .5) * .08).Normalized();
            Assert.Equal(1, drawn.Count(t => Holds(t.Id, d)));
        }
        Assert.True(drawn[0].Id.Depth > drawn[^1].Id.Depth + 3); Assert.True(TerrainTile.EdgeMeters(600000, drawn[0].Id.Depth) < 4000);
    }
    private static bool Holds(in LodPatchId id, in Vec3d d)
    {
        double x = Math.Abs(d.X), y = Math.Abs(d.Y), z = Math.Abs(d.Z), most = Math.Max(x, Math.Max(y, z)); int face = most == x ? d.X > 0 ? 0 : 1 : most == y ? d.Y > 0 ? 2 : 3 : d.Z > 0 ? 4 : 5; if (face != id.Face) return false;
        var (u, v) = face switch { 0 => (-d.Z, d.Y), 1 => (d.Z, d.Y), 2 => (d.X, -d.Z), 3 => (d.X, d.Z), 4 => (d.X, d.Y), _ => (-d.X, d.Y) }; double n = 1 << id.Depth;
        return Math.Floor((u / most + 1) / 2 * n) == id.X && Math.Floor((v / most + 1) / 2 * n) == id.Y;
    }

    [Fact]
    public void ANewCraterRebuildsOnlyTheTilesItTouches()
    {
        Vec3d up = new Vec3d(.3, .8, .5).Normalized(), eye = up * 603000; var surface = Settled(Shape, eye); int before = surface.Resident; var pit = new Hilly(Hills, 1200) { Changes = [(up, 900)] }; var next = Shape with { Ground = pit };
        surface.Reshape(next); int stale = surface.Tiles.Count(t => t.Stale); Assert.InRange(stale, 1, before / 3); Assert.All(surface.Tiles.Where(t => Holds(t.Id, up)), t => Assert.True(t.Stale));
        Settled(next, eye, surface); Assert.DoesNotContain(surface.Tiles, t => t.Stale); Assert.True(pit.Samples > 0);
    }

    [Fact]
    public void RunningOutOfRoomLeavesACoarserButCompletePicture()
    {
        Vec3d eye = new Vec3d(.3, .8, .5).Normalized() * 603000; Vector4 inside = new(0, 0, 0, 1); var surface = new PlanetSurface(Shape); int free = 40; var orders = new List<TileOrder>();
        for (int frame = 1; frame < 20; frame++) { orders.Clear(); surface.Update(eye, [inside, inside, inside, inside], 1000, 24, 1, frame, orders); foreach (var order in orders) surface.Accept(Built(order.Shape, order.Id, 33), () => free-- > 0 ? free : -1, _ => free++); }
        Assert.Equal(1, surface.Visible.Count(t => Holds(t.Id, eye.Normalized()))); Assert.Equal(40, surface.Resident);
    }

    /// <summary>A tile finished after its parent was cleared away once kept the slot it had been given, and the pool shrank a little each time.</summary>
    [Fact]
    public void ATileThatComesTooLateGivesItsSlotBack()
    {
        const int slots = 12; var surface = new PlanetSurface(Shape); var free = new Stack<int>(Enumerable.Range(0, slots)); int Rent()
        {
            if (free.TryPop(out int slot)) return slot;
            foreach (var idle in surface.Tiles.Where(t => !t.HasChildren).ToArray()) { surface.Remove(idle); free.Push(idle.Slot); }
            return free.TryPop(out slot) ? slot : -1;
        }
        for (int face = 0; face < 6; face++) surface.Accept(Built(Shape, new(face, 0, 0, 0), 33), Rent, free.Push);
        for (int x = 0; x < 6; x++) surface.Accept(Built(Shape, new(x / 4, 1, x & 1, x >> 1 & 1), 33), Rent, free.Push);
        Assert.Empty(free); Assert.Null(surface.Accept(Built(Shape, new(0, 2, 0, 0), 33), Rent, free.Push)); Assert.Equal(slots, free.Count + surface.Resident);
    }

    [Fact]
    public void BackgroundBuildingDeliversEveryOrderOnce()
    {
        using var factory = new BackgroundBuilder<TileOrder, TileData>("test", 4, (order, tile) => TerrainTile.Build(tile, order.Shape, order.Id, 33)); var surface = new PlanetSurface(Shape); var orders = Enumerable.Range(0, 64).Select(i => new TileOrder(surface, new(0, 3, i & 7, i >> 3), Shape, i)).ToList(); factory.Publish(orders);
        var seen = new HashSet<LodPatchId>(); var clock = System.Diagnostics.Stopwatch.StartNew();
        while (factory.Busy && clock.Elapsed.TotalSeconds < 30) if (factory.TryCollect(out var order, out var tile)) { Assert.Equal(order.Id, tile.Id); Assert.True(seen.Add(tile.Id)); factory.Return(tile); } else System.Threading.Thread.Sleep(1);
        Assert.Equal(64, seen.Count);
    }

    /// <summary>The start screen paints a globe and a small picture of another world in every frame. The second list once replaced the first, and the
    /// small pictures were kept with black holes in them.</summary>
    [Fact]
    public void TwoPicturesInTurnBothGetTheirGround()
    {
        Vec3d eye = new Vec3d(.3, .8, .5).Normalized() * 2000000; Vector4 inside = new(0, 0, 0, 1); PlanetSurface globe = new(Shape), small = new(Shape); var wishes = new TileWishes(); int slot = 0; var orders = new List<TileOrder>();
        int Paint(PlanetSurface surface, int frame, out List<TileOrder> published) { orders.Clear(); surface.Update(eye, [inside, inside, inside, inside], 600, 24, 1, frame, orders); published = wishes.With(orders, s => ReferenceEquals(s, surface)); return orders.Count; }
        for (int frame = 1; frame < 400; frame++)
        {
            // The workers only see what was published last, and get four tiles done in a frame.
            int missing = Paint(small, 2 * frame, out _) + Paint(globe, 2 * frame + 1, out var published); if (missing == 0 && small.Ready && globe.Ready) return; Assert.Equal(published.Count, published.Distinct().Count());
            foreach (var order in published.OrderByDescending(o => o.Priority).Take(4).ToArray()) { wishes.Done(order); order.Surface.Accept(Built(order.Shape, order.Id, 33), () => slot++, _ => { }); }
        }
        Assert.Fail("One of the two still lacks ground.");
    }

    // A far crater rim once floated in the sky because the plain below it was culled: the basin in between
    // lay under the datum sphere that was assumed to hide it.
    [Fact]
    public void NothingVisibleIsEverCulledAsBeyondTheHorizon()
    {
        var shape = new SurfaceShape(200000, new Hilly(_ => 0, 5200), null); double occluder = shape.Occluder; var random = new Random(7); int hidden = 0;
        Assert.Equal(194800, occluder); Assert.Equal(200000, (shape with { OceanLevel = 0 }).Occluder);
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
        Assert.Equal(TerrainTile.DetailOctaves, int.Parse(Regex.Match(source, @"OCTAVES = (\d+)").Groups[1].Value, CultureInfo.InvariantCulture));
        var scale = Regex.Match(source, @"BASE = ([\d.]+), RATIO = ([\d.]+)"); Assert.Equal((TerrainTile.DetailBase, TerrainTile.DetailRatio), (Number(scale.Groups[1].Value), Number(scale.Groups[2].Value)));
        var turns = Regex.Matches(source, @"^\s+mat3\(([-\d., ]+)\)", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Split(',').Select(x => Number(x.Trim())).ToArray()).ToArray();
        var expected = TerrainTile.Turns.Select(t => t.SelectMany(c => new[] { c.X, c.Y, c.Z }).ToArray()).ToArray(); Assert.Equal(expected, turns);
        foreach (var t in TerrainTile.Turns)
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) Assert.Equal(i == j ? 1 : 0, Vec3d.Dot(t[i], t[j]), 12);
    }

    [Fact]
    public void DetailIsContinuousAcrossTileOrigins()
    {
        Vec3d a = new(412345.678, -301234.5, 310987.25), step = new(37.5, -12.25, 88); Span<Vector4> first = stackalloc Vector4[TerrainTile.DetailOctaves], second = stackalloc Vector4[TerrainTile.DetailOctaves];
        TerrainTile.DetailOrigins(a, first); TerrainTile.DetailOrigins(a + step, second);
        for (int k = 0; k < TerrainTile.DetailOctaves; k++)
        {
            // The same point reached from either origin must land on the same texel, up to whole tiles.
            var t = TerrainTile.Turns[k % 3]; double period = TerrainTile.DetailBase * Math.Pow(TerrainTile.DetailRatio, k); Vec3d moved = (t[0] * step.X + t[1] * step.Y + t[2] * step.Z) / period;
            foreach (double miss in new[] { first[k].X + moved.X - second[k].X, first[k].Y + moved.Y - second[k].Y, first[k].Z + moved.Z - second[k].Z }) Assert.Equal(0, miss - Math.Round(miss), 5);
        }
    }

    [Fact]
    public void ShaderAndCodeAgreeOnTheGroundPatterns()
    {
        string ground = ShaderProgram.Load("planet.frag"), drawn = ShaderProgram.Load("patterns.comp"); double Number(string source, string name) => double.Parse(Regex.Match(source, $@"\b{name} = ([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.Equal(TerrainTile.PatternNear, Number(ground, "NEAR")); Assert.Equal(TerrainTile.PatternFar, Number(ground, "FAR")); Assert.Equal(Number(drawn, "STEEP"), Number(ground, "STEEP")); Assert.Equal(SceneRenderer.PatternTexels, (int)Number(ground, "TEXELS"));
        Assert.Equal(PlanetAppearance.MostPatterns, (int)Number(ground, "PATTERNS"));
        // One layer each for soil and craters, then one for every pattern a mod can name; the last is the default of the switch.
        Assert.Equal(SceneRenderer.PatternLayers, Enum.GetValues<GroundPattern>().Length + 2); int cases = Regex.Matches(Regex.Match(drawn, @"switch \(layer\) \{(.*)\}").Groups[1].Value, @"case \d+:").Count; Assert.Equal(SceneRenderer.PatternLayers, cases + 1);
        string share = Regex.Match(ground, @"switch \(place\) \{(.*?)\n    \}", RegexOptions.Singleline).Groups[1].Value; Assert.Equal(Enum.GetValues<GroundPlace>().Length, Regex.Matches(share, @"case \d+:").Count + 1);
        Assert.Equal((int)GroundPattern.Cracks + 2, (int)Number(ground, "CRUST"));
        // Turned by whole numbers, a pattern still fits the metres after which positions start over.
        foreach (Match m in Regex.Matches(Regex.Match(ground, @"SPINS\[4\] = .*").Value, @"mat2\(([-\d., ]+)\)")) Assert.All(m.Groups[1].Value.Split(','), x => { double v = double.Parse(x, CultureInfo.InvariantCulture); Assert.Equal(Math.Round(v), v); });
        // Every pattern repeats after one side: whatever it is made of must fit into it a whole number of times.
        Assert.DoesNotMatch(@"(noise|warp|plates|stones)\((p|q)[^,()]*, \d*\.\d", drawn);
    }

    /// <summary>% of a negative number is undefined in GLSL. On NVIDIA it cut Rime's ground along straight lines, wherever a pattern started over.</summary>
    [Theory, InlineData("patterns.comp"), InlineData("noise.comp")]
    public void PatternsThatRepeatNeverTakeTheRestOfANegativeNumber(string shader)
    {
        string source = Regex.Replace(ShaderProgram.Load(shader), "//.*", ""); var rests = Regex.Matches(source, @"(\([^()]*\)|\w+) % \w+"); Assert.NotEmpty(rests);
        Assert.All(rests, m => Assert.Matches(@"^\(\w+ \+ period( \* \d+)?\) % period$", m.Value));
    }

    [Fact]
    public void GroundPatternsRunOnFromTileToTile()
    {
        Vec3d a = new(412345.678, -301234.5, 310987.25), step = new(37.5, -12.25, 88);
        foreach (double metres in new[] { TerrainTile.PatternNear, TerrainTile.PatternFar })
        {
            Vector3 first = TerrainTile.PatternOrigin(a, metres), second = TerrainTile.PatternOrigin(a + step, metres); Assert.InRange(first.X, 0, metres); Assert.InRange(first.Y, 0, metres);
            foreach (double miss in new[] { first.X + step.X - second.X, first.Y + step.Y - second.Y, first.Z + step.Z - second.Z }) Assert.Equal(0, (miss - Math.Round(miss / metres) * metres) / metres, 6);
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

    [Fact]
    public void WithTooManyBodiesTheOnesInFrontOfTheCameraAreDrawn()
    {
        var eye = new Vec3d(3e11, 0, 0); PlanetInstance Body(string name, double x, double radius, PlanetKind kind = PlanetKind.Rocky) =>
            new(name, new(x, 0, 0), QuatD.Identity, radius, new() { Id = name, Kind = kind });
        var bodies = Enumerable.Range(0, 40).Select(i => Body($"far {i}", 1e12 + i * 1e10, 1e6)).ToList();
        bodies.Insert(20, Body("sun", 0, 100, PlanetKind.Star)); bodies.Add(Body("underfoot", 3e11 + 6e5 + 2, 6e5)); bodies.Add(Body("pebble", 3e11 + 1e4, 50));
        SceneRenderer.KeepForemost(bodies, eye, 31);
        Assert.Equal(31, bodies.Count); foreach (string name in new[] { "sun", "underfoot", "pebble", "far 0" }) Assert.Contains(bodies, b => b.Name == name);
        var few = bodies.ToArray(); SceneRenderer.KeepForemost(bodies, eye, 31); Assert.Equal(few, bodies);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3090/PCIe/SSE2", RenderQuality.High), InlineData("AMD Radeon RX 6700 XT (radeonsi, navi22)", RenderQuality.High), InlineData("AMD Radeon Graphics (radeonsi, renoir)", RenderQuality.Low)]
    [InlineData("AMD Radeon 780M Graphics (radeonsi, phoenix)", RenderQuality.Low), InlineData("Mesa Intel(R) Arc(tm) Graphics (MTL)", RenderQuality.Low), InlineData("AMD Radeon RX Vega (radeonsi, vega10)", RenderQuality.Medium)]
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
