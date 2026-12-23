using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;

namespace Game.Tests;

/// <summary>What is shown of two worlds that have met follows from the record and the clock alone.</summary>
public sealed class MeetingsTests
{
    [Fact]
    public void ALookThatIsNotReadyLeavesTheOneBeforeItUpAndNobodyWaits()
    {
        var steps = new Steps(); var asked = new List<int>(); int done = -1; bool Ready(int i) { if (!asked.Contains(i)) asked.Add(i); return i <= done; }
        // The first has to be made on the spot. While it is up, the one after it is begun.
        Assert.Equal(3, steps.At(3, 10, Ready)); Assert.Equal([4], asked); Assert.Equal(3, steps.At(4, 10, Ready)); done = 4; Assert.Equal(4, steps.At(4, 10, Ready)); Assert.Equal([4, 5], asked);
        // Under warp many are passed over, and only the last of them is made.
        Assert.Equal(4, steps.At(8, 10, Ready)); done = 5; Assert.Equal(4, steps.At(9, 10, Ready)); Assert.Equal([4, 5, 9], asked); done = 10; Assert.Equal(9, steps.At(9, 10, Ready)); Assert.Equal(10, steps.At(10, 10, Ready)); Assert.Equal(10, steps.At(10, 10, Ready));
    }

    [Fact]
    public void TheAirOfAMoltenWorldThickensAndClearsWithoutAStep()
    {
        var (session, met) = LunaDown(); var terra = met.Larger; double contact = met.Contact; Assert.True(terra.Melts); Assert.True(met.Smaller.Gone); Assert.Empty(met.Smaller.Looks);
        // In the end it is new ground under old air: no sea, no clouds, nothing that grows, and no light in any window.
        var last = terra.Looks[^1]; Assert.Null(last.Ocean); Assert.Null(last.Clouds); Assert.Null(last.Climate); Assert.Equal(0, last.CityLights); Assert.NotNull(last.Atmosphere);
        for (int i = 1; i < terra.Looks.Length; i++)
        {
            var (a, b) = (terra.Looks[i - 1].Atmosphere!, terra.Looks[i].Atmosphere!); Assert.InRange(b.Mie / a.Mie, .8, 1.25); for (int k = 0; k < 3; k++) Assert.InRange(b.Rayleigh[k] / a.Rayleigh[k], .7, 1.4);
        }
        Assert.Same(terra.Looks[0], met.LookOf(terra, 0, _ => true)); Assert.Same(last, met.LookOf(terra, 100 * 86400.0, _ => true)); Assert.Equal(contact, Meetings.Of(FlightSession.Load(session.Content, session.Save()))[0].Contact);
    }

    /// <summary>The front needs five minutes to the other side. Whatever was built there stands until then.</summary>
    [Fact]
    public void WhatStandsOnAWorldGoesWhenTheFrontComesBy()
    {
        var (session, met) = LunaDown(); var terra = session.System["Terra"]; Vec3d site = met.Larger.Turn.Conjugate().Rotate(met.Larger.Site); double round = Math.PI * met.Larger.Radius / MoltenGround.Front;
        Assert.True(Meetings.Stands(session, terra, -site, met.Contact + round * .9, out _)); Assert.False(Meetings.Stands(session, terra, -site, met.Contact + round * 1.1, out _)); Assert.False(Meetings.Stands(session, terra, site, met.Contact + 1, out _));
        Assert.True(Meetings.Stands(session, session.System["Rust"], site, met.Contact + 1e6, out _));
    }

    /// <summary>If neither is left there is still a place where it happened, and the pieces come out of it.</summary>
    [Fact]
    public void TwoWorldsThatDestroyEachOtherLeaveAPlaceToLookAt()
    {
        var f = FlightSession.Begin(TestWorld.Content, TestWorld.World, FlightStartTests.Lander(), new FlightStart("sol", "Terra", StartWay.Orbit) { Altitude = 2e6 }).Session;
        f.Bodies.AddEvents(EventScenario.LoadFromJson("""{"events":[{"id":"fast","trigger":{"type":"atTime","seconds":""" + (f.Clock.CurrentSeconds + 1).ToString("R") + """},"effects":[{"type":"promoteNBody","bodies":["Rust","Pebble","Dray"],"aim":{"body":"Pebble","at":"Dray","afterSeconds":600,"impactParameter":0.2}}]}]}""", f.System));
        Vec3d dray = default, was = default; double at = 0; for (int i = 0; i < 200000 && f.Bodies.Collisions.Count == 0; i++) { at = f.Clock.CurrentSeconds; if (f.ComingCollision is { } next) { dray = next.Larger.AbsolutePosition(at); was = next.Larger.AbsoluteState(at).Velocity; } f.RequestedWarp = f.ComingCollision is { } c && c.TimeSeconds - at < 40 ? 1 : 100; f.Tick(); }
        var met = Assert.Single(Meetings.Of(f)); Assert.True(met.Collision.LargerIsGone); Assert.NotNull(met.Of("Dray")!.Before); Vec3d middle = met.Middle(met.Contact)!.Value;
        Assert.InRange((middle - dray - was * (met.Contact - at)).Length, 0, met.Film.Radius); foreach (int block in new[] { 0, 100, 700 }) Assert.InRange((met.Around(met.Contact) + met.Way(block, Vec3d.UnitX, met.Contact) - middle).Length, met.Film.Radius, 3 * (met.Film.Radius + 2 * met.Film.FarRadius));
        Assert.Equal(middle, Meetings.Of(FlightSession.Load(f.Content, f.Save()))[0].Middle(met.Contact)!.Value);
    }

    private static (FlightSession Session, Meeting Met) LunaDown()
    {
        var (session, log) = WorldsMeetTests.Soon(StartWay.Orbit, 2e6); WorldsMeetTests.Wait(session, log);
        return (session, Assert.Single(Meetings.Of(session)));
    }
}
