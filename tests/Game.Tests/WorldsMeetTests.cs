using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The shipped collisions of worlds, seen from a craft: the warning, the moment, and what becomes of whoever was there.</summary>
public sealed class WorldsMeetTests(ITestOutputHelper output)
{
    private static (FlightSession Flight, List<FlightEvent> Log) Sit(string events, string world, StartWay way, double? altitude = null)
    {
        var f = FlightSession.Begin(TestWorld.Content, TestWorld.World, way == StartWay.Pad ? TestWorld.Launcher() : FlightStartTests.Lander(), new FlightStart("sol", world, way) { Altitude = altitude }, events: [events]).Session;
        var log = new List<FlightEvent>(); f.EventRaised += log.Add; return (f, log);
    }
    /// <summary>The same fall, but within the hour: half a day of worlds pulling at a craft is a long time for a test.</summary>
    internal static (FlightSession Flight, List<FlightEvent> Log) Soon(StartWay way, double altitude)
    {
        var f = FlightSession.Begin(TestWorld.Content, TestWorld.World, FlightStartTests.Lander(), new FlightStart("sol", "Terra", way) { Altitude = altitude }).Session; var log = new List<FlightEvent>(); f.EventRaised += log.Add;
        SendLuna(f); return (f, log);
    }
    /// <summary>Luna is on her way, and will be there in fifty minutes.</summary>
    internal static void SendLuna(FlightSession f)
    {
        f.Bodies.AddEvents(EventScenario.LoadFromJson("""{"events":[{"id":"soon","trigger":{"type":"atTime","seconds":""" + (f.Clock.CurrentSeconds + 1).ToString("R") + """},"effects":[{"type":"promoteNBody","bodies":["Terra","Luna"],"aim":{"body":"Luna","at":"Terra","afterSeconds":3000,"impactParameter":0.6}}]}]}""", f.System));
    }
    /// <summary>Holds the warp key down until two worlds have met, and says how fast the clock ran at most.</summary>
    internal static long Wait(FlightSession f, List<FlightEvent> log, int patience = 60000)
    {
        long fastest = 0; for (int i = 0; i < patience && f.Bodies.Collisions.Count == 0; i++) { if (!log.Any(e => e.Kind == FlightEventKind.WorldsClosing)) f.RequestedWarp = 100000; fastest = Math.Max(fastest, f.Tick()); }
        Assert.NotEmpty(f.Bodies.Collisions); return fastest;
    }
    private void Print(FlightSession f, List<FlightEvent> log)
    { output.WriteLine($"{f.Clock.CurrentSeconds:N0} s, {f.Telemetry.Condition}, round {f.Vessel.Parent.Name}, {f.Telemetry.AltitudeDatum / 1000:N0} km, hottest {f.Active.Loadout.Status.Max(s => s.TemperatureK):N0} K"); foreach (var e in log.Where(e => e.Kind != FlightEventKind.WarpLimited).TakeLast(14)) output.WriteLine($"  {e.TimeSeconds:N1} {e.Kind}: {e.Message}"); }

    [Fact]
    public void WhoStandsOnTerraWhenLunaComesDownIsWarnedAndThenThereIsNoGroundLeft()
    {
        var (f, log) = Sit("luna-falls", "Terra", StartWay.Pad); long fastest = Wait(f, log); var hit = Assert.Single(f.Bodies.Collisions); double struck = hit.Tick * FlightSession.TickSeconds;
        Assert.InRange(fastest, 50, 1000000); Assert.Equal(hit.Tick, f.Clock.TickCount); Assert.Equal(1, f.RequestedWarp); Assert.InRange(struck, 96150, 96260);
        var alarm = Assert.Single(log, e => e.Kind == FlightEventKind.WorldsClosing); Assert.InRange(struck - alarm.TimeSeconds, 85, FlightSession.Alarm + 1);
        var told = Assert.Single(log, e => e.Kind == FlightEventKind.WorldsCollided); Assert.Contains("Terra melts", told.Message); Assert.DoesNotContain(f.System.Bodies, b => b.Name == "Luna");
        for (int i = 0; i < 50 * 400 && f.Telemetry.Condition != HullCondition.Destroyed; i++) f.Tick(); Print(f, log); Assert.Equal(HullCondition.Destroyed, f.Telemetry.Condition);
        Assert.InRange(f.Clock.CurrentSeconds - struck, 0, Math.PI * 604000 / MoltenGround.Front + 1); output.WriteLine(FlightSummary.Of(f).Cause + " " + FlightSummary.Of(f).Advice); Assert.Contains("from where it came down", FlightSummary.Of(f).Cause);
        // The day is shorter now, but the calendar on the wall is the one people have always used, also after loading.
        Assert.Equal(Calendar.For(f.World.Build(), f.World), Calendar.For(f.System, f.World)); Assert.True(f.System["Terra"].Rotation!.Value.SiderealPeriodSeconds < 15000);
        // No name on the map is true any more, and the ground is new to science.
        var terra = f.System["Terra"]; Assert.Empty(Place.On(f.Content, terra)); Assert.Equal("New Ground", Biomes.At(f.Content, terra, 0, 0).Name);
    }

    /// <summary>A new spin turns the ground under a craft from then on. It does not put either somewhere else in that moment.</summary>
    [Fact]
    public void NothingJumpsWhenTheGroundStartsToTurnAnotherWay()
    {
        var (f, log) = Sit("luna-falls", "Terra", StartWay.Pad); Vec3d place = default, ahead = default; double tilt = 0;
        for (int i = 0; i < 60000 && f.Bodies.Collisions.Count == 0; i++)
        {
            double t = f.Clock.CurrentSeconds; place = f.Vessel.AbsolutePosition(t) - f.Vessel.Parent.AbsolutePosition(t); ahead = f.Vessel.ParentRelativeAttitude(t).Orientation.Rotate(Vec3d.UnitX); tilt = f.Vessel.Parent.Rotation!.Value.SpinAxis.Z;
            if (!log.Any(e => e.Kind == FlightEventKind.WorldsClosing)) f.RequestedWarp = 100000; f.Tick();
        }
        double now = f.Clock.CurrentSeconds; Assert.True(Math.Abs(f.Vessel.Parent.Rotation!.Value.SpinAxis.Z - tilt) > .005); 
        // It stands on the new ground, which is higher up, but over the same spot.
        Vec3d stands = f.Vessel.AbsolutePosition(now) - f.Vessel.Parent.AbsolutePosition(now); Assert.InRange((stands.Normalized() - place.Normalized()).Length * place.Length, 0, 20); Assert.InRange(stands.Length - place.Length, 0, 10000);
        Assert.InRange((f.Vessel.ParentRelativeAttitude(now).Orientation.Rotate(Vec3d.UnitX) - ahead).Length, 0, 1e-4);
    }

    [Fact]
    public void WhoStandsOnLunaGoesDownWithHer()
    {
        var (f, log) = Sit("luna-falls", "Luna", StartWay.Ground); Wait(f, log); Print(f, log); Assert.Equal(HullCondition.Destroyed, f.Telemetry.Condition); Assert.StartsWith("Luna broke up under", FlightSummary.Of(f).Cause);
    }

    [Theory] [InlineData(6000000, true)] [InlineData(150000, false)]
    public void HighUpIsAGoodSeatAndLowDownIsNot(double altitude, bool lives)
    {
        var (f, log) = Soon(StartWay.Orbit, altitude); Wait(f, log); for (double end = f.Clock.CurrentSeconds + 600; f.Clock.CurrentSeconds < end;) { f.RequestedWarp = 4; f.Tick(); } Print(f, log);
        Assert.Equal(lives, f.Telemetry.Condition == HullCondition.Intact); if (!lives) { Assert.Contains("molten ground", FlightSummary.Of(f).Cause); return; }
        // Afterwards the clock runs as it always did, and there is a ring.
        for (int i = 0; i < 4000 && f.Clock.CurrentSeconds < 200000; i++) { f.RequestedWarp = 100000; f.Tick(); }
        Print(f, log); Assert.InRange(f.Clock.CurrentSeconds, 200000, 1e9); Assert.Contains(f.Bodies.DebrisFields, d => d.Parent.Name == "Terra"); Assert.Equal(f.Save(), FlightSession.Load(f.Content, f.Save()).Save());
    }

    [Fact]
    public void RustGetsOverPebble()
    {
        var (f, log) = Sit("pebble-falls", "Rust", StartWay.Orbit, 900000); Wait(f, log); for (int i = 0; i < 50 * 300; i++) f.Tick(); Print(f, log);
        Assert.Equal(HullCondition.Intact, f.Telemetry.Condition); Assert.Contains("basin", Assert.Single(log, e => e.Kind == FlightEventKind.WorldsCollided).Message); Assert.False(f.System["Rust"].Remade);
    }

    [Fact]
    public void TwoSmallMoonsMeetInSightOfACraftRoundRust()
    {
        var (f, log) = Sit("moons-meet", "Rust", StartWay.Orbit, 900000); Wait(f, log); for (int i = 0; i < 50 * 60; i++) f.Tick(); Print(f, log); var c = f.Bodies.Collisions[0];
        Assert.Equal(("Dray", "Pebble"), (c.Larger, c.Smaller)); Assert.Contains("the pieces go round Rust", log.Single(e => e.Kind == FlightEventKind.WorldsCollided).Message); Assert.Equal(HullCondition.Intact, f.Telemetry.Condition);
    }

    /// <summary>Luna comes at dusk and Pebble in the late light, whatever hour the flight began at. Only who begins after the date has to take it as it comes.</summary>
    [Theory] [InlineData("luna-falls", 75600)] [InlineData("pebble-falls", 27200)]
    public void WhatIsComposedForOneEveningKeepsItsDate(string id, double date)
    {
        var set = ContentDatabase.LoadDefault().Get<WorldEventSet>("events", id); var home = StartPlan.Home(ContentDatabase.LoadDefault()).Build()["Terra"];
        Assert.Equal((0, 0, date - 100, 3 * date), (set.StartFor(home, 0), set.StartFor(home, date * .5), set.StartFor(home, date - 100), set.StartFor(home, 3 * date)));
    }

    /// <summary>The moons stand elsewhere at every start. What the start screen promises has to come true from all of them.</summary>
    [Theory] [InlineData("Rust", StartWay.Ground)] [InlineData("Dray", StartWay.Ground)] [InlineData("Luna", StartWay.Ground)]
    public void OneMoonIsGoneAndTheOtherGlowsWhereverTheFlightBegins(string world, StartWay way)
    {
        var (f, log) = Sit("moons-meet", world, way); double start = f.Clock.CurrentSeconds; Wait(f, log); var c = f.Bodies.Collisions[0]; Print(f, log); output.WriteLine($"{f.Clock.CurrentSeconds - start:N0} s after the start, {c.Kind}, {new Vec3d(c.Motion[0], c.Motion[1], c.Motion[2]).Length:N0} m/s, lost {c.LostKg:E2} kg");
        Assert.Equal(("Dray", "Pebble", true, true), (c.Larger, c.Smaller, c.SmallerIsGone, c.NewGround)); Assert.InRange(f.Clock.CurrentSeconds - start, 10500, 11300); Assert.True(c.LostKg > 1e17);
        var dray = f.System["Dray"]; Assert.True(dray.Remade); Assert.InRange(dray.Orbit!.Value.PeriapsisRadius, 5e6, 7e6); Assert.Contains(f.Bodies.DebrisFields, d => d.Parent.Name == "Rust" && d.Particles.Count > 300);
    }

    [Fact]
    public void ASaveInTheMiddleMakesNoDifference()
    {
        var (one, _) = Soon(StartWay.Orbit, 6000000); double end = one.Clock.CurrentSeconds + 3200; var two = one; string start = one.Save(); one = FlightSession.Load(one.Content, start); two = FlightSession.Load(one.Content, start);
        for (int i = 0; i < 30000 && one.Clock.CurrentSeconds < end; i++) { one.RequestedWarp = 100; one.Tick(); two.RequestedWarp = 100; two.Tick(); if (i % 400 == 0 || one.Bodies.Collisions.Count > 0 && i % 60 == 0) two = FlightSession.Load(two.Content, two.Save()); }
        Assert.Single(one.Bodies.Collisions); Assert.Equal(one.Save(), two.Save());
    }
}
