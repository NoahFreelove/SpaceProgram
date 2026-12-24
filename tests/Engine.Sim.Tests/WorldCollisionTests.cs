using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Xunit;
using Xunit.Abstractions;

namespace Engine.Sim.Tests;

/// <summary>Two worlds of the home system run into each other: what is left, and that nothing went missing.</summary>
public sealed class WorldCollisionTests(ITestOutputHelper output)
{
    private const double G = DisruptionPlanner.GravitationalConstant;
    private const string Worlds = """
    {"name":"Sun","mu":1.17e18,"radius":2.6e8,"children":[
      {"name":"Terra","mu":3.5316e12,"radius":600000,"orbit":{"a":1.36e10,"e":0,"i":0,"raan":0,"argPe":0,"meanAnomalyAtEpoch":0,"epoch":0},"rotation":{"period":21600,"epochAngle":5.9,"epoch":0},
       "terrain":{"seed":1969,"amplitude":7500,"featureScale":0.4,"octaves":6},"seaLevel":100,"atmosphere":{"seaLevelDensity":1.225,"scaleHeight":5000,"topAltitude":70000,"composition":"N2/O2"},"children":[
        {"name":"Luna","mu":6.5138398e10,"radius":200000,"orbit":{"a":1.2e7,"e":0.01,"i":0.05,"raan":0,"argPe":0,"meanAnomalyAtEpoch":1,"epoch":0},"rotation":{"period":138000,"epochAngle":0,"epoch":0},"terrain":{"seed":711,"amplitude":7000,"featureScale":0.4,"octaves":6}}]},
      {"name":"Rust","mu":3.267e11,"radius":330000,"orbit":{"a":2.15e10,"e":0.062,"i":0.0279,"raan":0.84,"argPe":3.58,"meanAnomalyAtEpoch":3.456,"epoch":0},"rotation":{"period":66000,"epochAngle":0.7,"epoch":0},
       "terrain":{"seed":7703,"amplitude":13500,"featureScale":0.4,"octaves":6},"atmosphere":{"seaLevelDensity":0.09,"scaleHeight":6800,"topAltitude":52000,"composition":"CO2/Ar"},"children":[
        {"name":"Pebble","mu":7.2e6,"radius":12000,"orbit":{"a":2.4e6,"e":0.015,"i":0.02,"raan":0.35,"argPe":0,"meanAnomalyAtEpoch":0.7,"epoch":0},"rotation":{"period":40867,"epochAngle":0,"epoch":0},"terrain":{"seed":6611,"amplitude":3400,"featureScale":0.4,"octaves":6},"physicsAltitude":4200},
        {"name":"Dray","mu":1.8496e8,"radius":34000,"orbit":{"a":6.4e6,"e":0.04,"i":0.209,"raan":3.49,"argPe":1.22,"meanAnomalyAtEpoch":4.36,"epoch":0},"rotation":{"period":177981,"epochAngle":0,"epoch":0},"terrain":{"seed":6612,"amplitude":5200,"featureScale":0.4,"octaves":6},"physicsAltitude":7000}]}]}
    """;

    private sealed record World(StarSystem System, SimClock Clock, SimulationModeController Vessels, BodyStateController Bodies)
    {
        public string Save() => SaveGame.Save(System, Clock, Vessels, Bodies);
        public World Reloaded() { var l = SaveGame.Load(Save()); return new(l.System, l.Clock, l.Controller, l.BodyController); }
        public bool Has(string name) => System.Bodies.Any(b => b.Name == name);
    }
    private static World Open()
    {
        var system = StarSystem.LoadFromJson(Worlds); var clock = new SimClock(.02); var vessels = new SimulationModeController(clock); return new(system, clock, vessels, new BodyStateController(system, clock, vessels, 123));
    }
    private static string Event(string bodies, string body, string at, double after, double b, string resolution = """{"type":"collide"}""") =>
        "{\"events\":[{\"id\":\"doom\",\"trigger\":{\"type\":\"atTime\",\"seconds\":1},\"effects\":[{\"type\":\"promoteNBody\",\"bodies\":[" + bodies + "],\"aim\":{\"body\":\"" + body + "\",\"at\":\"" + at + "\",\"afterSeconds\":" + after.ToString("R") +
        ",\"impactParameter\":" + b.ToString("R") + "},\"resolution\":{\"effects\":[" + resolution + "]}}]}]}";
    private static World Doomed(string bodies, string body, string at, double after, double b)
    { var w = Open(); w.Bodies.InstallEvents(EventScenario.LoadFromJson(Event(bodies, body, at, after, b), w.System)); return w; }

    private readonly record struct Sums(double Mass, Vec3d Middle, Vec3d Momentum);
    /// <summary>Mass, middle and momentum of some bodies and of every piece of debris, in the frame of the root.</summary>
    private static Sums Of(World w, params string[] names)
    {
        double t = w.Clock.CurrentSeconds, mass = 0; Vec3d middle = Vec3d.Zero, momentum = Vec3d.Zero;
        void Add(double m, in Vec3d x, in Vec3d v) { mass += m; middle += x * m; momentum += v * m; }
        foreach (var b in w.System.Bodies.Where(b => names.Contains(b.Name))) { var s = b.AbsoluteState(t); Add(b.GravitationalParameter / G, s.Position, s.Velocity); }
        foreach (var f in w.Bodies.DebrisFields) { var c = f.Parent.AbsoluteState(t); foreach (var p in f.Particles) { var s = p.Mode == DebrisMode.Rails ? OrbitalMechanics.ToStateVectors(p.Orbit, t) : new(p.PhysicsPosition, p.PhysicsVelocity); Add(p.MassKg, c.Position + s.Position, c.Velocity + s.Velocity); } }
        return new(mass, middle / mass, momentum);
    }
    /// <summary>All turning about a middle that moves: of some bodies round it, of each round itself, and of every piece.</summary>
    private static Vec3d Turning(World w, in Vec3d middle, in Vec3d drift, params string[] names)
    {
        double t = w.Clock.CurrentSeconds; Vec3d sum = Vec3d.Zero, at = middle, moving = drift;
        void Add(double m, in Vec3d x, in Vec3d v) => sum += Vec3d.Cross(x - at, v - moving) * m;
        foreach (var b in w.System.Bodies.Where(b => names.Contains(b.Name))) { var s = b.AbsoluteState(t); Add(b.GravitationalParameter / G, s.Position, s.Velocity); sum += Spin(b); }
        foreach (var f in w.Bodies.DebrisFields) { var c = f.Parent.AbsoluteState(t); foreach (var p in f.Particles) { var s = OrbitalMechanics.ToStateVectors(p.Orbit, t); Add(p.MassKg, c.Position + s.Position, c.Velocity + s.Velocity); } }
        return sum;
    }
    private static Vec3d Spin(CelestialBody b) => (b.Rotation?.AngularVelocity ?? Vec3d.Zero) * (.4 * b.GravitationalParameter / G * b.Radius * b.Radius);

    /// <summary>Runs until two worlds have met, and asks of that very tick that nothing went missing.</summary>
    private WorldCollision Meet(World w, double most = 1e-11, double offBalance = 1e-6)
    {
        var mass = w.System.Bodies.ToDictionary(b => b.Name, b => b.GravitationalParameter / G); var spins = w.System.Bodies.ToDictionary(b => b.Name, Spin); var ways = w.System.Bodies.ToDictionary(b => b.Name, b => b.Rotation); WorldCollision? what = null;
        w.Bodies.BodyImpact += hit =>
        {
            Assert.True(w.Bodies.Collisions.Count > 0, string.Join("; ", w.Bodies.Events!.States.Select(e => e.Detail))); what = w.Bodies.Collisions[^1]; double a = mass[hit.BodyA.Name], b = mass[hit.BodyB.Name], total = a + b; Vec3d middle = (hit.StateA.Position * a + hit.StateB.Position * b) / total, motion = (hit.StateA.Velocity * a + hit.StateB.Velocity * b) / total;
            var after = Of(w, what.Larger, what.Smaller); double speed = new Vec3d(what.Motion[0], what.Motion[1], what.Motion[2]).Length, reach = what.OldRadius + what.OldFarRadius;
            double dm = Math.Abs(after.Mass / total - 1), dx = (after.Middle - middle).Length / reach, dv = (after.Momentum / total - motion).Length / speed;
            output.WriteLine($"{what.Kind}, b {what.ImpactParameter:0.000}, {speed:N0} m/s, energy {what.Energy:E2} J, heat {what.Heat:E2} J, ring {what.RingKg:E2} kg, lost {what.LostKg:E2} kg, crater {what.CraterRadius:N0} m, new ground {what.NewGround}/{what.FarNewGround}. Missing: mass {dm:E1}, middle {dx:E1} of the touching distance, momentum {dv:E1} of the speed");
            foreach (var f in w.Bodies.DebrisFields) output.WriteLine($"  field round {f.Parent.Name}: {f.Particles.Count} pieces, {f.Particles.Sum(p => p.MassKg):E3} kg, {f.MinRadius:N0} to {f.MaxRadius:N0} m");
            foreach (var n in new[] { what.Larger, what.Smaller }.Where(w.Has)) { var x = w.System[n]; output.WriteLine($"  {n}: {x.Radius:N0} m, mu {x.GravitationalParameter:E4}, day {x.Rotation?.SiderealPeriodSeconds:N0} s, terrain {x.Terrain?.AmplitudeMeters:N0} m"); }
            Assert.InRange(dm, 0, 1e-13); Assert.InRange(dx, 0, most); Assert.InRange(dv, 0, most); Assert.True(what.Heat > 0);
            Assert.InRange(w.Bodies.DebrisFields.Sum(f => f.Particles.Count), 0, BodyStateController.CollisionDebris);
            Vec3d whole = Vec3d.Cross(hit.StateB.Position - hit.StateA.Position, hit.StateB.Velocity - hit.StateA.Velocity) * (a * b / total) + spins[hit.BodyA.Name] + spins[hit.BodyB.Name], left = Turning(w, middle, motion, what.Larger, what.Smaller);
            output.WriteLine($"  turning: {whole.Length:E3} before, {left.Length:E3} after, off by {(left - whole).Length / whole.Length:P4}"); Vec3d off = left - whole;
            // Ground that stays keeps its poles, so only what turns about them can be handed on.
            bool allNew = what.NewGround && (what.SmallerIsGone || what.FarNewGround); if (!allNew && w.Has(what.Larger)) off = w.System[what.Larger].Rotation!.Value.SpinAxis * Vec3d.Dot(off, w.System[what.Larger].Rotation!.Value.SpinAxis);
            Assert.InRange(off.Length / whole.Length, 0, offBalance);
            // The wound is where the blow fell, and the sky does not jump over whoever stands there.
            double t = w.Clock.CurrentSeconds; Vec3d normal = new(what.Normal[0], what.Normal[1], what.Normal[2]); if (w.Has(what.Larger) && w.System[what.Larger].Rotation is { } now)
            {
                Assert.InRange((now.ToParentRelative(new(what.Site[0], what.Site[1], what.Site[2]), t) - normal).Length, 0, 1e-9);
                if (!what.NewGround && ways[what.Larger] is { } was) Assert.InRange((now.ToParentRelative(Vec3d.UnitX, t) - was.ToParentRelative(Vec3d.UnitX, t)).Length, 0, 1e-9);
            }
        };
        w.Vessels.Advance(51); Assert.Single(w.Bodies.NBodyWindows); for (int i = 0; i < 2000 && what is null; i++) w.Vessels.Advance(1000000);
        Assert.True(what is not null, string.Join("; ", w.Bodies.Events!.States.Select(e => e.Detail))); return what!;
    }

    [Fact]
    public void LunaComesDownOnTerraAndTerraIsAnotherWorldWithARing()
    {
        var w = Doomed("\"Terra\",\"Luna\"", "Luna", "Terra", 14400, .65); var what = Meet(w, 1e-9); var terra = w.System["Terra"];
        Assert.Equal(CollisionKind.Merger, what.Kind); Assert.InRange(what.Tick * .02 - 1, 14400 * .995, 14400 * 1.005); Assert.InRange(what.ImpactParameter, .63, .67); Assert.False(w.Has("Luna"));
        Assert.True(what.NewGround); Assert.InRange(terra.Radius, 602000, 604000); Assert.Null(terra.SeaLevelAltitude); Assert.NotNull(terra.Atmosphere); Assert.NotEqual(1969, terra.Terrain!.Value.Seed); Assert.Empty(terra.Craters);
        var ring = Assert.Single(w.Bodies.DebrisFields, f => f.Parent == terra); Assert.True(ring.MinRadius > terra.ClearRadius); Assert.True(ring.MaxRadius < 3 * terra.Radius); Assert.False(ring.Scattered);
        Assert.True(Assert.Single(w.Bodies.DebrisFields, f => f.Parent == w.System.Root).Scattered);
        // The rest of the system goes on, and so does the save.
        long day = w.Clock.TickCount; w.Vessels.Advance(1000000); Assert.Equal(day + 1000000, w.Clock.TickCount); Assert.Empty(w.Bodies.NBodyWindows); Assert.Equal(w.Save(), w.Reloaded().Save()); Assert.Single(w.Reloaded().Bodies.Collisions);
    }

    [Theory, InlineData("\"Terra\",\"Luna\"", "Luna", "Terra", 14400, .65), InlineData("\"Rust\",\"Pebble\",\"Dray\"", "Pebble", "Dray", 10800, .2)]
    public void NewGroundHasHeightsAndSeasOfLavaAndAHollowWhereItCameDown(string bodies, string body, string at, double after, double b)
    {
        var w = Doomed(bodies, body, at, after, b); var what = Meet(w, 1e-4); var world = w.System[what.Larger]; var ground = world.Terrain!.Value; Assert.NotNull(ground.Shape);
        var random = new SplitMix64(5); double sum = 0, squares = 0; int flat = 0; const int places = 4000;
        for (int i = 0; i < places; i++)
        {
            double z = random.NextInRange(-1, 1), a = random.NextInRange(0, 2 * Math.PI), r = Math.Sqrt(1 - z * z); var here = ground.TraitsAt(new Vec3d(r * Math.Cos(a), z, r * Math.Sin(a))); Assert.InRange(Math.Abs(here.Height), 0, ground.AmplitudeMeters);
            sum += here.Height; squares += here.Height * here.Height; if (here.Flooded > .5) flat++;
        }
        double mean = sum / places, spread = Math.Sqrt(squares / places - mean * mean) / ground.AmplitudeMeters, middle = ground.HeightAt(new Vec3d(what.Site[0], what.Site[1], what.Site[2])); output.WriteLine($"spread {spread:P0} of {ground.AmplitudeMeters:N0} m, {(double)flat / places:P0} lava, {middle:N0} m where it came down, {mean:N0} m on the average");
        Assert.InRange(spread, .08, .5); Assert.InRange((double)flat / places, .08, .6); Assert.InRange(middle, -ground.AmplitudeMeters, mean);
    }

    [Fact]
    public void PebbleOnlyDigsABasinInRust()
    {
        var w = Doomed("\"Rust\",\"Pebble\"", "Pebble", "Rust", 3600, .4); var what = Meet(w, 1e-6); var rust = w.System["Rust"];
        Assert.Equal(CollisionKind.Merger, what.Kind); Assert.False(w.Has("Pebble")); Assert.False(what.NewGround); Assert.Equal(330000, rust.Radius); Assert.Equal(7703, rust.Terrain!.Value.Seed);
        var basin = Assert.Single(rust.Craters); Assert.InRange(basin.RadiusMeters, 30000, 60000); Assert.True((basin.BodyFixedDirection - new Vec3d(what.Site[0], what.Site[1], what.Site[2])).Length < 1e-12);
    }

    [Fact]
    public void TwoSmallMoonsLeaveARingWhereTheyMet()
    {
        var w = Doomed("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 14000, .2); var what = Meet(w, 1e-6); Assert.Equal(CollisionKind.Erosion, what.Kind); Assert.InRange(what.ImpactParameter, .17, .23);
        Assert.False(w.Has("Pebble")); Assert.True(what.NewGround); Assert.Equal("Rust", what.Around); var ring = Assert.Single(w.Bodies.DebrisFields); Assert.Equal("Rust", ring.Parent.Name); Assert.False(ring.Scattered); Assert.True(ring.MinRadius > w.System["Rust"].ClearRadius);
        Assert.True(w.System["Dray"].GravitationalParameter < 1.8496e8); Assert.True(w.System["Dray"].Radius < 34000);
    }

    /// <summary>The faster they come, the less stays where it was. What no moon's planet can hold goes round the sun; it was refused once, and the two went on as if nothing had happened.</summary>
    [Theory] [InlineData(5000, "Rust")] [InlineData(2000, "Sun")] [InlineData(500, "Sun")]
    public void TwoMoonsThatMeetTooFastAreNoMore(double after, string round)
    {
        var w = Doomed("\"Rust\",\"Pebble\",\"Dray\"", "Pebble", "Dray", after, .2); var what = Meet(w, 1e-6); Assert.Equal((CollisionKind.Shattered, round), (what.Kind, what.Around)); Assert.False(w.Has("Pebble") || w.Has("Dray"));
        var pieces = Assert.Single(w.Bodies.DebrisFields); Assert.Equal(round, pieces.Parent.Name); Assert.True(pieces.Particles.Count > 300); w.Vessels.Advance(500000); Assert.Equal(w.Save(), w.Reloaded().Save());
    }

    [Fact]
    public void AGrazeLetsBothGoOnPoorer()
    {
        var w = Doomed("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 22000, .96); var what = Meet(w, 1e-6);
        Assert.Equal(CollisionKind.HitAndRun, what.Kind); Assert.True(w.Has("Pebble") && w.Has("Dray")); for (int i = 0; i < 400 && w.Bodies.NBodyWindows.Count > 0; i++) w.Vessels.Advance(100000);
        Assert.Empty(w.Bodies.NBodyWindows); output.WriteLine(string.Join("; ", w.System["Rust"].Children.Select(c => $"{c.Name} a {c.Orbit!.Value.SemiMajorAxis:N0} e {c.Orbit.Value.Eccentricity:0.000}"))); Assert.Single(w.Bodies.Collisions);
        Assert.Equal(w.Save(), w.Reloaded().Save());
    }

    /// <summary>A date that is known is prepared for on another thread. One that comes as a surprise is not. Nobody may be able to tell.</summary>
    [Fact]
    public void ACourseThatWasWorkedOutAheadIsTheSameToTheLastBit()
    {
        const string bodies = "\"Rust\",\"Pebble\",\"Dray\""; string Way(World w) => string.Join(" ", new[] { "Rust", "Pebble", "Dray" }.Select(n => w.System[n].AbsoluteState(w.Clock.CurrentSeconds)).Select(s => $"{s.Position.X:R} {s.Position.Y:R} {s.Position.Z:R} {s.Velocity.X:R} {s.Velocity.Y:R} {s.Velocity.Z:R}"));
        void Heavier(World w) { var tx = w.Bodies.BeginTransaction(); tx.SetMass(w.System["Rust"], 3.3e11); w.Bodies.Commit(tx); }
        // In the second round Rust changes after the course has been laid. Nobody may follow the old one.
        foreach (bool changes in new[] { false, true })
        {
            var known = Doomed(bodies, "Pebble", "Dray", 12000, .2); known.Vessels.Advance(10); if (changes) Heavier(known); known.Vessels.Advance(60);
            var surprised = Open(); surprised.Vessels.Advance(10); if (changes) Heavier(surprised); surprised.Vessels.Advance(40); surprised.Bodies.InstallEvents(EventScenario.LoadFromJson(Event(bodies, "Pebble", "Dray", 12000, .2), surprised.System)); surprised.Vessels.Advance(20);
            Assert.Equal((ScenarioEventPhase.Running, new SimTime(50)), (known.Bodies.Events!.States[0].Phase, known.Bodies.Events.States[0].StartedTick!.Value)); Assert.Equal(known.Bodies.Events.States[0], surprised.Bodies.Events!.States[0]); Assert.Equal(Way(known), Way(surprised));
        }
    }

    [Theory] [InlineData("\"Terra\",\"Luna\"", "Luna", "Terra", 14400, .65)] [InlineData("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 22000, .96)] [InlineData("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 12000, .2)]
    public void WarpAndSavesMakeNoDifference(string bodies, string body, string at, double after, double b)
    {
        var one = Doomed(bodies, body, at, after, b); var two = Doomed(bodies, body, at, after, b); long end = (long)(after * 50) + 300000;
        while (one.Clock.TickCount < end) one.Vessels.Advance(Math.Min(1000000, end - one.Clock.TickCount));
        for (int i = 0; two.Clock.TickCount < end; i++) { two.Vessels.Advance(Math.Min(37211, end - two.Clock.TickCount)); if (i % 5 == 0) two = two.Reloaded(); }
        Assert.NotEmpty(one.Bodies.Collisions); Assert.Empty(one.Bodies.NBodyWindows); Assert.Equal(one.Save(), two.Save());
    }
    [Fact]
    public void WhatIsLeftOfAMoonMayComeDownInItsTurn()
    {
        var w = Doomed("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 12000, .2); for (int i = 0; i < 100 && (w.Bodies.Collisions.Count == 0 || w.Bodies.NBodyWindows.Count > 0); i++) w.Vessels.Advance(200000);
        Assert.Equal(["Dray", "Rust"], w.Bodies.Collisions.Select(c => c.Larger)); Assert.Empty(w.System["Rust"].Children); Assert.Equal(w.Save(), w.Reloaded().Save());
    }

    [Fact]
    public void TheMoonsOfALostWorldFindAnotherOrGoWithIt()
    {
        var w = Doomed("\"Terra\",\"Rust\"", "Rust", "Terra", 5e6, .3); double before = w.System["Terra"].GravitationalParameter; var what = Meet(w, 1e-4); Assert.Equal("Terra", what.Larger); Assert.False(w.Has("Rust")); Assert.True(what.NewGround);
        Assert.True(w.System["Terra"].GravitationalParameter > before); foreach (var moon in w.System.Bodies.Where(b => b.Name is "Pebble" or "Dray" or "Luna")) { output.WriteLine($"{moon.Name} goes round {moon.Parent!.Name}: a {moon.Orbit!.Value.SemiMajorAxis:N0} e {moon.Orbit.Value.Eccentricity:0.00}"); Assert.Contains(moon, moon.Parent.Children); }
        Assert.Equal(w.Save(), w.Reloaded().Save()); w.Vessels.Advance(1000000);
    }

    [Fact]
    public void WhoIsThereIsHandedOnAndWhoStoodThereIsNamed()
    {
        var w = Doomed("\"Terra\",\"Luna\"", "Luna", "Terra", 14400, .65); double mu = w.System["Luna"].GravitationalParameter, high = w.System["Terra"].GravitationalParameter;
        var round = new Vessel("Round Luna", w.System["Luna"], new OrbitalElements(260000, 0, .1, 0, 0, 0, 0, mu), 1000); var over = new Vessel("Over Terra", w.System["Terra"], new OrbitalElements(4e6, 0, .1, 0, 0, 0, 0, high), 1000); w.Vessels.Register(round); w.Vessels.Register(over);
        WorldsCollidedEventArgs? told = null; w.Bodies.WorldsCollided += e => told = e; w.Vessels.Advance(51); Assert.Equal("Luna", round.Parent.Name); Assert.InRange(round.ParentRelativeState(w.Clock.CurrentSeconds).Position.Length, 255000, 265000);
        for (int i = 0; i < 20000 && told is null; i++) w.Vessels.Advance(100); Assert.NotNull(told); Assert.Empty(told!.Value.OnTheGround);
        Assert.DoesNotContain(w.Vessels.Vessels, v => v.Parent.Name == "Luna"); Assert.Contains(over.Parent.Name, new[] { "Terra", "Sun" }); w.Vessels.Advance(1000);
    }

    [Fact]
    public void AnAuthorIsToldWhatCannotBe()
    {
        string Refusal(string json) => EventScenario.Validate(json, Open().System).ToString(); const string pair = "\"Terra\",\"Luna\"";
        Assert.DoesNotContain("event-", Refusal(Event(pair, "Luna", "Terra", 14400, .3))); Assert.Contains("must be among the bodies", Refusal(Event("\"Terra\"", "Luna", "Terra", 14400, .3)));
        Assert.Contains("impactParameter", Refusal(Event(pair, "Luna", "Terra", 14400, .98))); Assert.Contains("event-unknown-body", Refusal(Event(pair, "Nowhere", "Terra", 14400, .3)));
        Assert.Contains("collide belongs", Refusal("""{"events":[{"id":"x","trigger":{"type":"atTime","seconds":1},"effects":[{"type":"collide"}]}]}"""));
        // A way that leads through the planet takes longer, or is refused when its time comes and leaves the world as it was.
        var late = Doomed("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 9000, .2); Assert.InRange(Meet(late, 1e-6).Tick * .02, 9500, 18001);
        var w = Doomed("\"Rust\",\"Pebble\",\"Dray\"", "Dray", "Pebble", 4000, .2); w.Vessels.Advance(51); Assert.Equal(ScenarioEventPhase.Failed, w.Bodies.Events!.States[0].Phase); Assert.Contains("leads through Rust", w.Bodies.Events.States[0].Detail); Assert.Empty(w.Bodies.NBodyWindows);
    }
}
