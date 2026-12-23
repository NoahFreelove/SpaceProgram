using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>A craft that comes down on something other than the ground has landed all the same.</summary>
public sealed class RestingTests(ITestOutputHelper output)
{
    private static readonly PartCatalog Catalog = new(TestWorld.Content);
    private static CraftLoadout Stock(string id) => new PartCatalog(TestWorld.Content).Build(PartCatalog.StockCrafts(TestWorld.Content).First(d => d.Id == id));

    /// <summary>Straight up and straight down again: the capsule comes to lie on the stage it dropped.</summary>
    private static FlightSession Fly(FlightSession s, Action? each = null)
    {
        s.Controls.Sas = SasMode.Course; s.Controls.CoursePitch = 90; s.Controls.Throttle = 1; s.Stage(); bool falling = false; long next = 0;
        for (int i = 0; i < 50 * 400 && !(falling && s.Telemetry.SurfaceSpeed < .05 && s.Telemetry.AltitudeTerrain < 20); i++)
        {
            s.Tick(); each?.Invoke(); if (s.Telemetry.AltitudeDatum > 1000) s.Controls.Throttle = 0;
            falling |= s.Telemetry.VerticalSpeed < -5;
            if (falling && s.Active.Loadout.RemainingStages.Count > 0 && s.Clock.TickCount >= next) { s.Stage(); next = s.Clock.TickCount + 100; }
        }
        return s;
    }
    private static FlightSession Pad() => new(TestWorld.Content, TestWorld.World, Stock("calling-card"), LaunchKind.Pad, "Capsule");
    /// <summary>Just after it came to lie there, and once that has counted.</summary>
    private static readonly Lazy<(string Lying, string Landed)> Saves = new(() =>
    {
        var s = Fly(Pad()); for (int i = 0; i < 20; i++) s.Tick(); string lying = s.Save(); Assert.Equal(VesselMode.Physics, s.Vessel.Mode);
        for (int i = 0; i < 300; i++) s.Tick(); return (lying, s.Save());
    });
    private static FlightSession Landed()
    {
        var s = FlightSession.Load(TestWorld.Content, Saves.Value.Landed); Assert.Equal(VesselMode.Landed, s.Vessel.Mode); Assert.True(s.Telemetry.AltitudeTerrain > 1, "This is about lying on something.");
        return s;
    }
    private static FlightCraft Below(FlightSession s) => s.Crafts.Single(c => c.Vessel == Assert.Single(s.Vessel.RestsOn));
    private static void Run(FlightSession s, int ticks) { for (int i = 0; i < ticks; i++) s.Tick(); }

    [Fact]
    public void ACapsuleOnItsOwnStageHasLanded()
    {
        var heard = new List<FlightEvent>(); var s = Pad(); s.EventRaised += heard.Add; Fly(s); Run(s, 500);
        foreach (var e in heard) output.WriteLine($"{e.Kind} {e.Subject}: {e.Message}");
        Assert.True(s.Telemetry.AltitudeTerrain > 1, "This is about lying on something."); Assert.Equal(FlightSituation.Landed, s.Telemetry.Situation); Assert.True(Below(s).IsDebris);
        // The speed is that of the knock, once: neither the gentle end of it nor the weight that has lain there since.
        var knock = Assert.Single(heard, e => e.Kind == FlightEventKind.Collision); var down = Assert.Single(heard, e => e.Kind == FlightEventKind.Touchdown && e.Subject == "Capsule");
        Assert.Equal(knock.Magnitude, down.Magnitude, 9); Assert.True(knock.Magnitude > 1); Assert.Equal("Terra", down.Data); Assert.Contains("Terra", s.History.Stats.Landed);
    }

    [Fact]
    public void ASaveChangesNothing()
    {
        var (lying, landed) = Saves.Value; Assert.Equal(landed, FlightSession.Load(TestWorld.Content, landed).Save()); Assert.Equal(lying, FlightSession.Load(TestWorld.Content, lying).Save());
        var s = FlightSession.Load(TestWorld.Content, lying); Run(s, 300); Assert.Equal(landed, s.Save());
    }

    [Fact]
    public void TimeGoesByAtAnyRate()
    {
        var s = Landed(); Vec3d place = s.Vessel.LandedBodyFixedPosition; double start = s.Clock.CurrentSeconds;
        for (int i = 0; i < 20; i++) { s.RequestedWarp = 100000; s.Tick(); }
        Assert.True(s.Clock.CurrentSeconds - start > 30000, $"{s.Clock.CurrentSeconds - start} s"); Assert.Equal(VesselMode.Landed, s.Vessel.Mode); Assert.Equal(place, s.Vessel.LandedBodyFixedPosition); Assert.Single(s.Vessel.RestsOn);
    }

    [Theory, InlineData("taken away"), InlineData("lifts off")]
    public void ItFallsWhenWhatIsBelowGoes(string how)
    {
        var s = Landed(); var below = Below(s); var heard = new List<FlightEvent>(); s.EventRaised += heard.Add;
        if (how == "taken away") Assert.True(s.RemoveCraft(below.VesselName)); else { s.Controller.SwitchToPhysics(below.Vessel); s.Controller.MoveApart(below.Vessel, null, s.Telemetry.Up * -500 + s.Telemetry.East * 200); }
        Assert.Equal(VesselMode.Physics, s.Vessel.Mode); Run(s, 1500);
        Assert.Equal(FlightSituation.Landed, s.Telemetry.Situation); Assert.Contains(heard, e => e.Kind == FlightEventKind.Touchdown && e.Subject == "Capsule");
        Assert.Empty(s.Vessel.RestsOn); Assert.InRange(s.Telemetry.AltitudeTerrain, -.05, .05);
    }

    /// <summary>A hull that changes its shape finds its place again.</summary>
    [Fact]
    public void ItSettlesAgainWhenAPartBreaks()
    {
        var s = Landed(); var order = Enumerable.Range(0, s.Active.Loadout.Parts.Count).Select(i => s.Active.Loadout.CommandParts.Contains(i) ? 1.0 : 0).ToArray(); int whole = s.Active.Loadout.Status.Count(p => !p.Broken);
        s.Crush(s.Active, 15, order, 1); Assert.True(s.Active.Loadout.Status.Count(p => !p.Broken) < whole); Assert.Equal(VesselMode.Physics, s.Vessel.Mode); Run(s, 1000); Assert.Equal(VesselMode.Landed, s.Vessel.Mode);
    }

    [Fact]
    public void ACareerCountsItAndGetsItBack()
    {
        var campaign = CampaignWorld.Rich(); var flight = campaign.BeginFlight(new(Stock("calling-card"), "Capsule", campaign.State.Crew.Keys.Take(1).ToArray())); double before = campaign.State.Statistics.GetValueOrDefault("landings");
        Fly(flight, () => campaign.Observe(flight)); Assert.NotEqual(FlightOutcome.Recovered, campaign.PreviewEnd(flight).Outcome);
        for (int i = 0; i < 300; i++) { flight.Tick(); campaign.Observe(flight); }
        Assert.NotEmpty(flight.Vessel.RestsOn); Assert.Equal(before + 1, campaign.State.Statistics.GetValueOrDefault("landings"));
        Assert.Equal(FlightOutcome.Recovered, campaign.PreviewEnd(flight).Outcome); Assert.Equal(FlightOutcome.Recovered, campaign.EndFlight(flight).Entry.Outcome); Assert.All(campaign.State.Crew.Values, c => Assert.Equal(CrewStatus.Ready, c.Status));
    }

    /// <summary>What a career puts away is swept of spent stages, but not of one that somebody lies on.</summary>
    [Fact]
    public void WhatCarriesACraftIsKeptWithIt()
    {
        string all = Saves.Value.Landed; int crafts = FlightSession.Load(TestWorld.Content, all).Crafts.Count; Assert.True(crafts > 2);
        var kept = FlightSession.Load(TestWorld.Content, Universe.Keep(all, ["Capsule"])); Assert.Equal(2, kept.Crafts.Count); Assert.Single(kept.Vessel.RestsOn); Assert.Equal(VesselMode.Landed, kept.Vessel.Mode);
        // Another flight starts next to it, or far away: neither takes the stage from under it.
        var next = Universe.Launch(new(TestWorld.Content, TestWorld.World, Stock("first-light"), LaunchKind.Orbit, "Next"), Universe.Keep(all, ["Capsule"]), 86400, [], out _);
        Run(next, 200); var capsule = next.Crafts.Single(c => c.VesselName == "Capsule"); Assert.Equal(VesselMode.Landed, capsule.Vessel.Mode); Assert.Single(capsule.Vessel.RestsOn); Assert.Equal(3, next.Crafts.Count);
    }

    private static CraftLoadout Build(params DesignPart[] parts) => Catalog.Build(new("test", "Test", parts));
    private static CraftLoadout Shielded() => Build(new("pod", "command-S"), new("shield", "shield-S", "pod"));

    /// <summary>Craft dropped on a craft, upright and tilted, in the middle and at the edge: all of them end up lying still somewhere. Landers slide off a
    /// lander; a capsule with a flat bottom stays on a flat roof, and must not rock on it from edge to edge, nor balance on one because its wheels hold it there.</summary>
    [Theory, InlineData("Luna", false), InlineData("Luna", true), InlineData("Pebble", false), InlineData("Terra", true)]
    public void WhateverFallsOnACraftComesToRest(string body, bool flat)
    {
        FlightSession Make(CraftLoadout craft) => FlightSession.Begin(TestWorld.Content, TestWorld.World, craft, new("sol", body, StartWay.Ground)).Session;
        var first = Make(flat ? Build(new DesignPart("pod", "command-L")) : FlightStartTests.Lander()); Run(first, 200); string below = first.Save(); var random = new Random(4); int on = 0;
        for (int n = 0; n < 12; n++)
        {
            var own = Make(flat ? Shielded() : FlightStartTests.Lander()); own.Controller.Rename(own.Vessel, "Second"); own.Active.VesselName = "Second"; var s = Universe.Launch(own, below, 0, [], out _); var v = s.Vessel; s.Controller.SwitchToPhysics(v);
            Vec3d up = s.Telemetry.Up, east = s.Telemetry.East, north = Vec3d.Cross(up, east); double r = 3 * random.NextDouble(), a = random.NextDouble() * 2 * Math.PI;
            s.Controller.MoveApart(v, null, up * (s.Active.Loadout.HeightMeters + (flat ? 3 : 1) + 2 * random.NextDouble()) + east * (r * Math.Cos(a)) + north * (r * Math.Sin(a)));
            QuatD turn = (QuatD.FromAxisAngle((east * Math.Cos(3 * a) + north * Math.Sin(3 * a)).Normalized(), random.NextDouble() * (n % 2 == 0 ? 1.2 : .1)) * v.Orientation).Normalized();
            s.Controller.SetAttitude(v, turn, turn.Conjugate().Rotate(v.Parent.Rotation?.AngularVelocity ?? Vec3d.Zero));
            for (int i = 0; i < 50 * 100 && v.Mode != VesselMode.Landed; i++) s.Tick();
            Assert.True(v.Mode == VesselMode.Landed, $"Drop {n} still moves at {s.Telemetry.SurfaceSpeed:G3} m/s"); if (v.RestsOn.Count > 0) on++;
        }
        output.WriteLine($"{on} of 12 on top"); if (flat) Assert.True(on > 2);
    }

    /// <summary>A capsule under its canopy, low over the open sea of Terra, with an empty tank still below it that it drops at that height.</summary>
    private static (FlightSession Flight, List<FlightEvent> Log) OverTheSea(double height)
    {
        var world = TestWorld.World with { LaunchSites = [new("sea", "At sea", "Terra", 0, 150)] };
        var s = new FlightSession(TestWorld.Content, world, Build(new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("d", "decoupler-S", "pod"), new("t", "tank-S-short", "d")), LaunchKind.Descent, "Capsule", "sea");
        Empty(s); s.Deploy("chute");
        for (int i = 0; i < 60000 && s.Telemetry.AltitudeTerrain > height; i++) s.Tick(); var log = new List<FlightEvent>(); s.EventRaised += log.Add; Assert.True(s.Stage()); return (s, log);
    }
    private static void Empty(FlightSession s) { var craft = s.Active.Loadout; craft.State = craft.State with { Tanks = [.. craft.State.Tanks.Select(x => x with { MassKg = 0 })] }; s.Controller.SetMassProperties(s.Vessel, craft.Mass()); }
    /// <summary>How deep two hulls are in each other.</summary>
    private static double Overlap(FlightSession s, FlightCraft a, FlightCraft b)
    {
        double time = s.Clock.CurrentSeconds; QuatD ta = a.Vessel.ParentRelativeAttitude(time).Orientation, tb = b.Vessel.ParentRelativeAttitude(time).Orientation; Vec3d gap = a.Vessel.ParentRelativeState(time).Position - b.Vessel.ParentRelativeState(time).Position; var hits = new List<HullContact>();
        HullShape.Meet(new(a.Loadout.Hull(a.GearDeployed), gap - ta.Rotate(a.Vessel.CenterOfMass), ta), new(b.Loadout.Hull(b.GearDeployed), -tb.Rotate(b.Vessel.CenterOfMass), tb), 0, hits); return hits.Count == 0 ? 0 : hits.Max(h => h.Depth);
    }

    /// <summary>The capsule comes down on the stage it has just dropped, which rolls about in the water. From high up it finds it still there and stays on it; from
    /// low down both are in the water before the hulls have parted, and they give way to each other. Either way it has splashed down, once, and it is over.</summary>
    [Theory, InlineData(3, 0), InlineData(60, 1)]
    public void ACapsuleAndItsStageInTheSea(double height, int below)
    {
        var (s, log) = OverTheSea(height); var stage = s.Crafts.Single(c => c.IsDebris); int down = -1, still = -1;
        for (int i = 0; i < 50 * 120 && still < 0; i++) { s.Tick(); if (down < 0 && log.Any(e => e.Kind is FlightEventKind.Collision or FlightEventKind.Splashdown && e.Subject == "Capsule")) { down = i; Assert.False(stage.Settled); } if (s.Vessel.Mode == VesselMode.Landed && s.Active.Settled && stage.Settled) still = i; }
        output.WriteLine($"down after {down * .02:N0} s, still after {still * .02:N0} s, on {s.Vessel.RestsOn.Count}, overlap {Overlap(s, s.Active, stage):N3} m, pitch {s.Telemetry.PitchDegrees:N0}"); Assert.True(still > 0, "They still move.");
        Assert.Equal(below, s.Vessel.RestsOn.Count); Assert.Equal(FlightSituation.Splashed, s.Telemetry.Situation); Assert.True(Overlap(s, s.Active, stage) < .02); Assert.Null(s.RecoveryProblem(s.Active)); Assert.Equal(HullCondition.Intact, s.Active.Condition);
        Assert.Single(log, e => e.Kind is FlightEventKind.Splashdown or FlightEventKind.Touchdown && e.Subject == "Capsule"); Assert.Contains("Terra", s.History.Stats.Landed);
        string save = s.Save(); Assert.Equal(save, FlightSession.Load(TestWorld.Content, save).Save()); var place = s.Vessel.LandedBodyFixedPosition;
        for (int i = 0; i < 20; i++) { s.RequestedWarp = 1000; s.Tick(); } Assert.Equal(1000, s.RequestedWarp); Assert.Equal(place, s.Vessel.LandedBodyFixedPosition); Assert.Equal(below, s.Vessel.RestsOn.Count);
    }

    /// <summary>In a career it is a landing like any other, and a truck, or rather a boat, gets the capsule back once it lies still.</summary>
    [Theory, InlineData(3), InlineData(60)]
    public void ACareerCountsItAtSea(double height)
    {
        var campaign = Campaign.New(TestWorld.Content, 1); campaign.State.Funds = 1e7; foreach (string id in campaign.Content.Tech.Keys) campaign.State.Tech.Add(id); double before = campaign.State.Statistics.GetValueOrDefault("landings");
        var ship = Build(new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top), new("d", "decoupler-S", "pod"), new("t", "tank-S-short", "d"), new("e", "starter-S", "t")); var s = campaign.BeginFlight(new(ship, "Capsule", campaign.State.Crew.Keys.Take(1).ToArray())); var body = s.Vessel.Parent; var log = new List<FlightEvent>(); s.EventRaised += log.Add;
        void Go(Func<bool> until, int most) { int i = 0; for (; i < most && !until(); i++) { s.Tick(); campaign.Observe(s); } output.WriteLine($"{i} ticks, {s.Telemetry.AltitudeTerrain:N0} m, {s.Telemetry.Situation} {s.Active.Condition}"); Assert.True(i < most); }
        s.Controls.Sas = SasMode.Course; s.Controls.CoursePitch = 90; s.Controls.Throttle = 1; s.Stage(); Go(() => s.Telemetry.AltitudeDatum > 1500, 20000); s.Controls.Throttle = 0; Go(() => s.Telemetry.VerticalSpeed < -5, 20000); Empty(s);
        // Out to sea, as if it had flown there.
        bool Sea() { Vec3d here = s.Vessel.PhysicsPosition; return Enumerable.Range(0, 9).All(k => { Vec3d at = here + (k == 8 ? Vec3d.Zero : s.Telemetry.East * (3000 * Math.Cos(k)) + s.Telemetry.North * (3000 * Math.Sin(k))); return StartSpots.IsWater(body, body.Rotation!.Value.ToBodyFixed(at, s.Clock.CurrentSeconds).Normalized()); }); }
        for (int i = 0; i < 100 && !Sea(); i++) { s.Controller.MoveApart(s.Vessel, null, s.Telemetry.East * 5000); s.Tick(); campaign.Observe(s); } Assert.True(Sea());
        s.Deploy("chute"); Go(() => s.Telemetry.AltitudeTerrain < height, 100000); Assert.True(s.Stage()); Go(() => s.Vessel.Mode == VesselMode.Landed && s.Active.Settled, 50 * 120); for (int i = 0; i < 10; i++) { s.Tick(); campaign.Observe(s); }
        foreach (var e in log) output.WriteLine($"{e.Kind} {e.Subject}: {e.Message}");
        Assert.Equal(FlightSituation.Splashed, s.Telemetry.Situation); Assert.Equal(before + 1, campaign.State.Statistics.GetValueOrDefault("landings")); Assert.Equal(FlightOutcome.Recovered, campaign.PreviewEnd(s).Outcome);
        Assert.Equal(FlightOutcome.Recovered, campaign.EndFlight(s).Entry.Outcome); Assert.All(campaign.State.Crew.Values, c => Assert.Equal(CrewStatus.Ready, c.Status));
    }

    /// <summary>A save in the middle of it goes on as the flight does.</summary>
    [Fact]
    public void ASaveWhileTheyRollChangesNothing()
    {
        var (s, _) = OverTheSea(3); Run(s, 250); Assert.Contains(s.Crafts, c => c.Afloat && !c.Settled); string save = s.Save(); var again = FlightSession.Load(TestWorld.Content, save); Assert.Equal(save, again.Save()); Run(s, 1500); Run(again, 1500); Assert.Equal(s.Save(), again.Save());
    }

    /// <summary>An impact nearby shoves a capsule over what it lies on. It has no feet there that it could rock on, and has to come to rest anew.</summary>
    [Fact]
    public void ABlastShovesIt()
    {
        var s = Landed(); var log = new List<FlightEvent>(); s.EventRaised += log.Add; double time = s.Clock.CurrentSeconds; var body = s.Vessel.Parent; Vec3d here = body.Rotation!.Value.ToBodyFixed(s.Vessel.ParentRelativeState(time).Position, time).Normalized(), east = Vec3d.Cross(Vec3d.UnitY, here).Normalized(); double angle = 8600 / body.Radius;
        s.Bodies.AddCrater(body, new Crater(here * Math.Cos(angle) + east * Math.Sin(angle), 800, 160, 40)); for (int i = 0; i < 50 * 90 && log.Count == 0; i++) s.Tick();
        Assert.Contains("pushing us over", Assert.Single(log).Message); Assert.Equal(VesselMode.Physics, s.Vessel.Mode); Run(s, 50 * 60); foreach (var e in log) output.WriteLine($"{e.Kind} {e.Subject}: {e.Message}"); Assert.DoesNotContain(log, e => e.Kind == FlightEventKind.TippedOver); Assert.Equal((VesselMode.Landed, true), (s.Vessel.Mode, s.Active.Settled)); Assert.NotEqual(HullCondition.Destroyed, s.Active.Condition);
    }
}
