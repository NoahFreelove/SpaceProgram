using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;

namespace Game.Tests;

/// <summary>The solar system as a place to fly round: consistent, reachable, described and named.</summary>
public class WorldAtlasTests
{
    private static readonly ContentDatabase Content = TestWorld.Content;
    private static readonly WorldDefinition Sol = Content.Get<WorldDefinition>("systems", "sol");
    private static readonly StarSystem System = Sol.Build();

    [Fact]
    public void The_system_has_nothing_to_warn_about() => Assert.Empty(StarSystem.Validate(Sol.Root.ToJsonString()).Issues);

    private static readonly StarSystem[] All = [.. Content.All<WorldDefinition>("systems").Select(w => w.Build())];

    [Fact]
    public void Every_body_is_described_and_has_a_biome_everywhere()
    {
        var bodies = All.SelectMany(s => s.Bodies).Where(b => !b.IsBarycentre).ToArray();
        foreach (var body in bodies)
        {
            var info = BodyInfo.For(Content, body); Assert.NotNull(info); Assert.Equal(body.Name, info.Name);
            Assert.False(string.IsNullOrWhiteSpace(info.Description) || string.IsNullOrWhiteSpace(info.Remark), body.Name);
            for (int lat = -90; lat <= 90; lat += 15) for (int lon = -180; lon < 180; lon += 24) Assert.NotEqual("unknown", Biomes.At(Content, body, lat, lon).Id);
        }
        Assert.Equal(bodies.Length, Content.Entries("bodies").Count); Assert.Equal(bodies.Length, Content.Entries("ground").Count);
    }

    [Fact]
    public void Spheres_of_influence_nest_and_air_ends_below_the_physics_altitude()
    {
        foreach (var body in System.Bodies.Where(b => b.Parent is not null))
        {
            Assert.True(body.PhysicsExitRadius < body.SoiRadius * .6, body.Name);
            // A craft parked just above the air must be able to coast: one that cannot holds time at 100x for every later flight.
            if (body.Atmosphere is { } air) Assert.Equal(air.TopAltitude, body.PhysicsAltitude);
            if (body.Parent!.Parent is not null) Assert.True(body.Orbit!.Value.ApoapsisRadius + body.SoiRadius < body.Parent.SoiRadius, body.Name);
            foreach (var other in body.Parent.Children.Where(o => o != body)) Assert.True(Math.Max(other.Orbit!.Value.PeriapsisRadius - body.Orbit!.Value.ApoapsisRadius,
                body.Orbit.Value.PeriapsisRadius - other.Orbit.Value.ApoapsisRadius) > body.SoiRadius + other.SoiRadius, $"{body.Name} and {other.Name} can meet");
        }
    }

    [Fact]
    public void Everywhere_is_reachable_with_modest_rockets_and_far_is_dearer_than_near()
    {
        var costs = TransferEstimates.From(System, System["Terra"], 80000).ToDictionary(t => t.Body);
        Assert.Equal(System.Bodies.Count - 2, costs.Count);
        Assert.All(costs.Values, t => { Assert.InRange(t.Total, 900, 5000); Assert.True(t.FlightSeconds > 0 && t.WindowSeconds >= 0); });
        Assert.InRange(costs["Luna"].Departure, 830, 880); Assert.InRange(costs["Luna"].Total, 1000, 1400);
        Assert.InRange(costs["Rust"].Departure, 1000, 1200); Assert.True(costs["Rust"].Aerobraking && !costs["Cinder"].Aerobraking);
        Assert.True(costs["Goliath"].Departure > costs["Rust"].Departure && costs["Hush"].Departure > costs["Sable"].Departure && costs["Cinder"].Departure > costs["Veil"].Departure);
        Assert.True(costs["Hush"].FlightSeconds > costs["Goliath"].FlightSeconds && costs["Goliath"].FlightSeconds > costs["Rust"].FlightSeconds);
    }

    [Fact]
    public void Named_places_are_what_they_are_called()
    {
        var places = Content.All<Place>("places"); Assert.True(places.Count >= 40); Assert.Empty(Content.Issues);
        foreach (var place in places)
        {
            var body = All.SelectMany(s => s.Bodies).Single(b => b.Name == place.Body); Assert.InRange(place.Latitude, -90, 90); Assert.InRange(place.Longitude, -180, 180); Assert.InRange(place.Radius, 100, body.Radius);
            Assert.Contains(place.Kind, (string[])["site", "sea", "plain", "range", "peak", "crater", "canyon", "region"]); Assert.False(string.IsNullOrWhiteSpace(place.Description));
            double height = body.Terrain!.Value.HeightAt(place.BodyFixedDirection) - (body.SeaLevelAltitude ?? 0);
            if (place.Kind == "sea") Assert.True(height < 0, place.Id);
            else if (body.SeaLevelAltitude is not null) Assert.True(height > 0, place.Id);
            if (place.Kind == "peak") Assert.True(height > 1000, place.Id);
            if (place.Kind == "plain") Assert.True(Ground.SlopeDegrees(body, place.BodyFixedDirection, 200) < 10, place.Id);
            Assert.Equal(place.Id, Place.At(Content, body, place.BodyFixedDirection)!.Id);
        }
    }

    [Fact]
    public void Biomes_around_the_cape_read_as_a_map_does()
    {
        var terra = System["Terra"]; string At(double lat, double lon) => Biomes.At(Content, terra, lat, lon).Name;
        Assert.Equal("Cape Meridian", At(0, 136.6)); Assert.Equal("Cape shallows", At(0, 137.6)); Assert.Equal("Meridian highlands", At(2.2, 132.4)); Assert.Equal("Ocean deep", At(10, -75)); Assert.Equal("Ice cap", At(-84, 100));
        Assert.Equal(new Biome("terra/cape", "Cape Meridian", "Cape Meridian"), Biomes.At(Content, terra, 0, 136.6));
        Assert.Equal(("Dark plain", "Near Side"), (Biomes.At(Content, System["Luna"], 15, 0).Name, Biomes.At(Content, System["Luna"], 15, 0).Region));
        Assert.Equal("Far Side", Biomes.At(Content, System["Luna"], -47, 165).Region);
        Assert.Equal("Storm latitudes", Biomes.At(Content, System["Goliath"], 40, 0).Name);
    }
}
