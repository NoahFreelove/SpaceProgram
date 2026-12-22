using System;
using Game.Client.Visuals;
using Xunit;

namespace Game.Tests;

public sealed class ImpactFlashTests
{
    private const double Energy = 3.96e16;   // the strike of the first act

    [Fact]
    public void AnExplosionInAirFlashesDipsAndSwells()
    {
        double peak = EventPhysics.BrightestAt(Energy), first = EventPhysics.ThermalPulse(Energy, .01), dip = double.MaxValue;
        for (double t = .01; t < peak; t += .01) dip = Math.Min(dip, EventPhysics.ThermalPulse(Energy, t));
        Assert.True(first > 2 && dip < .5); Assert.Equal(1, EventPhysics.ThermalPulse(Energy, peak), 3);
        Assert.Equal(0, EventPhysics.ThermalPulse(Energy, -1)); Assert.True(EventPhysics.ThermalPulse(Energy, peak * 20) < .01);
    }

    [Fact]
    public void LargerExplosionsBurnLonger()
    {
        for (double e = 1e13; e < 1e21; e *= 10) Assert.True(EventPhysics.BrightestAt(e * 10) >= EventPhysics.BrightestAt(e));
    }

    [Fact]
    public void DustIsRaisedByTheFrontAndSettles()
    {
        Assert.Equal(0, WorldEventVisuals.DustRaised(500)); Assert.True(WorldEventVisuals.DustRaised(11540) > .9);
        Assert.Equal(0, WorldEventVisuals.Puff(-.1).Alpha); Assert.Equal(0, WorldEventVisuals.Puff(50).Alpha); double before = 0;
        for (double t = 0; t < 50; t += .5) { var (carried, _, alpha) = WorldEventVisuals.Puff(t); Assert.True(carried >= before); Assert.InRange(alpha, 0, 1); before = carried; }
    }
}
