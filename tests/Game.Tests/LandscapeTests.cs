using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Visuals;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>What the ground looks like must follow what the simulation says it is.</summary>
public sealed class LandscapeTests
{
    /// <summary>The hangar's narrow view asks for more tiles than fit. The pool filled up and the same tiles were built and thrown away for ever.</summary>
    [Theory] [InlineData(850)] [InlineData(2600)] [InlineData(6000)]
    public void A_full_tile_pool_settles(double wished)
    {
        const int Slots = 2048; double crowding = 1; int held = 0, settled = 0;
        for (int frame = 0; frame < 2000; frame++)
        {
            int wanted = (int)(wished / (crowding * crowding)), missing = Math.Max(0, wanted - held); held = Math.Min(Slots, wanted);
            double next = SceneRenderer.Crowding(crowding, Slots - held, Slots, missing); settled = next == crowding && missing == 0 ? settled + 1 : 0; crowding = next;
        }
        Assert.True(settled > 1000, $"still moving at {crowding:F3}"); Assert.Equal(wished < Slots * .8, crowding == 1);
    }

    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private static readonly WorldDefinition World = Content.Get<WorldDefinition>("systems", "sol");
    private static readonly StarSystem System = World.Build();
    private static PlanetAppearance Look(string body) => Content.Get<PlanetAppearance>("planets", body.ToLowerInvariant());
    private static SurfaceShape Shape(string body, WorldDefinition? world = null) => new(System[body].Radius, BodyGround.Of(System[body], Look(body), world, null), System[body].SeaLevelAltitude);

    private static IEnumerable<Vec3d> Directions(int count)
    {
        for (int i = 0; i < count; i++) { double y = 1 - 2 * (i + .5) / count, a = i * 2.399963229728653, r = Math.Sqrt(1 - y * y); yield return new(r * Math.Cos(a), y, r * Math.Sin(a)); }
    }

    // ---- ground ---------------------------------------------------------

    [Theory]
    [InlineData("Terra")]
    [InlineData("Luna")]
    [InlineData("Rust")]
    [InlineData("Pebble")]
    public void TheDrawnGroundIsTheGroundCraftLandOn(string name)
    {
        var body = System[name]; var ground = BodyGround.Of(body, Look(name), null, null)!;
        foreach (var direction in Directions(400))
        {
            double drawn = body.Radius + Math.Max(ground.Sample(direction, 0).Height, body.SeaLevelAltitude ?? double.NegativeInfinity);
            Assert.Equal(body.SurfaceRadiusAt(direction), drawn, 6);
        }
    }

    /// <summary>"Open grassland", says the card of Firstlight Plain, and whoever started there without choosing a spot stood up to the nose in trees.</summary>
    [Fact]
    public void WhoStartsOnTheGroundOfTerraStandsInTheOpen()
    {
        var spot = Game.Core.Flight.StartSpots.Default(TestWorld.Content, System["Terra"]); var ground = BodyGround.Of(System["Terra"], Look("Terra"), null, null)!;
        for (int i = 0; i < 25; i++) Assert.True(ground.Sample(Geography.Direction(spot.Latitude + (i % 5 - 2) * .01, spot.Longitude + (i / 5 - 2) * .01), 2).Wood < .05, $"Trees {i}");
    }

    [Fact]
    public void LandformsWithNothingLeftOutAreTheLandformsThemselves()
    {
        foreach (var body in System.Bodies.Where(b => b.Terrain is not null)) foreach (var direction in Directions(60)) Assert.Equal(body.Terrain!.Value.TraitsAt(direction), body.Terrain.Value.TraitsAt(direction, 0));
    }

    [Fact]
    public void PolesAreColdMountainsAreColderAndForestsNeedRain()
    {
        var ground = Shape("Terra").Ground!; double sea = System["Terra"].SeaLevelAltitude!.Value; var land = Directions(6000).Select(d => (Direction: d, Sample: ground.Sample(d, 0))).Where(p => p.Sample.Height > sea + 20).ToArray();
        Assert.True(land.Where(p => Math.Abs(p.Direction.Y) < .2).Average(p => p.Sample.Temperature) > land.Where(p => Math.Abs(p.Direction.Y) > .9).Average(p => p.Sample.Temperature) + 25);
        var tropics = land.Where(p => Math.Abs(p.Direction.Y) < .3).ToArray(); Assert.True(tropics.Where(p => p.Sample.Height < sea + 400).Average(p => p.Sample.Temperature) > tropics.Where(p => p.Sample.Height > sea + 2000).Average(p => p.Sample.Temperature) + 8);
        Assert.All(land, p => Assert.True(p.Sample.Wood == 0 || p.Sample.Moisture > .3 && p.Sample.Temperature > 0));
        Assert.InRange(land.Average(p => p.Sample.Wood), .05, .5); Assert.All(land, p => Assert.InRange(p.Sample.Moisture, 0, 1));
    }

    [Fact]
    public void ANewCraterIsReportedWithItsPlaceAndDepth()
    {
        var system = World.Build(); var luna = system["Luna"]; var look = Look("Luna"); var before = BodyGround.Of(luna, look, null, null)!; Assert.Same(before, BodyGround.Of(luna, look, null, before));
        var clock = new SimClock(.02); var modes = new SimulationModeController(clock); var crater = new Crater(Geography.Direction(12, 40), 3000, 400, 60); new BodyStateController(system, clock, modes, 0).AddCrater(luna, crater);
        var after = BodyGround.Of(luna, look, null, before)!; Assert.NotSame(before, after); var (direction, radius) = Assert.Single(after.ChangesSince(before)!); Assert.Equal(crater.BodyFixedDirection, direction); Assert.Equal(3000, radius);
        Assert.Equal(luna.SurfaceRadiusAt(direction), luna.Radius + after.Sample(direction, 0).Height, 6); Assert.True(after.Sample(direction, 0).Height < before.Sample(direction, 0).Height - 300);
    }

    // ---- plants and stones ----------------------------------------------

    [Fact]
    public void PadAndRoadsAreClearAndTheForestReturnsOutside()
    {
        foreach (var (x, z) in new[] { (0.0, 0.0), (0, -300), (70, -500), (-600, -1080), (-400, -600) }) Assert.Equal((0, 0), LaunchSiteClearing.At(x, z));
        Assert.Equal((1, 1), LaunchSiteClearing.At(3000, 2500)); var (wild, planted) = LaunchSiteClearing.At(700, 100); Assert.Equal(1, wild); Assert.InRange(planted, .1, .9);
    }

    [Fact]
    public void NothingGrowsOnTheLaunchSite()
    {
        var site = World.LaunchSites[0]; var shape = Shape(site.Body, World); Vec3d up = site.BodyFixedDirection; var (east, south) = LaunchComplexVisuals.Horizon(up); var patch = new ScatterPatchData(); var ids = new List<LodPatchId>(); int trees = 0, grass = 0;
        foreach (var layer in ScatterLayer.All)
        {
            ids.Clear(); ScatterPatchData.Near(layer, shape.Radius, shape.Radius, up * shape.Radius, layer.Index == 0 ? 2500 : 700, ids);
            foreach (var id in ids)
            {
                patch.Build(layer, shape, Look(site.Body), id); trees += patch.Counts[(int)ScatterKind.Broadleaf]; grass += patch.Counts[(int)ScatterKind.Grass];
                for (int i = 0; i < patch.Total; i++)
                {
                    var t = patch.Things[i].Offset; Vec3d at = patch.Origin + new Vec3d(t.X, t.Y, t.Z) - up * shape.Radius;
                    // Small things read the clearing off a grid of about 5 m, so they may enter the 14 m margin, but never come near the paving.
                    Assert.True(LaunchSiteClearing.At(Vec3d.Dot(at, east), Vec3d.Dot(at, south)).Wild > (layer.Exact ? .99 : .4), $"{layer.Index} at {Vec3d.Dot(at, east):0}, {Vec3d.Dot(at, south):0}");
                }
            }
        }
        Assert.True(trees > 200, $"{trees} trees"); Assert.True(grass > 1000, $"{grass} tufts");
    }

    [Theory]
    [InlineData("Terra")]
    [InlineData("Luna")]
    [InlineData("Rust")]
    public void APatchAlwaysHoldsTheSameThingsStandingOnTheGround(string name)
    {
        var shape = Shape(name); double sea = shape.OceanLevel ?? double.NegativeInfinity; int found = 0;
        foreach (var layer in ScatterLayer.All) foreach (var direction in Directions(40))
        {
            var ids = new List<LodPatchId>(); ScatterPatchData.Near(layer, shape.Radius, shape.Radius, direction * shape.Radius, 1, ids); var id = ids[0]; ScatterPatchData first = new(), second = new(); first.Build(layer, shape, Look(name), id);
            second.Build(layer, shape, Look(name), id with { X = id.X ^ 1 }); second.Build(layer, shape, Look(name), id); Assert.Equal(first.Total, second.Total); Assert.Equal(first.Things[..first.Total], second.Things[..second.Total]); found += first.Total;
            for (int kind = 0, at = 0; kind < first.Counts.Length; at += first.Counts[kind++]) for (int i = at + 1; i < at + first.Counts[kind]; i++) Assert.True(first.Things[i - 1].Rank <= first.Things[i].Rank);
            for (int i = 0; i < first.Total; i++)
            {
                var thing = first.Things[i]; Vec3d place = first.Origin + new Vec3d(thing.Offset.X, thing.Offset.Y, thing.Offset.Z); double height = shape.Ground!.Sample(place.Normalized(), 0).Height;
                Assert.True(height > sea); Assert.InRange(place.Length - shape.Radius - height, -4 - thing.Size, layer.Exact ? .1 : 6); Assert.True(thing.Offset.Length() <= first.Bound);
            }
        }
        Assert.True(found > 100, $"{found}");
    }

    /// <summary>Boulders lie on the mesh that is drawn, which cuts the corners of the ground by up to a metre.</summary>
    [Fact]
    public void StonesLieOnTheTrianglesThatAreDrawn()
    {
        var random = new Random(9); var indices = TerrainTile.BuildIndices(); int side = TerrainTile.Row; Vector2 At(int i) => new(i % side, i / side);
        for (int n = 0; n < 200; n++)
        {
            double x = random.NextDouble(), y = random.NextDouble(); double[] h = [random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble()]; double? drawn = null;
            for (int t = 0; t < TerrainTile.Grid * TerrainTile.Grid * 6 && drawn is null; t += 3)
            {
                Vector2 a = At((int)indices[t]), b = At((int)indices[t + 1]), c = At((int)indices[t + 2]); if (Math.Max(Math.Max(a.X, b.X), c.X) > 1 || Math.Max(Math.Max(a.Y, b.Y), c.Y) > 1) continue;
                double area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y), u = ((x - a.X) * (c.Y - a.Y) - (c.X - a.X) * (y - a.Y)) / area, v = ((b.X - a.X) * (y - a.Y) - (x - a.X) * (b.Y - a.Y)) / area; if (u < 0 || v < 0 || u + v > 1) continue;
                double Height(Vector2 p) => h[(int)p.X + 2 * (int)p.Y]; drawn = Height(a) * (1 - u - v) + Height(b) * u + Height(c) * v;
            }
            Assert.NotNull(drawn); Assert.Equal(drawn.Value, ScatterPatchData.OnMesh(h[0], h[1], h[2], h[3], x, y), 5);
        }
    }

    [Fact]
    public void SmallStonesAreManyAndLargeOnesFew()
    {
        foreach (var (kind, least, most) in new[] { (ScatterKind.Boulder, .75, 9.0), (ScatterKind.Stone, .10, 1.1), (ScatterKind.Pebble, .028, .16) })
        {
            Assert.Equal(least, ScatterPatchData.StoneSize(kind, 0, 9), 6); Assert.Equal(most, ScatterPatchData.StoneSize(kind, 1, 9), 6); double before = 0;
            for (int i = 0; i <= 100; i++) { double size = ScatterPatchData.StoneSize(kind, i / 100.0, 9); Assert.True(size > before); before = size; }
            Assert.True(ScatterPatchData.StoneSize(kind, .5, 9) < least + (most - least) * .15, "half of all stones are small");
        }
    }

    [Fact]
    public void SwarmsLeaveBareGroundBetweenThemAndKeepTheirNumber()
    {
        double radius = System["Luna"].Radius; var all = Directions(20000).Select(d => ScatterPatchData.Crowd(d, radius, 1, 1)).ToArray();
        Assert.InRange(all.Average(), .4, 1.6); Assert.True(all.Count(c => c < .2) > all.Length / 4); Assert.True(all.Max() > 2); Assert.All(Directions(50), d => Assert.Equal(1, ScatterPatchData.Crowd(d, radius, 0, 1)));
    }

    [Fact]
    public void EveryWorldWithSolidGroundIsItsOwnPlace()
    {
        var seen = new HashSet<string>();
        foreach (string name in new[] { "Cinder", "Veil", "Luna", "Rust", "Pebble", "Dray", "Anvil", "Morsel", "Forge", "Rime", "Murk", "Waif", "Hush" })
        {
            var look = Look(name); Assert.True(look.Boulders > 0, name); Assert.NotEqual(new StoneAppearance(), look.Stones);
            Assert.True(seen.Add(string.Join(' ', look.Ground.Select(g => $"{g.Pattern} on {g.On}")) + $" {look.Stones.Shape} {look.Stones.Largest} {look.MidColor[0] / look.MidColor[2]:F1}"), $"{name} looks like another world");
        }
    }

    [Theory]
    [InlineData(600000)]
    [InlineData(12000)]
    public void PatchesReachAsFarAsAsked(double radius)
    {
        var random = new Random(4); var ids = new List<LodPatchId>();
        foreach (var layer in ScatterLayer.All) foreach (var up in Directions(12))
        {
            ids.Clear(); ScatterPatchData.Near(layer, radius, radius, up * (radius + 20), layer.Reach, ids); Assert.Equal(ids.Count, ids.Distinct().Count()); Assert.All(ids, id => Assert.Equal(layer.Depth(radius), id.Depth)); double edge = TerrainTile.EdgeMeters(radius, layer.Depth(radius));
            Assert.InRange(ids.Count, 1, (int)(Math.PI * Math.Pow(layer.Reach / edge * 1.6 + 2, 2) * 2.2) + 8);
            for (int i = 0; i < 40; i++)
            {
                Vec3d side = Vec3d.Cross(up, new(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .5)).Normalized(); double angle = layer.Reach * .98 / radius * random.NextDouble(); Vec3d at = up * Math.Cos(angle) + side * Math.Sin(angle); if ((at * radius - up * (radius + 20)).Length > layer.Reach) continue;
                var home = new List<LodPatchId>(); ScatterPatchData.Near(layer, radius, radius, at * radius, .01, home); Assert.Contains(home, ids.Contains);
            }
        }
    }

    [Fact]
    public void EveryShapeIsClosedOverItsOwnPointsAndFitsItsUnit()
    {
        var (vertices, indices, near, far) = ScatterMeshes.Create(); int points = vertices.Length / ScatterMeshes.FloatsPerVertex; Assert.All(vertices, v => Assert.True(float.IsFinite(v)));
        foreach (var shape in near.Concat(far))
        {
            Assert.True(shape.IndexCount > 0 && shape.IndexCount % 3 == 0);
            for (int i = 0; i < shape.IndexCount; i++)
            {
                int v = shape.BaseVertex + indices[shape.FirstIndex + i]; Assert.InRange(v, shape.BaseVertex, points - 1); int at = v * ScatterMeshes.FloatsPerVertex;
                Assert.InRange(new Vector3(vertices[at], vertices[at + 1], vertices[at + 2]).Length(), 0, 1.5f); Assert.Equal(1, new Vector3(vertices[at + 3], vertices[at + 4], vertices[at + 5]).Length(), 3);
            }
        }
        for (int kind = 0; kind < near.Length; kind++) Assert.True(far[kind].IndexCount <= near[kind].IndexCount);
    }

    // ---- light ----------------------------------------------------------

    [Fact]
    public void ShadowMapsGrowWithAltitudeAndTheFinestCoversALanding()
    {
        Assert.Equal(0, SceneRenderer.ReliefExponent(2)); int last = 0; for (double h = 1; h < 1e6; h *= 1.2) { int now = SceneRenderer.ReliefExponent(h); Assert.InRange(now, last, last + 1); last = now; }
        for (int i = 0; i < 8; i++) Assert.Equal(4, SceneRenderer.ReliefWidth(i + 1) / SceneRenderer.ReliefWidth(i), 9);
    }

    [Fact]
    public void MoonlightGrowsWithSizeAndPhaseButNeverTurnsNightIntoDay()
    {
        Assert.Equal(0, SceneRenderer.Moonlight(.02, -1)); Assert.True(SceneRenderer.Moonlight(.02, 1) > 1.8 * SceneRenderer.Moonlight(.02, 0)); Assert.True(SceneRenderer.Moonlight(.05, 1) > SceneRenderer.Moonlight(.02, 1)); Assert.InRange(SceneRenderer.Moonlight(1, 1), 0, .05);
    }

    [Fact]
    public void SunsetDepthReddensALowSunAndLeavesNoonAlone()
    {
        var air = Look("Terra").Atmosphere!; Assert.True(air.SunsetDepth > 0); var plain = AtmosphereMedium.From(air with { SunsetDepth = 0 }, 600000); var deep = AtmosphereMedium.From(air, 600000);
        double[] Seen(AtmosphereMedium m, double mu) => AtmosphereTables.IntegrateTransmittance(m, m.GroundRadius, mu, 64);
        for (int c = 0; c < 3; c++) Assert.Equal(Seen(plain, 1)[c], Seen(deep, 1)[c], 3); double Red(AtmosphereMedium m) => Seen(m, .03)[0] / Math.Max(1e-12, Seen(m, .03)[2]); Assert.True(Red(deep) > 3 * Red(plain));
    }

    /// <summary>A dusty sky with a low sun fell from bright to nearly black within a few dozen degrees.</summary>
    [Theory] [InlineData("Rust")] [InlineData("Murk")]
    public void ADustySkyIsBrightAllRound(string name)
    {
        var air = Look(name).Atmosphere!; double g = air.MieAnisotropy; double Haze(double degrees) => air.Evenness + (1 - air.Evenness) * (1 - g * g) / Math.Pow(1 + g * g - 2 * g * Math.Cos(degrees * Math.PI / 180), 1.5);
        Assert.InRange(Haze(30) / Haze(90), 1, 7); Assert.InRange(Haze(60) / Haze(120), 1, 3);
        var medium = AtmosphereMedium.From(air, System[name].Radius); var through = AtmosphereTables.IntegrateTransmittance(medium, medium.GroundRadius, 1, 64); Assert.True(-Math.Log(through[1]) > .15, "there is enough dust overhead to light the sky");
    }

    // ---- launch site ----------------------------------------------------

    [Fact]
    public void CuttingASiteIntoPiecesKeepsEveryTriangle()
    {
        var random = new Random(9); var points = Enumerable.Range(0, 900).Select(_ => new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle())).ToArray(); var indices = Enumerable.Range(0, 3000).Select(_ => (uint)random.Next(900)).ToArray();
        var model = new PartModel([new(new(points, points, [.. points.Select(p => new Vector2(p.X, p.Y))], indices), default!)], []); var pieces = LaunchComplexVisuals.InPieces(model, 700); Assert.True(pieces.Sections.Count >= 5);
        Assert.All(pieces.Sections, s => Assert.InRange(s.Mesh.Indices.Length, 3, 700)); Assert.Equal(indices.Select(i => points[i]), pieces.Sections.SelectMany(s => s.Mesh.Indices.Select(i => s.Mesh.Positions[i])));
    }

    // ---- short pieces of GPU work ---------------------------------------

    [Fact]
    public void InstancesShareADrawOnlyWhileTheyCoverLittle()
    {
        var random = new Random(5); var pixels = Enumerable.Range(0, 400).Select(_ => (float)(random.NextDouble() < .1 ? 900 : random.NextDouble() * 90)).ToArray(); int draws = 0;
        for (int first = 0; first < pixels.Length; draws++)
        {
            int next = SceneRenderer.Together(pixels, first, 500); float covered = pixels[first..next].Sum(); Assert.True(next > first); Assert.True(covered <= 500 || next == first + 1);
            Assert.True(next == pixels.Length || covered + pixels[next] > 500, "a draw could have held more"); first = next;
        }
        Assert.InRange(draws, 40, 200);
    }

    /// <summary>In vacuum the volume that was marched grew with the square of a length at which nothing had been visible for a long time.</summary>
    [Fact]
    public void APlumeIsMarchedNoFartherThanItShines()
    {
        Assert.Equal(60, SceneRenderer.PlumeReach(40, 0, 6), 3); Assert.InRange(SceneRenderer.PlumeReach(40, 1, 6), 48, 80);
        foreach (float open in new[] { 0, .2f, .5f, .8f, 1 }) foreach (float burning in new[] { 4f, 14, 40, 60 })
        {
            float dim = SceneRenderer.PlumeReach(burning, open, .5f), bright = SceneRenderer.PlumeReach(burning, open, 8); Assert.InRange(dim, burning, bright); Assert.True(bright <= burning * (1.5f + 2.6f * open) + .001f);
        }
    }

    [Theory]
    [InlineData(RenderQuality.Low), InlineData(RenderQuality.Medium), InlineData(RenderQuality.High)]
    public void NoPartOfAScreenPassExceedsItsLimit(RenderQuality quality)
    {
        foreach (bool careful in new[] { true, false })
            foreach (var (width, height) in new[] { (1, 1), (330, 186), (992, 558), (1600, 900), (2560, 1440), (3840, 2160), (7680, 1080) })
                foreach (int reads in new[] { SceneRenderer.CloudReads(quality), SceneRenderer.AirReads(quality), SceneRenderer.ReliefReads(quality), 1 })
                {
                    var (columns, rows) = SceneRenderer.Cut(width, height, reads, careful); long covered = 0, limit = careful ? 8_000_000 : 256_000_000;
                    for (int y = 0; y < rows; y++) for (int x = 0; x < columns; x++)
                    {
                        long w = width * (x + 1) / columns - width * x / columns, h = height * (y + 1) / rows - height * y / rows; covered += w * h;
                        // Rounding may give one part an extra row or column.
                        Assert.True((w - 1) * (h - 1) * reads <= limit, $"{width}x{height} {quality} careful={careful}: {w}x{h} at {reads} reads");
                    }
                    Assert.Equal((long)width * height, covered);
                }
    }

    [Fact]
    public void EveryLoopInEveryShaderEndsAfterAFixedNumberOfTurns()
    {
        var assembly = typeof(SceneRenderer).Assembly; int loops = 0;
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".frag") || n.EndsWith(".vert") || n.EndsWith(".comp") || n.EndsWith(".glsl")))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!); string text = reader.ReadToEnd(); Assert.DoesNotMatch(@"\b(while|do)\s*[({]", Regex.Replace(text, "//.*", ""));
            foreach (Match loop in Regex.Matches(text, @"for \([^;]*;([^;]*);"))
            {
                loops++; Assert.True(Regex.IsMatch(loop.Groups[1].Value, @"[<>]=? *(-?\d+|[A-Z_]+|min\(.*, (\d+|[A-Z_]+)\))( &&.*)?$"), $"{name}: a value from outside the shader decides how often this loop runs: {loop.Value}");
            }
        }
        Assert.True(loops > 20);
    }

    [Fact]
    public void IntegratedGraphicsGoWithoutTheHeavyParts()
    {
        var there = SceneRenderer.DefaultFeatures(careful: true);
        Assert.Equal(LandscapeFeatures.None, there & (LandscapeFeatures.Scatter | LandscapeFeatures.TreeShadows | LandscapeFeatures.TerrainShadows | LandscapeFeatures.Batches));
        Assert.Equal(LandscapeFeatures.All, SceneRenderer.DefaultFeatures(careful: false)); Assert.True(there.HasFlag(LandscapeFeatures.Clouds | LandscapeFeatures.Air | LandscapeFeatures.GroundDetail));
        Assert.True(SceneRenderer.IsIntegrated("Mesa Intel(R) Graphics (RKL GT1)")); Assert.False(SceneRenderer.IsIntegrated("NVIDIA GeForce RTX 3090/PCIe/SSE2"));
    }

    [Fact]
    public void ScreenRowsNeverLeaveOutPartOfASphere()
    {
        var random = new Random(5); const double tan = .5;
        for (int n = 0; n < 4000; n++)
        {
            double depth = random.NextDouble() * 50 - 5, up = random.NextDouble() * 60 - 30, radius = .1 + random.NextDouble() * 8; var (low, high) = SceneRenderer.ScreenRows(depth, up, radius, tan); Assert.InRange(low, 0, 1); Assert.InRange(high, low, 1);
            double angle = random.NextDouble() * 2 * Math.PI, z = depth + radius * Math.Cos(angle), y = up + radius * Math.Sin(angle); if (z <= 0) continue;
            double row = .5 + .5 * y / (z * tan); if (row is >= 0 and <= 1) Assert.InRange(row, low - 1e-9, high + 1e-9);
        }
    }

    /// <summary>The inverse of how OpenGL picks a face and a place on it for a direction, from the table in its specification.</summary>
    [Fact]
    public void Cube_map_texels_point_where_the_card_will_look_for_them()
    {
        for (int face = 0; face < 6; face++)
            foreach (double x in new[] { -.97, -.4, 0, .31, .97 })
                foreach (double y in new[] { -.97, -.2, 0, .55, .97 })
                {
                    var d = SceneRenderer.CubeDirection(face, x, y); Assert.Equal(1, d.Length, 12); double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
                    var (found, s, t, m) = ax > ay && ax > az ? (d.X > 0 ? (0, -d.Z, -d.Y, ax) : (1, d.Z, -d.Y, ax)) : ay > az ? (d.Y > 0 ? (2, d.X, d.Z, ay) : (3, d.X, -d.Z, ay)) : d.Z > 0 ? (4, d.X, -d.Y, az) : (5, -d.X, -d.Y, az);
                    Assert.Equal(face, found); Assert.Equal(x, s / m, 12); Assert.Equal(y, t / m, 12);
                }
    }

    private sealed class HalfSea : IGround
    {
        public double Amplitude => 1000;
        public GroundSample Sample(in Vec3d direction, double smallestMeters) => new(direction.X > 0 ? 400 : -400) { Moisture = direction.Y > 0 ? 1 : .2f };
    }

    [Fact]
    public void Clouds_know_the_land_and_the_moisture_below_them()
    {
        const int Size = 8; byte[] wet = SceneRenderer.LandBelow(new SurfaceShape(600000, new HalfSea(), 0), Size), dry = SceneRenderer.LandBelow(new SurfaceShape(600000, new HalfSea(), null), Size); Assert.Equal(Size * Size * 6 * 2, wet.Length);
        for (int face = 0; face < 6; face++) for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++)
        {
            var d = SceneRenderer.CubeDirection(face, (x + .5) / Size * 2 - 1, (y + .5) / Size * 2 - 1); int at = ((face * Size + y) * Size + x) * 2;
            Assert.Equal(d.X > 0 ? 255 : 0, wet[at]); Assert.Equal(d.Y > 0 ? 255 : 51, wet[at + 1]); Assert.Equal(255, dry[at]);
        }
    }
}
