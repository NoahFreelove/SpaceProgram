using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Game.Client;
using Game.Client.Flight;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;
using Xunit;

namespace Game.Tests;

/// <summary>Galaxies, places in them, and the nights that follow.</summary>
public sealed class HeavensTests
{
    private static readonly Lazy<ContentDatabase> Core = new(() => PlayableContent.Load([], GameRules.Create()));
    private static ContentDatabase With(params (string Path, string Text)[] files)
    {
        string mods = Directory.CreateTempSubdirectory("heavens-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(mods, "sky")).FullName, "pack.json"), """{ "id": "sky", "name": "Sky", "version": "1" }""");
            foreach (var (path, text) in files) { string file = Path.Combine(mods, "sky", path); Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, text); }
            return PlayableContent.Load([mods], GameRules.Create());
        }
        finally { Directory.Delete(mods, true); }
    }
    private static string System(string id, string place) => $$"""
        { "id": "{{id}}", "name": "{{id}}", {{place}} "launchSites": [ { "id": "here", "name": "Here", "body": "World", "latitude": 0, "longitude": 0 } ], "root":
          { "name": "Lamp", "mu": 9e17, "radius": 2.5e8, "children": [ { "name": "World", "mu": 3e12, "radius": 6e5, "physicsAltitude": 12000, "rotation": { "period": 80000, "epochAngle": 0, "epoch": 0 },
              "orbit": { "a": 1.6e10, "e": 0.0, "i": 0.0, "raan": 0.0, "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0 } } ] } }
        """;
    private const string Wheel = """{ "id": "mine", "name": "Mine", "kind": "spiral", "radius": 30000, "position": [500000, 0, 0], "pole": [0, 1, 0] }""";
    private static WorldDefinition World(ContentDatabase content, string id) => content.Get<WorldDefinition>("systems", id);

    /// <summary>The career's night is painted by hand. Whatever is added to the universe may add stars to it, and must leave the rest as it is.</summary>
    [Fact]
    public void TheNightOverTerraIsTheOneItAlwaysWas()
    {
        var sky = Skies.Of(Core.Value, World(Core.Value, "sol"))!; Assert.True(sky.Usual);
        float[] before = StarCatalog.Create(20261222, 16000), now = StarCatalog.Create(20261222, 16000, sky);
        Assert.Equal(before, now[..before.Length]); Assert.Equal(before.Length + sky.Stars.Count * StarCatalog.FloatsPerStar, now.Length);
        // The galaxy that comes into view on the map has its middle where the painted one has it (galaxy.comp).
        Vec3d pole = new Vec3d(.42, .62, -.66).Normalized(), middle = Vec3d.Cross(pole, new Vec3d(.3, -.4, .8)).Normalized();
        Assert.InRange(Vec3d.Dot((sky.Galaxies.Single(g => g.Id == Galaxy.Home).Middle - sky.Place).Normalized(), middle), .99999, 1.0000001);
        Assert.Equal(1, Vec3d.Dot(pole, sky.Galaxies.Single(g => g.Id == Galaxy.Home).Axis), 9);
    }

    [Fact]
    public void NeighboursAreStarsInEachOthersSky()
    {
        var content = Core.Value; var fromSol = Heavens.Around(content, World(content, "sol")).Single(n => n.System == "kitchen"); var fromKitchen = Heavens.Around(content, World(content, "kitchen")).Single(n => n.System == "sol");
        Assert.Equal(-1, Vec3d.Dot(fromSol.Way, fromKitchen.Way), 9); Assert.InRange(fromSol.LightYears, 3, 60); Assert.InRange(fromSol.Magnitude, -2, 6);
    }

    [Fact]
    public void AModCanAddAGalaxyAndASystemInIt()
    {
        var content = With(("galaxies/mine.json", Wheel), ("systems/far.json", System("far", """ "place": { "galaxy": "mine", "radius": 15000, "angle": 90, "height": 500 }, """)), ("systems/near.json", System("near", "")));
        Assert.Empty(content.Issues); var far = World(content, "far"); Vec3d at = Heavens.PositionOf(content, far); Assert.Equal(500, at.Y, 6); Assert.Equal(15000, Math.Sqrt(Math.Pow(at.X - 500000, 2) + at.Z * at.Z), 6);
        Assert.False(Skies.Of(content, far)!.Usual); Assert.Empty(Heavens.Around(content, far));
        // Without a place it has the sky of sol, and is in the same spot, so neither sees the other as a star.
        Assert.True(Skies.Of(content, World(content, "near"))!.Usual); Assert.DoesNotContain(Heavens.Around(content, World(content, "near")), n => n.System == "sol");
    }

    [Theory]
    [InlineData("\"radius\": 30000", "\"radius\": 5")] [InlineData("\"kind\": \"spiral\"", "\"kind\": \"square\"")] [InlineData("[0, 1, 0]", "[0, 0, 0]")] [InlineData("[0, 1, 0]", "[0, 1]")] [InlineData("\"radius\": 30000", "\"radius\": 30000, \"arms\": 900")] [InlineData("[500000, 0, 0]", "[1e300, 0, 0]")]
    public void WhatMakesNoSenseIsRefused(string good, string bad)
    {
        Assert.Contains(good, Wheel); var content = With(("galaxies/mine.json", Wheel.Replace(good, bad))); Assert.NotEmpty(content.Issues); Assert.Null(content.Find("galaxies", "mine"));
    }
    [Theory]
    [InlineData(""" "place": { "galaxy": "nowhere", "radius": 1 }, """)] [InlineData(""" "place": { "galaxy": "milky-way", "radius": -4 }, """)] [InlineData(""" "place": { "galaxy": "milky-way", "radius": 1e20 }, """)]
    public void ASystemIsSomewhereThatExists(string place) { var content = With(("systems/far.json", System("far", place))); Assert.NotEmpty(content.Issues); Assert.Null(content.Find("systems", "far")); }

    /// <summary>Near the middle the sky is full; far above the disc it is all but empty.</summary>
    [Fact]
    public void StarsStandCloserNearTheMiddle()
    {
        int Stars(double radius, double height) => StarCatalog.Create(1, 16000, Skies.Make(Core.Value, Core.Value.Get<Galaxy>("galaxies", Galaxy.Home).At(new(Galaxy.Home, radius, 200, height)), false, [])).Length / StarCatalog.FloatsPerStar;
        int middle = Stars(5000, 60), here = Stars(26000, 60), rim = Stars(48000, 60), above = Stars(26000, 14000); Assert.True(middle > here && here > rim && rim > above, $"{middle} {here} {rim} {above}"); Assert.InRange(here, 11000, 22000); Assert.True(middle <= 48000);
    }

    [Fact]
    public void ThePaintedSkyGivesWayLittleByLittle()
    {
        Assert.Equal(0, SceneRenderer.PulledOut(.001)); Assert.Equal(1, SceneRenderer.PulledOut(1000)); double last = 0;
        for (double d = .1; d < 1e4; d *= 1.02) { double now = SceneRenderer.PulledOut(d); Assert.InRange(now, last, last + .02); last = now; }
    }
}
