using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>The hangar's word on whether a rocket keeps its nose forward, held against what then happens in the air.</summary>
public class AscentStabilityTests
{
    private static PartCatalog Parts => CraftDesignTests.Catalog;
    private static CraftDesign Stock(string id) => TestWorld.Content.Get<CraftDesign>("crafts", id);
    private static CraftDesign Without(string id, params string[] nodes) => Stock(id) is var d
        ? d with { Parts = d.Parts.Where(p => !nodes.Contains(p.Id)).ToArray() } : d;
    private static AscentStability Judge(CraftDesign design) => new CraftEditor(Parts, design).Ascent!;

    /// <summary>Flies up at full throttle, the way people do, and returns the largest angle to the airflow while the air was thick.</summary>
    private static (double Slip, HullCondition Condition) Fly(CraftDesign design)
    {
        var flight = new FlightSession(TestWorld.Content, TestWorld.World, Parts.Build(design)); double slip = 0;
        var pilot = new Autopilot(flight) { Watch = t => { if (t.DynamicPressure > 5000) slip = Math.Max(slip, t.AngleOfAttackDegrees); } };
        pilot.Ascend(thrustToWeight: 99); return (slip, flight.Active.Condition);
    }

    public static TheoryData<string> Launchers =>
        new(PartCatalog.StockCrafts(TestWorld.Content).Select(c => c.Id));

    [Fact]
    public void EveryReadyMadeCraftIsSteady()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            Assert.True(Judge(design).Manner == AscentManner.Steady, $"{design.Name}: {Judge(design)}");
            Assert.DoesNotContain(new CraftEditor(Parts, design).Issues, i => i.Code is "unstable" or "nose-heavy");
        }
    }

    [Theory, MemberData(nameof(Launchers))]
    public void SteadyCraftStayPointedAtFullThrottle(string id)
    {
        var (slip, condition) = Fly(Stock(id)); Assert.InRange(slip, 0, 25);
        // The two rockets for beginners cannot stay up, and nobody opens a parachute here.
        if (id is not ("firefly" or "shuttlecock")) Assert.Equal(HullCondition.Intact, condition);
    }

    [Theory]
    [InlineData("lunar-ferry", "core-fins")] [InlineData("postcard", "fins")]
    public void CraftCalledUnstableDoSwapEnds(string id, string fins)
    {
        var design = Without(id, fins); Assert.Equal(AscentManner.Unstable, Judge(design).Manner);
        var (slip, _) = Fly(design); Assert.True(slip > 90, $"{slip:N0} degrees");
    }

    [Fact]
    public void EnginesThatSwivelCanHoldASmallImbalance()
    {
        // Without the fins on its boosters the nose leads a little, and the main engine is stronger than that.
        var design = Without("dray-horse", "strap-fins"); var nose = Judge(design);
        Assert.Equal(AscentManner.Steered, nose.Manner); Assert.InRange(nose.MarginMeters, -3, 0); var (slip, condition) = Fly(design);
        Assert.Equal(HullCondition.Intact, condition); Assert.InRange(slip, 0, 25);
        var issue = Assert.Single(new CraftEditor(Parts, design).Issues, i => i.Code == "nose-heavy"); Assert.Equal(IssueSeverity.Info, issue.Severity);
    }

    [Fact]
    public void AdviceNamesTheStageByTheNumberOnTheFlightDisplay()
    {
        var editor = new CraftEditor(Parts, Without("charabanc", "upper-fins")); var issue = Assert.Single(editor.Issues, i => i.Code == "unstable");
        // The second stage flies on its own once the first has gone with its fins.
        int stage = Enumerable.Range(0, editor.Stages.Count).Single(i => editor.Stages[i].Contains("engine-1"));
        Assert.Equal(3, editor.StageNumber(stage)); Assert.Contains("stage 3", issue.Message); Assert.Equal("engine-1", issue.PartId);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
    }

    [Fact]
    public void ACraftThatStaysOnThePadIsNotJudged()
    {
        var heavy = new CraftDesign("heavy", "Heavy", [new("pod", "command-M"), new("tank", "tank-M-long", "pod"), new("engine", "vacuum-M", "tank")]);
        Assert.Null(new CraftEditor(Parts, heavy).Ascent); Assert.Null(new CraftEditor(Parts, new("pod", "Pod", [new("pod", "command-S")])).Ascent);
        Assert.Null(new CraftEditor(Parts).Ascent);
    }

    [Fact]
    public void ItUsesTheAirAndTheEnginesOfTheRealFlight()
    {
        for (double mach = 0; mach < 6; mach += .05)
        {
            Assert.Equal(FlightSession.DragRise(mach), AscentStability.DragRise(mach));
            Assert.Equal(FlightSession.LiftRise(mach), AscentStability.LiftRise(mach));
        }
        var gimbal = typeof(FlightSession).GetField("Gimbal", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(AscentStability.GimbalRadians, (double)gimbal.GetRawConstantValue()!);
    }
}
