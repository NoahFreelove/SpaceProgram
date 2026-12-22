using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Client;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;

namespace Game.Tests;

/// <summary>What the docking instrument tells the pilot, and what the keys around it do.</summary>
public class DockingInterfaceTests
{
    private static DockingReadout Port(double ahead, double right = 0, double up = 0, double closing = 0, double tilt = 0, double driftRight = 0,
        bool held = false) =>
        new("door", "Pantry", "door", ahead, right, up, tilt, 0, 0, closing, driftRight, 0, .3, .6, held);
    private static DockingAdvice Advise(DockingReadout d, bool thrusters = true, double gas = 50) =>
        FlightHud.Advise(d, thrusters, gas, false, a => a.ToString());

    [Fact]
    public void TheFirstThingInTheWayIsTheOneMentioned()
    {
        Assert.Contains("Hands off", Advise(Port(.1, held: true)).Text); Assert.Contains("no thruster gas", Advise(Port(20), gas: 0).Text);
        Assert.Contains("ToggleRcs", Advise(Port(20), thrusters: false).Text); Assert.Contains("Turn to face", Advise(Port(20, 3, tilt: .5)).Text);
        Assert.Contains("Too fast", Advise(Port(5, 3, closing: 4, tilt: .5)).Text); Assert.Contains("back off", Advise(Port(1, 2)).Text);
        Assert.Contains("3.0 m right", Advise(Port(20, 3)).Text); Assert.Contains("2.0 m down", Advise(Port(20, 0, -2)).Text);
        Assert.Contains("TranslateForward", Advise(Port(20)).Text); Assert.Contains("coming in", Advise(Port(5, closing: .3)).Text);
    }

    [Theory, InlineData(1), InlineData(-1)]
    public void ThePushIsTowardsThePort(int side)
    {
        Assert.Equal(side, Advise(Port(20, 3 * side)).Push.X); Assert.Equal(-1, Advise(Port(20, closing: 9)).Push.Y); Assert.Equal(1, Advise(Port(20)).Push.Y);
        // Fast enough sideways already: let it drift instead of pushing on.
        Assert.Equal(0, Advise(Port(20, 3 * side, driftRight: .5 * side)).Push.X);
        // On the line but still sliding: take the slide off.
        Assert.Equal(-side, Advise(Port(5, closing: .3, driftRight: .2 * side)).Push.X);
    }

    [Fact]
    public void TheAdvisedSpeedLeavesTimeToStopAndIsCaughtAtTheEnd()
    {
        double last = double.PositiveInfinity;
        for (double ahead = 300; ahead >= 0; ahead -= .5)
        { double safe = FlightHud.SafeClosing(Port(ahead)); Assert.True(safe <= last && safe <= 3, $"{safe} at {ahead}"); last = safe; }
        Assert.True(last < .6, "faster than the ports take");
    }

    [Fact]
    public void KeysPickTheNextCraftAndTheNextPort()
    {
        var s = DockingFlightTests.Meet(); s.Target = null; Assert.True(s.NextTarget()); Assert.Equal(s.Crafts.First(c => c != s.Active).VesselName, s.Target);
        Assert.True(s.NextTarget()); Assert.NotNull(s.TargetCraft); Assert.NotNull(FlightHud.Close(Fresh(s)));
        static FlightTelemetry Fresh(FlightSession s) { s.Tick(); return s.Telemetry; }
        var keys = KeyMap.Actions.Where(a => !a.Hangar).Select(a => a.Default).ToList(); Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void AMeetingIsPricedWithoutTheReserveForSteeringBetweenWorlds()
    {
        var option = new TripOption(0, 1000, 31, 30, 0);
        TripPlan Plan(MeetingState? meeting) => new() { From = "Terra", To = "Pantry", Step = TripStep.Leave, Options = [option], Meeting = meeting };
        Assert.Equal(61, TripAdvice.Needs(Plan(new("Terra", 1e5, 90, 0, null, 50, null)), option).OneWay, 9);
        Assert.Equal(61 + TripPlanner.Reserve, TripAdvice.Needs(Plan(null), option).OneWay, 9);
    }
}
