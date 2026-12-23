using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Xunit;

namespace Game.Tests;

/// <summary>Craft left circling very low over a world without air: they meet nothing, so they hold nobody's time.</summary>
public sealed class LowOrbitTests
{
    private const double Day = 21600;

    /// <summary>Two craft round Luna, 9 km up where 12 km is the physics altitude: the one being flown half a turn behind the other.</summary>
    private static FlightSession Pair(double lowest = 9000)
    {
        var world = TestWorld.World with { LaunchSites = [.. TestWorld.World.LaunchSites, new LaunchSite("sea", "Sea", "Luna", 5, 20)] };
        FlightSession Up(CraftLoadout craft, string name) { var f = new FlightSession(TestWorld.Content, world, craft, LaunchKind.Orbit, name, "sea"); Assert.True(f.Stage()); return f; }
        var s = Universe.Launch(Up(DockedCraftTests.Ship(), "Ship"), Up(DockedCraftTests.Store(), "Store").Save(), 0, [], out _); double time = s.Clock.CurrentSeconds;
        foreach (var craft in s.Crafts)
        {
            var luna = craft.Vessel.Parent; Assert.Equal("Luna", luna.Name); if (craft.Vessel.Mode != VesselMode.Rails) s.Controller.SwitchToRails(craft.Vessel);
            bool own = craft == s.Active; double low = luna.Radius + (own ? 9000 : lowest), high = luna.Radius + 9000, a = (low + high) / 2;
            s.Controller.SetRailsOrbit(craft.Vessel, new(a, (high - low) / (high + low), 0, 0, 0, own ? 0 : Math.PI, time, luna.GravitationalParameter));
        }
        return s;
    }

    [Fact]
    public void ACraftParkedLowOverLunaHoldsNobodysTime()
    {
        var s = Pair(); var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; double start = s.Clock.CurrentSeconds; var other = s.Crafts.Single(c => c != s.Active).Vessel;
        Assert.Null(s.WarpLimit.Reason); s.RequestedWarp = 1_000_000; for (int i = 0; i < 3000; i++) s.Tick();
        Assert.True(s.Clock.CurrentSeconds - start > 900 * Day, $"{(s.Clock.CurrentSeconds - start) / Day:0.0} days"); Assert.DoesNotContain(heard, e => e.Kind == FlightEventKind.WarpLimited);
        Assert.Equal(9000, s.Telemetry.Orbit!.PeriapsisAltitude, 1.0); Assert.Equal(VesselMode.Rails, other.Mode);
        string save = s.Save(); Assert.Equal(save, FlightSession.Load(TestWorld.Content, save).Save());
    }

    /// <summary>One that will hit the ground is still integrated all the way down, and says why it is slow.</summary>
    [Fact]
    public void ACraftOnItsWayIntoTheGroundStillIs()
    {
        var s = Pair(-4000); var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; var other = s.Crafts.Single(c => c != s.Active);
        for (int i = 0; i < 3000 && s.Crafts.Contains(other) && other.Condition != HullCondition.Destroyed; i++) { s.RequestedWarp = 1000; s.Tick(); }
        Assert.Contains(heard, e => e.Kind == FlightEventKind.WarpLimited && e.Message.Contains("flying low")); Assert.Contains(heard, e => e.Kind == FlightEventKind.Destroyed && e.Subject == other.VesselName);
    }

    /// <summary>A wreck on the same way down is nobody's flight any more. It is written off like any other debris when the player wants to get on.</summary>
    [Fact]
    public void AWreckOnItsWayIntoTheGroundHoldsNobodysTime()
    {
        var s = Pair(-4000); var other = s.Crafts.Single(c => c != s.Active); s.RequestedWarp = 1000; s.Tick(); Assert.Equal(VesselMode.Physics, other.Vessel.Mode); Assert.Equal(100, s.AppliedWarp);
        s.Crush(other, 300, new double[other.Loadout.Parts.Count], 1); Assert.Equal(HullCondition.Destroyed, other.Condition);
        var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; s.RequestedWarp = 1000; s.Tick();
        Assert.DoesNotContain(heard, e => e.Kind == FlightEventKind.WarpLimited); Assert.Equal(1000, s.AppliedWarp); Assert.DoesNotContain(other, s.Crafts);
    }

    /// <summary>The planner knows that such an orbit is one.</summary>
    [Fact]
    public void ThePlannerTakesALowOrbitForAnOrbit()
    {
        var s = Pair(); Assert.True(TripStart.Of(s)!.Steady); s = Pair(-4000); Assert.True(s.SwitchTo(s.Crafts.Single(c => c != s.Active).VesselName)); Assert.False(TripStart.Of(s)!.Steady);
    }
}
