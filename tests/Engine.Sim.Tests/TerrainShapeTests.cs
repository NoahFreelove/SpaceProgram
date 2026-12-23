using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>Shaped terrain (PRECISION.md §70): exact repeatability, the hard bound, smoothness down to
/// footstep scale, level sites, and data that survives saving.</summary>
public class TerrainShapeTests
{
    /// <summary>Every section at once. Not a pretty world; do not tune it, the golden values depend on it.</summary>
    private const string Everything = """
    {
      "name": "Star", "mu": 1e18, "radius": 2e8,
      "children": [ {
        "name": "Kitchen", "mu": 1e12, "radius": 400000, "physicsAltitude": 20000,
        "orbit": { "a": 1e10, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 },
        "rotation": { "period": 40000, "epochAngle": 0, "epoch": 0 }, "seaLevel": -200,
        "terrain": { "seed": 99, "amplitude": 9000, "shape": {
          "warp": { "scaleMeters": 90000, "amountMeters": 14000 },
          "continents": { "scaleMeters": 300000, "octaves": 9, "profile": [[-1.2, -3500], [-0.1, -1500], [0, 0], [0.3, 600], [1.2, 2400]], "seaLevelMeters": -200 },
          "landforms": [
            { "kind": "bias", "direction": [1, 0, 0], "radiusMeters": 120000, "height": 0.5 },
            { "kind": "rise", "direction": [0, 1, 0], "radiusMeters": 90000, "height": 800 },
            { "kind": "basin", "direction": [0, 0, 1], "radiusMeters": 80000, "height": 2500 },
            { "kind": "volcano", "direction": [-1, 0, 0], "radiusMeters": 70000, "height": 6000 },
            { "kind": "range", "direction": [0, -1, 0], "radiusMeters": 90000, "height": 1 } ],
          "mountains": { "beltScaleMeters": 300000, "coverage": 0.2, "scaleMeters": 30000, "heightMeters": 3500, "smallestMeters": 20 },
          "canyons": { "scaleMeters": 120000, "widthMeters": 6000, "depthMeters": 900, "coverage": 0.3 },
          "terraces": { "stepMeters": 300, "riserFraction": 0.3, "strength": 0.5 },
          "craters": { "largestMeters": 12000, "smallestMeters": 4, "density": 1.4, "depthRatio": 0.12, "complexMeters": 3000, "floodedDensity": 0.4 },
          "flood": { "levelMeters": -900, "shoreMeters": 150, "buriesCratersAbove": 3000 },
          "hills": { "scaleMeters": 12000, "heightMeters": 200, "smallestMeters": 2 },
          "dunes": { "spacingMeters": 1500, "heightMeters": 60, "regionMeters": 200000, "coverage": 0.5 },
          "cracks": { "scaleMeters": 80000, "widthMeters": 2000, "depthMeters": 300, "ridgeMeters": 100, "coverage": 0.6 },
          "polarCaps": { "latitude": 70, "thicknessMeters": 500 },
          "plateaus": [ { "direction": [0.6, 0.48, 0.64], "radiusMeters": 1500, "blendMeters": 2000, "heightMeters": 640 } ] } } } ]
    }
    """;
    private static CelestialBody Kitchen() => StarSystem.LoadFromJson(Everything)["Kitchen"];

    private static IEnumerable<Vec3d> Sweep(int count)
    {
        for (int i = 0; i < count; i++)
        {
            double y = 1 - (2 * i + 1) / (double)count, r = Math.Sqrt(1 - y * y), a = i * 2.399963229728653;
            yield return new(r * Math.Cos(a), y, r * Math.Sin(a));
        }
    }

    /// <summary>Seen from orbit, sand that ends at one latitude all round is a mistake and not a desert.</summary>
    [Fact]
    public void Ragged_dunes_do_not_end_along_a_latitude()
    {
        double Spread(string dunes)
        {
            var terrain = StarSystem.LoadFromJson(Everything.Replace("\"regionMeters\": 200000, \"coverage\": 0.5 }", dunes))["Kitchen"].Terrain!.Value; var ends = new List<double>();
            for (int lon = 0; lon < 360; lon += 3)
                for (double lat = 60; lat > 5; lat -= .5)
                {
                    double a = lat * Math.PI / 180, b = lon * Math.PI / 180; if (terrain.TraitsAt(new(Math.Cos(a) * Math.Cos(b), Math.Sin(a), Math.Cos(a) * Math.Sin(b))).Dunes < .5) continue;
                    ends.Add(lat); break;
                }
            Assert.True(ends.Count > 20); double mean = ends.Average(); return Math.Sqrt(ends.Average(e => (e - mean) * (e - mean)));
        }
        double strips = Spread("\"regionMeters\": 200000, \"coverage\": 0.5 }"), ragged = Spread("\"regionMeters\": 200000, \"coverage\": 0.5, \"ragged\": 1 }"); Assert.True(ragged > strips * 1.5, $"{strips:F1} and {ragged:F1} degrees");
    }

    [Fact]
    public void Heights_match_recorded_bits()
    {
        // Recorded on x64 when §70 was written. A change here changes every world and strands saved landed craft.
        var terrain = Kitchen().Terrain!.Value;
        Vec3d[] at = [new(1, .1, .2), new(-.3, .8, .4), new(.2, -.9, .1), new(-1, .02, .01), new(.05, .1, 1), new(.7, .1, -.7)];
        long[] bits = [-4572254525473264249, -4572251803777147075, -4577625627239301323, 4662289564055578636, 4645606900006071228, 4645228617288762320];
        Assert.Equal(bits, at.Select(d => BitConverter.DoubleToInt64Bits(terrain.HeightAt(d))));
        var plain = new TerrainModel(42, 6000, .4, 8);
        long[] plainBits = [4650878637204407171, -4569611688652823153, -4574933246988999266, 4657537901942103920, 4657985879938173087, 4654573121014651709];
        Assert.Equal(plainBits, at.Select(d => BitConverter.DoubleToInt64Bits(plain.HeightAt(d))));
    }

    [Fact]
    public void Separate_instances_and_threads_agree_to_the_bit()
    {
        var a = Kitchen().Terrain!.Value; var b = Kitchen().Terrain!.Value; var directions = Sweep(4000).ToArray();
        var parallel = new double[directions.Length]; Parallel.For(0, directions.Length, i => parallel[i] = a.HeightAt(directions[i]));
        for (int i = 0; i < directions.Length; i++)
        {
            Assert.Equal(b.HeightAt(directions[i]), parallel[i]);
            Assert.Equal(parallel[i], a.TraitsAt(directions[i]).Height);
            Assert.InRange(parallel[i], -9000, 9000);
        }
        Assert.True(parallel.Max() > 3000 && parallel.Min() < -900);
    }

    [Fact]
    public void Ground_is_continuous_and_gentle_at_the_size_of_a_landing_leg()
    {
        var body = Kitchen(); var terrain = body.Terrain!.Value; var steep = new List<double>();
        foreach (var d in Sweep(3000))
        {
            Vec3d side = Vec3d.Cross(d, Math.Abs(d.Y) < .9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
            double here = terrain.HeightAt(d);
            Assert.True(Math.Abs(terrain.HeightAt(d + side * (1e-6 / body.Radius)) - here) < 1e-3, "A micrometre step should not find a cliff.");
            steep.Add(Math.Abs(terrain.HeightAt(d + side * (1 / body.Radius)) - here));
        }
        steep.Sort();
        Assert.True(steep[steep.Count / 2] < .25, $"median rise over a metre: {steep[steep.Count / 2]:F2} m");
        Assert.True(steep[^30] < 1.6, $"99th percentile: {steep[^30]:F2} m");
    }

    [Fact]
    public void Plateaus_are_exactly_level_and_blend_without_a_step()
    {
        var body = Kitchen(); Vec3d centre = new Vec3d(.6, .48, .64).Normalized(), side = Vec3d.Cross(centre, Vec3d.UnitY).Normalized();
        double At(double metres) => body.Terrain!.Value.HeightAt(centre + side * (metres / body.Radius));
        for (double x = -1490; x <= 1490; x += 7) Assert.Equal(640, At(x));
        for (double x = 1400; x < 3700; x += 1) Assert.True(Math.Abs(At(x + 1) - At(x)) < 3, $"step at {x} m");
    }

    [Fact]
    public void Smaller_details_are_left_out_only_on_request()
    {
        var terrain = Kitchen().Terrain!.Value; double worst = 0;
        foreach (var d in Sweep(500)) { Assert.Equal(terrain.HeightAt(d), terrain.HeightAt(d, 0)); worst = Math.Max(worst, Math.Abs(terrain.HeightAt(d, 40) - terrain.HeightAt(d))); }
        Assert.InRange(worst, .01, 60);
    }

    [Fact]
    public void Traits_name_the_ground_they_describe()
    {
        var terrain = Kitchen().Terrain!.Value;
        Assert.Equal(1, terrain.TraitsAt(new(.6, .48, .64)).Plateau);
        Assert.True(terrain.TraitsAt(new(-1, 0, 0)).Volcano > .9);
        Assert.True(terrain.TraitsAt(new(0, 0, 1)).Crater > .9);
        Assert.True(terrain.TraitsAt(new(0, 1, 0)).Ice > .9);
        Assert.True(terrain.TraitsAt(new(0, -1, 0)).Mountains > .5);
    }

    [Fact]
    public void Shape_survives_a_save_and_old_worlds_do_not_mention_it()
    {
        var system = StarSystem.LoadFromJson(Everything); var clock = new SimClock(.02); var controller = new SimulationModeController(clock);
        string saved = SaveGame.Save(system, clock, controller, new BodyStateController(system, clock, controller, 1));
        var loaded = SaveGame.Load(saved);
        Assert.Equal(system["Kitchen"].Terrain, loaded.System["Kitchen"].Terrain);
        foreach (var d in Sweep(200)) Assert.Equal(system["Kitchen"].SurfaceRadiusAt(d), loaded.System["Kitchen"].SurfaceRadiusAt(d));
        Assert.Equal(saved, SaveGame.Save(loaded.System, loaded.Clock, loaded.Controller, loaded.BodyController));

        var plain = StarSystem.LoadFromJson("""{ "name": "Rock", "mu": 1e12, "radius": 400000, "terrain": { "seed": 1, "amplitude": 900, "featureScale": 0.4, "octaves": 6 } }""");
        clock = new(.02); controller = new(clock);
        Assert.DoesNotContain("shape", SaveGame.Save(plain, clock, controller, new BodyStateController(plain, clock, controller, 1)), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("\"scaleMeters\": 12000, \"heightMeters\": 200", "\"scaleMeters\": -1, \"heightMeters\": 200", "hills.scaleMeters")]
    [InlineData("\"largestMeters\": 12000", "\"largestMeters\": 90000", "craters.largestMeters")]
    [InlineData("\"kind\": \"range\"", "\"kind\": \"iceberg\"", "landforms[4].kind")]
    [InlineData("\"heightMeters\": 640", "\"heightMeters\": 64000", "plateaus[0].heightMeters")]
    [InlineData("[-0.1, -1500]", "[-2, -1500]", "values must increase")]
    [InlineData("\"smallestMeters\": 2 }", "\"smallestMeters\": 2, \"gian\": 0.5 }", "gian")]
    public void Bad_shapes_are_refused_with_the_name_of_the_field(string from, string to, string expected)
    {
        Assert.Contains(from, Everything); string json = Everything.Replace(from, to);
        var error = Assert.ThrowsAny<Exception>(() => StarSystem.LoadFromJson(json));
        Assert.True(error.ToString().Contains(expected, StringComparison.Ordinal), error.Message);
        Assert.True(StarSystem.Validate(json).HasErrors);
    }
}
