using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Client.Ui;
using Game.Client.Screens.Centre;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>What the screens say, against what is true.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class ScreenWordsTests(ITestOutputHelper output)
{
    /// <summary>Everything the instruments say about a flight once they have settled.</summary>
    private IReadOnlyList<string> Read(ScreenProbe probe, FlightSession flight)
    { using var screen = new FlightScreen(probe.Services, flight); probe.Frame(screen, 40); output.WriteLine(string.Join(" | ", probe.Said)); return probe.Said; }

    [Fact]
    public void AnEngineShutDownByHandIsNotABurnedOutOne()
    {
        using var probe = new ScreenProbe(); var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Controls.Throttle = 1; flight.Tick(); var engine = flight.Active.Engines.Single().Part.Id; Assert.True(flight.SetThrustLimit(engine, 0));
        flight.Plan.Add(new(flight.Clock.TickCount + 60000, new Vec3d(5000, 0, 0))); for (int i = 0; i < 50; i++) flight.Tick(); Assert.True(flight.Telemetry.StageFuelKg > 15000);
        var said = Read(probe, flight); Assert.Contains("Shut down", said); Assert.Contains("Engine shut down", said); foreach (string wrong in new[] { "Burned out", "Flameout", "No fuel" }) Assert.DoesNotContain(wrong, said);
        Assert.False(flight.StageSpent); Assert.True(flight.SetThrustLimit(engine, 1)); flight.Tick(); Assert.DoesNotContain("Shut down", Read(probe, flight));
    }

    [Fact]
    public void ABurnThatNeedsMoreFuelThanThereIsSaysSo()
    {
        using var probe = new ScreenProbe(); var flight = TestWorld.Flight(LaunchKind.Orbit); flight.Plan.Add(new(flight.Clock.TickCount + 60000, new Vec3d(9000, 0, 0))); flight.Tick();
        var said = Read(probe, flight); Assert.Contains("Not enough fuel", said); Assert.DoesNotContain("No fuel", said);
    }

    [Fact]
    public void SpeedIsNamedAfterWhatItIsMeasuredAgainst()
    {
        using var probe = new ScreenProbe(); var flight = DockingFlightTests.Meet("top", 40, 0); flight.Controls.Frame = SpeedFrame.Target; Assert.Contains("RELATIVE SPEED", Read(probe, flight));
        flight.Target = null; flight.Tick(); var said = Read(probe, flight); Assert.Contains("ORBITAL SPEED", said); Assert.DoesNotContain("RELATIVE SPEED", said);
    }

    /// <summary>Two craft that lie still beside each other neither close at minus nothing nor stand at a height of minus nothing.</summary>
    [Fact]
    public void NothingHasNoSign()
    {
        using var probe = new ScreenProbe(); var flight = DockingFlightTests.Meet("top", 40, 0); flight.Tick(); Assert.True(flight.Telemetry.Docking!.Closing is < 0 and > -.001);
        Assert.Contains("0.00 m/s", Read(probe, flight)); foreach (string said in probe.Said) Assert.DoesNotMatch(@"[-−]0(\.0+)?( |°|$)", said);
        Assert.Equal("0.0", Format.Fixed(-.03, 1)); Assert.Equal("−0.1", Format.Fixed(-.06, 1)); Assert.Equal("0.0°", Format.Degrees(-1e-5)); Assert.Equal("0.0 m", Format.Distance(-.02)); Assert.Equal("−3.0 m", Format.Distance(-3));
    }

    /// <summary>The instruments and the goals beside them write one number one way.</summary>
    [Fact]
    public void AGoalWritesNumbersAsTheInstrumentsDo()
    {
        Assert.Equal("−598.4 km", Game.Core.Campaigns.Units.Distance(-598_400)); Assert.Equal("0 m", Game.Core.Campaigns.Units.Distance(-.3)); Assert.Equal("−12.5 m/s", Game.Core.Campaigns.Units.Speed(-12.5));
        Assert.Equal("−20", Game.Core.Campaigns.Units.Count(-20)); Assert.Equal("0", Game.Core.Campaigns.Units.Count(-.001)); Assert.Equal("1,234 m", Game.Core.Campaigns.Units.Distance(1234));
    }

    [Theory, InlineData(900, "Approaching Luna"), InlineData(-900, "Leaving Luna")]
    public void ACraftOnItsWayInIsNotLeaving(double down, string expected)
    {
        var flight = CockpitTests.AboveLuna(900000, down, 300); Assert.Equal(expected, SaveStore.SituationOf(flight));
        Assert.Equal(expected, ObservatoryRoom.WhereIs(new("Far", "Luna", false, 0, 0, flight.Telemetry.Orbit!.Elements, [], 0, 0, 0, new()), flight.Clock.CurrentSeconds));
    }

    /// <summary>A capsule may be launched with nobody in it.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void NobodyIsSaidToBeAboardWhoIsNot(bool crewed)
    {
        string folder = Directory.CreateTempSubdirectory("spaceprogram-words-").FullName;
        try
        {
            var career = Career.Begin(CampaignWorld.Content, new CareerStore(folder), "Meridian", 5); career.State.Funds = 1e7; foreach (string id in career.Campaign.Content.Tech.Keys) career.State.Tech.Add(id);
            var design = CampaignWorld.Content.Get<Game.Craft.CraftDesign>("crafts", "perch"); string[] crew = crewed ? [career.State.Crew.Values.First(c => c.Status == CrewStatus.Ready).Id] : []; Assert.Null(career.Launch(new(CampaignWorld.Stock("perch"), "Perch 1", crew), design));
            using var probe = new ScreenProbe(CampaignWorld.Content, new() { Instruments = HowMuch.Full }); using var screen = CareerFlow.FlightScreenFor(probe.Services, career); Assert.True(screen.Session.Active.Loadout.CrewCapacity > 0);
            screen.Hud.OpenPart(screen.Session.Active.Loadout.Parts.First(p => p.Definition.IsCommand).Id, new(400, 300)); probe.Frame(screen, 40); output.WriteLine(string.Join(" | ", probe.Said));
            Assert.Equal(crewed, probe.Said.Contains("PILOT")); Assert.Equal(crewed, probe.Said.Contains("Crew aboard")); Assert.Equal(!crewed, probe.Said.Contains("Nobody aboard"));
        }
        finally { Directory.Delete(folder, true); }
    }
}
