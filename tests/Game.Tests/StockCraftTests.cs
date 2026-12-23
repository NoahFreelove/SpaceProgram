using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Flight;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Every craft in the hangar does what its description says, flown with a player's controls.</summary>
public class StockCraftTests
{
    private static (FlightSession Flight, Autopilot Pilot, List<FlightEvent> Log) Launch(string id)
    {
        var f = new FlightSession(TestWorld.Content, TestWorld.World, CraftDesignTests.Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", id)));
        var log = new List<FlightEvent>(); f.EventRaised += log.Add; return (f, new(f), log);
    }
    private static void Unharmed(FlightSession f) => Assert.True(f.Active.Condition == HullCondition.Intact, $"{f.Active.VesselName} is {f.Active.Condition}");

    [Fact]
    public void EveryStockCraftIsReadyToFlyAsDelivered()
    {
        var designs = Game.Core.Vehicles.PartCatalog.StockCrafts(TestWorld.Content); Assert.Equal(21, designs.Count);
        foreach (var design in designs)
        {
            var compiled = DesignCompiler.Compile(design, CraftDesignTests.Catalog); Assert.True(compiled.CanFly, design.Name);
            Assert.True(compiled.Issues.All(i => i.Severity == IssueSeverity.Info), $"{design.Name}: {string.Join(" ", compiled.Issues.Select(i => i.Message))}");
            Assert.False(string.IsNullOrWhiteSpace(design.Description));
        }
    }

    [Fact]
    public void FireflySeesSpaceAndComesHome()
    {
        var (f, pilot, log) = Launch("firefly"); pilot.Loft(); Assert.True(pilot.Descend()); Assert.True(pilot.MaxAltitude > 100000, $"{pilot.MaxAltitude}");
        Unharmed(f); Assert.Contains(log, e => e.Kind == FlightEventKind.LeftAtmosphere); Assert.True(log.Last(Arrival).Magnitude < 8);
    }

    /// <summary>The first rocket anyone flies: ignition, one separation and a parachute, hands off otherwise.
    /// It turns over in the air on the way down and has to survive that.</summary>
    [Theory] [InlineData(SasMode.Hold)] [InlineData(SasMode.Off)] [InlineData(SasMode.Retrograde)]
    public void FireflyForgivesABeginner(SasMode sas)
    {
        var (f, _, log) = Launch("firefly"); f.Controls.Sas = SasMode.Hold; f.Controls.Throttle = 1; f.Stage(); bool open = false;
        for (int i = 0; i < 75000 && !log.Any(Arrival); i++)
        {
            f.Tick(); var t = f.Telemetry; if (t.VerticalSpeed < 0 && i > 200) f.Controls.Sas = sas;
            bool separates = f.Active.Loadout.RemainingStages is [{ DeployInstanceIds: null }, ..];
            if (separates && t.VerticalSpeed > 0 && t.StageFuelKg < 1) f.Stage();
            if (!open && t.VerticalSpeed < 0 && t.AltitudeTerrain < 3000 && i > 200) { open = true; f.DeployParachutes(); }
        }
        Unharmed(f); Assert.True(open); Assert.True(log.Last(Arrival).Magnitude < 8, $"{log.Last(Arrival).Magnitude:N1} m/s");
    }

    [Theory]
    [InlineData("postcard", 300)] [InlineData("boomerang", 500)] [InlineData("gnat", 2500)] [InlineData("mosquito", 2300)] [InlineData("switchboard", 300)] [InlineData("dray-horse", 1000)] [InlineData("long-letter", 4000)] [InlineData("sandpiper", 4000)] [InlineData("percheron", 2800)] [InlineData("calling-card", 400)] [InlineData("pantry", 400)]
    [InlineData("plumb-line", 5000)] [InlineData("steelyard", 900)] [InlineData("clydesdale", 3300)]
    public void LaunchersReachOrbitWithSomethingLeft(string id, double spare)
    {
        var (f, pilot, log) = Launch(id); Assert.True(pilot.Ascend()); Unharmed(f);
        Assert.Contains(log, e => e.Kind == FlightEventKind.OrbitReached); Assert.True(f.Telemetry.TotalDeltaV > spare, $"{f.Telemetry.TotalDeltaV:N0} m/s left"); Assert.True(f.Telemetry.HasControl);
        // Orbit means it stays there.
        Assert.True(f.Telemetry.Orbit!.PeriapsisAltitude > 70000);
    }

    [Theory]
    [InlineData("perch")] [InlineData("first-light")] [InlineData("charabanc")] [InlineData("omnibus")] [InlineData("calling-card")]
    public void CrewedCapsulesGoRoundAndComeBackWhole(string id)
    {
        var (f, pilot, log) = Launch(id); Assert.True(pilot.Ascend()); Assert.True(pilot.Return()); Unharmed(f);
        Assert.True(pilot.MaxG < 12, $"{pilot.MaxG} g"); Assert.True(log.Last(Arrival).Magnitude < 8);
    }

    /// <summary>Most of Terra is sea, so where a capsule comes down is a matter of timing.</summary>
    private static bool Arrival(FlightEvent e) => e.Kind is FlightEventKind.Touchdown or FlightEventKind.Splashdown;

    [Fact]
    public void LunarFerryLandsOnLunaAndBringsItsCapsuleHome()
    {
        var (f, pilot, log) = Launch("lunar-ferry"); Assert.True(pilot.Ascend(97000), "orbit"); Assert.True(pilot.Transfer("Luna"), "transfer"); Assert.True(pilot.Capture(), "capture");
        Assert.True(pilot.Land(), "landing"); Assert.Equal("Luna", f.Telemetry.BodyName); Unharmed(f); Assert.Equal(FlightSituation.Landed, f.Telemetry.Situation);
        string saved = f.Save(); Assert.Equal(saved, FlightSession.Load(TestWorld.Content, saved).Save());
        Assert.True(pilot.LeaveSurface(), "ascent"); Assert.True(pilot.ComeHome("Terra", 28000), "return");
        while (f.Active.Loadout.RemainingStages.FirstOrDefault() is { DeployInstanceIds: null }) { f.Stage(); for (int i = 0; i < 100; i++) pilot.Tick(); }
        Assert.True(pilot.Descend(60000), "re-entry"); Assert.Equal("Terra", f.Telemetry.BodyName); Unharmed(f);
        Assert.Equal(["Luna", "Terra"], log.Where(e => Arrival(e) && !e.Subject.Contains("debris")).Select(e => e.Data));
    }

    [Fact]
    public void LongLetterWaitsInLowOrbitForItsWindowWithTheLightsOn()
    {
        var (f, pilot, log) = Launch("long-letter"); Assert.True(pilot.Ascend(97000)); f.ToggleSolarPanels(); f.WarpTo(f.Clock.CurrentSeconds + 80 * 21600); while (f.WarpTarget is not null) f.Tick();
        Assert.DoesNotContain(log, e => e.Kind == FlightEventKind.PowerLost); Assert.True(f.Telemetry.HasControl);
    }

    [Fact]
    public void LongLetterLeavesTheNeighbourhoodAndStaysInTouch()
    {
        var (f, pilot, _) = Launch("long-letter"); Assert.True(pilot.Ascend(97000)); f.ToggleSolarPanels();
        Assert.True(pilot.Burn(SasMode.Prograde, () => f.Telemetry.Orbit is { Elements.Eccentricity: > 1.2 })); Assert.True(pilot.Coast(() => f.Telemetry.BodyName == "Sun", 100000));
        var orbit = f.Telemetry.Orbit!; Assert.True(orbit.ApoapsisAltitude > 1.5e10 || orbit.PeriapsisAltitude < 1.2e10, $"{orbit.PeriapsisAltitude:N0} x {orbit.ApoapsisAltitude:N0}");
        Assert.True(f.Telemetry.TotalDeltaV > 1000, $"{f.Telemetry.TotalDeltaV:N0} m/s left"); Unharmed(f);
        pilot.Coast(() => f.Clock.CurrentSeconds > 100 * 86400, 1000000); f.Tick(); Assert.True(f.Telemetry.HasControl); Assert.True(f.Telemetry.Connected); Assert.True(f.Telemetry.ChargeJoules > 0);
    }
}
