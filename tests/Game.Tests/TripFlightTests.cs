using System;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Whole trips flown from the pad on stock craft by nothing but the trip panel's own suggestions.</summary>
public sealed class TripFlightTests(ITestOutputHelper output)
{
    private static Autopilot Launch(string craft, out FlightSession flight)
    {
        var world = TestWorld.Content.Get<WorldDefinition>("systems", "sol"); var build = new CampaignContent(TestWorld.Content).Parts.Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", craft));
        return new(flight = new(TestWorld.Content, world, build, LaunchKind.Pad));
    }
    private string Told(Autopilot pilot) { string log = string.Join("\n   ", pilot.Journal); output.WriteLine("   " + log); pilot.Journal.Clear(); return log; }

    [Fact]
    public void ToRustByThePanelAlone()
    {
        var pilot = Launch("sandpiper", out var flight); using var desk = new TripDesk(); Assert.True(pilot.Ascend(97000)); double start = flight.Telemetry.TotalDeltaV;
        Assert.True(pilot.Travel(desk, "Rust"), Told(pilot)); Told(pilot); var rust = flight.System["Rust"]; var orbit = flight.Telemetry.Orbit!;
        Assert.Equal("Rust", flight.Telemetry.BodyName); Assert.InRange(orbit.Eccentricity, 0, .2); Assert.InRange(orbit.PeriapsisAltitude, rust.Atmosphere!.Value.TopAltitude, 2 * TransferPlanner.PassingAltitude(rust));
        output.WriteLine($"spent {start - flight.Telemetry.TotalDeltaV:0} m/s"); Assert.InRange(start - flight.Telemetry.TotalDeltaV, 1500, 2150);
    }

    [Fact]
    public void ToLunaAndHomeIntoTheAir()
    {
        var pilot = Launch("first-light", out var flight); using var desk = new TripDesk(); Assert.True(pilot.Ascend(97000));
        Assert.True(pilot.Travel(desk, "Luna"), Told(pilot)); Assert.Equal("Luna", flight.Telemetry.BodyName); Told(pilot);
        Assert.True(pilot.Travel(desk, "Terra", TripArrival.Air), Told(pilot)); Told(pilot); Assert.InRange(flight.Telemetry.Orbit!.PeriapsisAltitude, 25000, 33000);
    }

    [Theory, InlineData("Dray", 5700), InlineData("Forge", 7000), InlineData("Pebble", 5700)]
    public void ToAMoonOfAnotherWorldAndHomeAgain(string moon, double deltaV)
    {
        // The long way round the family: across, down to the moon, up again, across and into orbit at home.
        var flight = TripPlannerTests.Orbiting(); var pilot = new Autopilot(flight); using var desk = new TripDesk();
        while (flight.Telemetry.TotalDeltaV > deltaV) { flight.Stage(); flight.Tick(); } // what an ascent would have left it with
        double start = flight.Telemetry.TotalDeltaV; desk.Go(moon); desk.Finish(flight); var (_, _, both) = TripAdvice.Needs(desk.Plan!, desk.Plan!.Options[0]);
        Assert.True(pilot.Travel(desk, moon), Told(pilot)); Told(pilot); Assert.Equal(moon, flight.Telemetry.BodyName);
        Assert.True(pilot.Travel(desk, "Terra", TripArrival.Air), Told(pilot)); Told(pilot);
        Assert.Equal("Terra", flight.Telemetry.BodyName); Assert.InRange(flight.Telemetry.Orbit!.PeriapsisAltitude, 25000, 33000);
        output.WriteLine($"spent {start - flight.Telemetry.TotalDeltaV:0} m/s, foretold {both:0}"); Assert.InRange(start - flight.Telemetry.TotalDeltaV, both * .85, both * 1.15);
    }
}
