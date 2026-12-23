using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Taking off from and landing on the real, uneven ground of the shipped worlds.</summary>
public class TerrainFlightTests
{
    private static CraftLoadout Lander() => new PartCatalog(TestWorld.Content).Assemble(PartSize.S, "starter", 2, true);

    private static FlightSession At(string body, double latitude, double longitude, LaunchKind kind) =>
        new(TestWorld.Content, TestWorld.World with { LaunchSites = [new("here", "Here", body, latitude, longitude)] }, Lander(), kind);

    /// <summary>Closest distance between any foot or hull point and the ground, metres.</summary>
    private static double Clearance(FlightSession flight)
    {
        var vessel = flight.Vessel; var body = vessel.Parent; double time = flight.Clock.CurrentSeconds;
        Vec3d position = vessel.ParentRelativeState(time).Position; var attitude = vessel.ParentRelativeAttitude(time).Orientation;
        return flight.Active.Loadout.ContactPoints(flight.Active.GearDeployed).Min(p =>
        {
            Vec3d world = position + attitude.Rotate(p - vessel.CenterOfMass);
            return world.Length - body.SurfaceRadiusAt(body.Rotation?.ToBodyFixed(world, time) ?? world);
        });
    }

    /// <summary>Descends on throttle alone, reading only what the HUD shows.</summary>
    private static void Land(FlightSession flight, int seconds)
    {
        double lowest = double.PositiveInfinity;
        for (int i = 0; i < seconds * 50 && flight.Vessel.Mode != VesselMode.Landed; i++)
        {
            var t = flight.Telemetry; double gravity = flight.Vessel.Parent.GravitationalParameter / t.Position.LengthSquared, brake = t.MaxThrustNewtons / t.MassKg - gravity;
            double wanted = -Math.Min(80, 1.5 + Math.Sqrt(.7 * Math.Max(.1, brake) * Math.Max(0, t.AltitudeTerrain - 12)));
            flight.Controls.Throttle = Math.Clamp((gravity + 2 * (wanted - t.VerticalSpeed)) / Math.Max(.1, t.MaxThrustNewtons / t.MassKg), 0, 1);
            flight.Tick(); lowest = Math.Min(lowest, Clearance(flight));
        }
        Assert.Equal(VesselMode.Landed, flight.Vessel.Mode);
        Assert.True(lowest > -.5, $"A foot went {-lowest:F2} m into the ground.");
    }

    /// <summary>A save holds the shape of the worlds in it, so a craft that landed before a world was reshaped still stands on its own ground.</summary>
    [Fact]
    public void A_craft_landed_on_ground_that_was_reshaped_since_stands_where_it_stood()
    {
        var shipped = TestWorld.World.Build()["Forge"]; var save = JsonNode.Parse(At("Forge", 14, 24, LaunchKind.Descent).Save())!; var simulation = JsonNode.Parse((string)save["simulation"]!)!;
        static IEnumerable<JsonObject> Objects(JsonNode? n) => n switch { JsonObject o => o.SelectMany(p => Objects(p.Value)).Prepend(o), JsonArray a => a.SelectMany(Objects), _ => [] };
        var steps = Objects(simulation).Single(o => (string?)o["Name"] == "Forge" && o.ContainsKey("Terrain"))["Terrain"]!["Shape"]!["Terraces"]!; steps["RiserFraction"] = .22; steps["Strength"] = .85; save["simulation"] = simulation.ToJsonString();
        var old = FlightSession.Load(TestWorld.Content, save.ToJsonString()); Land(old, 600); var seat = old.Vessel.LandedBodyFixedPosition;
        var back = FlightSession.Load(TestWorld.Content, old.Save()); for (int i = 0; i < 100; i++) back.Tick();
        Assert.Equal(VesselMode.Landed, back.Vessel.Mode); Assert.InRange(Clearance(back), -.01, .01); Assert.True((back.Vessel.LandedBodyFixedPosition - seat).Length < .5);
        Assert.True(Enumerable.Range(0, 40).Max(i => { var d = Geography.Direction(10 + i * .1, 24); return Math.Abs(back.System["Forge"].SurfaceRadiusAt(d) - shipped.SurfaceRadiusAt(d)); }) > 10, "the shipped ground is no longer the same");
    }

    [Theory]
    [InlineData("Luna", 5, -30)]
    [InlineData("Luna", 28, -18)]
    [InlineData("Luna", -60, 100)]
    [InlineData("Rust", 18, -108)]
    [InlineData("Rust", -6, 60)]
    [InlineData("Pebble", 20, 30)]
    [InlineData("Rime", 10, 10)]
    [InlineData("Forge", 14, 24)]
    [InlineData("Anvil", -22, 40)]
    [InlineData("Terra", 20, 105)]
    [InlineData("Murk", 5, 60)]
    public void A_lander_descends_settles_and_leaves_again(string body, double latitude, double longitude)
    {
        var flight = At(body, latitude, longitude, LaunchKind.Descent);
        Assert.InRange(flight.Telemetry.AltitudeTerrain + flight.Vessel.CenterOfMass.Y - flight.Vessel.GroundContactPoints.Min(p => p.Y), 1499, 1501); // the radar reads from the feet
        Land(flight, 600);
        var landed = flight.Telemetry;
        Assert.True(flight.Active.Condition == HullCondition.Intact, $"{flight.Active.Condition} at {flight.Vessel.TouchdownSpeed:F1} m/s, pitch {landed.PitchDegrees:F0}, {landed.AltitudeTerrain:F1} m, TWR {landed.ThrustToWeight:F1}");
        Assert.Equal(0, Clearance(flight), 3);
        double height = flight.Telemetry.AltitudeTerrain;
        Assert.InRange(height, 0, 12);

        flight.Controls.Throttle = 1;
        for (int i = 0; i < 300; i++) flight.Tick();
        Assert.Equal(VesselMode.Physics, flight.Vessel.Mode);
        Assert.True(flight.Telemetry.AltitudeTerrain > height + 5, $"Only {flight.Telemetry.AltitudeTerrain - height:F1} m up.");
        Assert.Equal(HullCondition.Intact, flight.Active.Condition);
    }

    [Fact]
    public void Cape_Meridian_is_level_dry_and_by_the_sea()
    {
        var world = TestWorld.World; var terra = world.Build()["Terra"]; var site = world.Site("cape");
        Vec3d up = site.BodyFixedDirection, east = Vec3d.Cross(Vec3d.UnitY, up).Normalized(), north = Vec3d.Cross(up, east);
        Vec3d Offset(double e, double n) => (up + (east * e + north * n) / terra.Radius).Normalized();
        for (int e = -900; e <= 900; e += 100) for (int n = -900; n <= 900; n += 100) Assert.Equal(terra.Radius + 28, terra.SurfaceRadiusAt(Offset(e, n)));
        Assert.True(Ground.SlopeDegrees(terra, up) < 1e-3);
        // Open water within sight to the east and all the way down range; mountains inland.
        double Height(double e) => terra.Terrain!.Value.HeightAt(Offset(e, 0));
        Assert.InRange(Enumerable.Range(10, 90).First(i => Height(i * 100) < 0) * 100, 2000, 5000);
        Assert.All(Enumerable.Range(6, 34), i => Assert.True(Height(i * 1000) < 0, $"land {i} km down range"));
        Assert.True(Enumerable.Range(10, 60).Max(i => Height(-i * 1000)) > 1500);
    }

    [Fact]
    public void Landing_sites_are_a_real_choice()
    {
        var system = TestWorld.World.Build();
        double Gentle(string body)
        {
            int good = 0;
            for (int i = 0; i < 2000; i++)
            {
                double y = 1 - (2 * i + 1) / 2000.0, r = Math.Sqrt(1 - y * y), a = i * 2.399963229728653;
                if (Ground.SlopeDegrees(system[body], new(r * Math.Cos(a), y, r * Math.Sin(a))) < 8) good++;
            }
            return good / 2000.0;
        }
        Assert.InRange(Gentle("Luna"), .3, .7); Assert.InRange(Gentle("Rust"), .5, .9); Assert.InRange(Gentle("Pebble"), .03, .3);
    }
}
