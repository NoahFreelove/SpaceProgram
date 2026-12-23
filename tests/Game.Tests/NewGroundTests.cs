using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The dunes of Rust, Murk and Terra got a new outline. Whoever stood on the old ones has to stand on the new ones.</summary>
public sealed class NewGroundTests(ITestOutputHelper output)
{
    /// <summary>Written by the game as it was the day before the dunes changed.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Old = Read();
    private static Dictionary<string, string> Read()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Saves", "old-ground.json.gz")); using var zip = new GZipStream(file, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(zip)!;
    }
    private static JsonNode Simulation(string save) => JsonNode.Parse((string)JsonNode.Parse(save)!["simulation"]!)!;
    private static CelestialBody WorldOf(string save, string name) => SaveGame.Load(Simulation(save).ToJsonString()).System[name];
    private static bool IsNew(CelestialBody body) => body.Terrain!.Value.Shape!.Dunes!.Ragged > 0;

    /// <summary>How far the lowest point of a craft is above the ground, metres.</summary>
    internal static double Feet(FlightSession f, FlightCraft craft)
    {
        double t = f.Clock.CurrentSeconds; var v = craft.Vessel; Vec3d at = v.ParentRelativeState(t).Position; var r = v.ParentRelativeAttitude(t).Orientation;
        return craft.Loadout.ContactPoints(craft.GearDeployed).Min(p => { Vec3d x = at + r.Rotate(p - v.CenterOfMass); return x.Length - v.Parent.SurfaceRadiusAt(v.Parent.Rotation?.ToBodyFixed(x, t) ?? x); });
    }
    private static double Lean(FlightCraft craft, double t) => Math.Acos(Math.Clamp(Vec3d.Dot(craft.Vessel.ParentRelativeAttitude(t).Orientation.Rotate(Vec3d.UnitY), craft.Vessel.ParentRelativeState(t).Position.Normalized()), -1, 1)) * 180 / Math.PI;

    [Theory, InlineData("rust-falls-ground", "Rust"), InlineData("rust-rises-ground", "Rust"), InlineData("murk-falls-ground", "Murk"), InlineData("murk-rises-ground", "Murk"), InlineData("terra-falls-ground", "Terra"), InlineData("terra-rises-ground", "Terra")]
    public void WhoStoodOnTheOldDunesStandsOnTheNew(string save, string name)
    {
        var was = WorldOf(Old[save], name); Assert.False(IsNew(was));
        var f = FlightSession.Load(TestWorld.Content, Old[save]); var body = f.Vessel.Parent; Assert.Equal(name, body.Name); Assert.True(IsNew(body), "the save kept its old ground");
        double t = f.Clock.CurrentSeconds; Vec3d stood = body.Rotation!.Value.ToBodyFixed(f.Vessel.ParentRelativeState(t).Position, t).Normalized();
        double moved = body.SurfaceRadiusAt(stood) - was.SurfaceRadiusAt(stood); output.WriteLine($"{save}: the ground moved by {moved:N1} m, feet {Feet(f, f.Active):N3} m, leaning {Lean(f.Active, t):N1} degrees");
        Assert.True(Math.Abs(moved) > 50); Assert.InRange(Feet(f, f.Active), -.05, .05);
        for (int i = 0; i < 1000; i++) f.Tick();
        t = f.Clock.CurrentSeconds; Assert.Equal(FlightSituation.Landed, f.Telemetry.Situation); Assert.Equal(HullCondition.Intact, f.Active.Condition); Assert.InRange(Feet(f, f.Active), -.05, .05); Assert.True(Lean(f.Active, t) < 20); Assert.InRange(f.Telemetry.AltitudeTerrain, -.5, 20);
        Vec3d stands = body.Rotation!.Value.ToBodyFixed(f.Vessel.ParentRelativeState(t).Position, t).Normalized(); Assert.True((stands - stood).Length * body.Radius < 2, "it wandered off");
        string again = f.Save(); Assert.Equal(again, FlightSession.Load(TestWorld.Content, again).Save());
    }

    /// <summary>Somebody who is about to land has chosen a spot. It stays what it is until the craft stands on it.</summary>
    [Theory, InlineData("rust-rises-descent", "Rust"), InlineData("murk-rises-descent", "Murk")]
    public void TheGroundWaitsForWhoeverIsAboutToLand(string save, string name)
    {
        var f = FlightSession.Load(TestWorld.Content, Old[save]); Assert.False(IsNew(f.System[name]));
        double height = f.Telemetry.AltitudeTerrain; var was = WorldOf(Old[save], name); double t = f.Clock.CurrentSeconds; Vec3d at = f.Vessel.ParentRelativeState(t).Position;
        Assert.InRange(at.Length - was.SurfaceRadiusAt(was.Rotation!.Value.ToBodyFixed(at, t)) - height, 0, 5);   // the height is that of its feet
        // Every other world is up to date all the same.
        Assert.All(f.System.Bodies.Where(b => b.Name != name && b.Terrain?.Shape?.Dunes is not null), b => Assert.True(IsNew(b), b.Name));
    }

    /// <summary>A save of the same system from the day before: what the game would have written with the old ground.</summary>
    private static WorldDefinition Yesterday()
    {
        var root = (JsonObject)TestWorld.World.Root.DeepClone(); Undo(root); return TestWorld.World with { Root = root };
        static void Undo(JsonObject body) { if (body["terrain"]?["shape"]?["dunes"] is JsonObject dunes) dunes.Remove("ragged"); foreach (var child in (body["children"] as JsonArray)?.OfType<JsonObject>() ?? []) Undo(child); }
    }

    /// <summary>A tower stands on a flat floor and would not stand on the flank of a dune. Then nothing changes for it.</summary>
    [Fact]
    public void NobodyFallsOverBecauseOfNewGround()
    {
        var before = Yesterday(); var old = before.Build()["Rust"]; var now = TestWorld.World.Build()["Rust"]; Assert.False(IsNew(old)); Assert.True(IsNew(now));
        var spot = (from i in Enumerable.Range(0, 60000) let d = Geography.Direction(-40 + i / 300 * .4, -170 + i % 300 * 1.1) let s = Ground.SlopeDegrees(now, d) where s > 14 && Ground.SlopeDegrees(old, d) < 2 orderby s descending select d).First();
        var tower = new PartCatalog(TestWorld.Content).Build(new("tower", "Tower", [new("pod", "command-S"), new("t", "tank-S-long", "pod"), new("t2", "tank-S-long", "t"), new("t3", "tank-S-long", "t2"), new("e", "vacuum-S", "t3")]));
        var f = FlightSession.Begin(TestWorld.Content, before, tower, new FlightStart("sol", "Rust", StartWay.Ground).At(Geography.FromDirection(spot).Latitude, Geography.FromDirection(spot).Longitude)).Session; Assert.True(f.Telemetry.PitchDegrees > 80);
        var g = FlightSession.Load(TestWorld.Content, f.Save()); for (int i = 0; i < 1000; i++) g.Tick();
        output.WriteLine($"now {Ground.SlopeDegrees(now, spot):N1} degrees, pitch {g.Telemetry.PitchDegrees:N1}, new ground {IsNew(g.System["Rust"])}");
        Assert.True(g.Telemetry.PitchDegrees > 75); Assert.Equal(HullCondition.Intact, g.Active.Condition); Assert.InRange(Feet(g, g.Active), -.05, .05);
    }

    /// <summary>What lies on another craft is turned with it and goes on lying there, on a dune that rose and leans under both.</summary>
    [Fact]
    public void ACraftOnACraftStaysOnIt()
    {
        var before = Yesterday(); var old = before.Build()["Rust"]; var now = TestWorld.World.Build()["Rust"]; var parts = new PartCatalog(TestWorld.Content);
        var spot = (from i in Enumerable.Range(0, 60000) let d = Geography.Direction(-40 + i / 300 * .4, -170 + i % 300 * 1.1) let s = Ground.SlopeDegrees(now, d) where s is > 6 and < 12 && Ground.SlopeDegrees(old, d) < 1 orderby Math.Abs(now.SurfaceRadiusAt(d) - old.SurfaceRadiusAt(d)) descending select d).First();
        var start = new FlightStart("sol", "Rust", StartWay.Ground).At(Geography.FromDirection(spot).Latitude, Geography.FromDirection(spot).Longitude);
        var below = FlightSession.Begin(TestWorld.Content, before, parts.Build(new("cabin", "Cabin", [new("pod", "command-L")])), start).Session; below.Controller.Rename(below.Vessel, "Below"); below.Active.VesselName = "Below";
        var above = FlightSession.Begin(TestWorld.Content, before, parts.Build(new("capsule", "Capsule", [new("pod", "command-S"), new("shield", "shield-S", "pod")])), start).Session; above.Controller.SwitchToPhysics(above.Vessel);
        var f = Universe.Launch(above, below.Save(), 0, [], out _); Assert.False(IsNew(f.System["Rust"]));
        double t = f.Clock.CurrentSeconds; Vec3d under = f.Crafts.Single(c => c != f.Active).Vessel.ParentRelativeState(t).Position; f.Controller.MoveApart(f.Vessel, null, under + under.Normalized() * 4 - f.Vessel.PhysicsPosition); for (int i = 0; i < 3000 && f.Vessel.Mode != VesselMode.Landed; i++) f.Tick();
        var on = Assert.Single(f.Vessel.RestsOn); t = f.Clock.CurrentSeconds; (double, double) Lie(FlightSession s) { double u = s.Clock.CurrentSeconds; var v = s.Vessel; var o = v.RestsOn.Single(); var back = o.ParentRelativeAttitude(u).Orientation.Conjugate(); return ((v.ParentRelativeState(u).Position - o.ParentRelativeState(u).Position).Length, Vec3d.Dot(back.Rotate(v.ParentRelativeAttitude(u).Orientation.Rotate(Vec3d.UnitY)), Vec3d.UnitY)); }
        var g = FlightSession.Load(TestWorld.Content, f.Save()); Assert.True(IsNew(g.System["Rust"]), "the save kept its old ground"); Assert.Equal(VesselMode.Landed, g.Vessel.Mode); Assert.Equal(on.Name, Assert.Single(g.Vessel.RestsOn).Name);
        output.WriteLine($"the ground moved by {now.SurfaceRadiusAt(spot) - old.SurfaceRadiusAt(spot):N1} m and leans {Ground.SlopeDegrees(now, spot):N1} degrees; leaning {Lean(f.Active, t):N1} before, {Lean(g.Active, t):N1} now");
        var (far, along) = Lie(f); var (farNow, alongNow) = Lie(g); Assert.Equal(far, farNow, 6); Assert.Equal(along, alongNow, 9); Assert.True(Lean(g.Active, t) > 4); Assert.InRange(Feet(g, g.Crafts.Single(c => c != g.Active)), -.05, .05);
        string save = g.Save(); Assert.Equal(save, FlightSession.Load(TestWorld.Content, save).Save()); for (int i = 0; i < 500; i++) g.Tick(); Assert.Equal(VesselMode.Landed, g.Vessel.Mode); Assert.Single(g.Vessel.RestsOn);
    }

    /// <summary>A career goes on in the world it was in, and that is an old save too.</summary>
    [Fact]
    public void ACraftLeftOnADuneByACareerStandsThereAtTheNextLaunch()
    {
        var pad = new FlightSession(TestWorld.Content, TestWorld.World, TestWorld.Launcher(), craftName: "Second"); string old = Old["rust-rises-ground"];
        var f = Universe.Launch(pad, old, 40000, [], out _); var left = f.Crafts.Single(c => c != f.Active);
        Assert.True(IsNew(f.System["Rust"])); Assert.Equal(VesselMode.Landed, left.Vessel.Mode); Assert.InRange(Feet(f, left), -.05, .05); Assert.InRange(Feet(f, f.Active), -.05, .05); Assert.True(f.Active.Clamped);
    }

    /// <summary>Ground that something came down on, or that was levelled for a pad, is not what the file describes any more, and is left alone.</summary>
    [Fact]
    public void GroundThatIsNoLongerTheOldGroundIsLeftAlone()
    {
        var f = FlightSession.Begin(TestWorld.Content, Yesterday(), FlightStartTests.Lander(), new FlightStart("sol", "Rust", StartWay.Pad)).Session; Assert.NotNull(f.Start!.FieldPad);
        string save = f.Save(); var g = FlightSession.Load(TestWorld.Content, save); Assert.False(IsNew(g.System["Rust"])); Assert.InRange(Feet(g, g.Active), -.05, .05); Assert.True(IsNew(g.System["Murk"]));
    }

    /// <summary>Launch sites stay where they are to the bit, and no named place is drowned, dried or turned into a cliff.</summary>
    [Fact]
    public void PlacesAreStillThere()
    {
        var before = Yesterday().Build(); var now = TestWorld.World.Build();
        foreach (var site in TestWorld.World.LaunchSites) Assert.Equal(before[site.Body].SurfaceRadiusAt(site.BodyFixedDirection), now[site.Body].SurfaceRadiusAt(site.BodyFixedDirection));
        foreach (var body in now.Bodies.Where(b => b.Terrain is not null))
            foreach (var place in Game.Core.World.Place.On(TestWorld.Content, body))
            {
                Vec3d d = Geography.Direction(place.Latitude, place.Longitude); var old = before[body.Name]; double moved = body.SurfaceRadiusAt(d) - old.SurfaceRadiusAt(d); if (Math.Abs(moved) > .01) output.WriteLine($"{body.Name}, {place.Name}: {moved:N1} m");
                Assert.Equal(StartSpots.IsWater(old, d), StartSpots.IsWater(body, d)); if (place.Kind == "sea") continue;
                var spot = StartSpots.Near(body, place.Latitude, place.Longitude); Assert.True(spot.Level, $"nowhere to stand at {place.Name}"); Assert.False(StartSpots.IsWater(body, spot.Direction));
            }
    }
}
