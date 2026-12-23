using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Trips to something that comes by once and does not stop: the Visitor, two years before it reaches Terra.</summary>
public sealed class PassingTripTests(ITestOutputHelper output)
{
    private const double Day = 21600;
    /// <summary>In low orbit on a chosen day after the Visitor was found.</summary>
    private static FlightSession Waiting(int day)
    {
        var craft = new CampaignContent(TestWorld.Content).Parts.Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", "long-letter"));
        var flight = new FlightSession(TestWorld.Content, TestWorld.World, craft, LaunchKind.Pad, "Letter", eventSet: "visitor"); Assert.True(new Autopilot(flight).Ascend(97000));
        flight.WarpTo(day * Day); while (flight.WarpTarget is not null) flight.Tick(); return flight;
    }

    [Fact]
    public void ItsPathIsKnownUntilItRunsIntoSomething()
    {
        var flight = Waiting(0); var visitor = flight.System["Visitor"]; Assert.True(Passage.IsPassing(visitor)); Assert.Equal(["Visitor"], flight.System.Bodies.Where(Passage.IsPassing).Select(b => b.Name));
        var (world, at) = Passage.NextMeeting(visitor, 0)!.Value; Assert.Equal("Terra", world.Name);
        // The gravity of both is only simulated together from about here on: a course that arrives earlier can be trusted.
        double Apart(double t) => (visitor.ParentRelativeState(t).Position - world.ParentRelativeState(t).Position).Length;
        Assert.InRange(Apart(at), .97 * world.SoiRadius, world.SoiRadius); Assert.True(Apart(at - TripPlanner.InHand) > 115_000_000); Assert.InRange(at / Day, 830, 845);
    }

    [Theory, InlineData(0, 820), InlineData(225, 820), InlineData(500, 820), InlineData(700, 820), InlineData(0, 0), InlineData(700, 0)]
    public void DatesAreInTimeAndNobodyIsToldToStop(int day, int due)
    {
        var flight = Waiting(day); var plan = TripPlanner.Plan(TripStart.Of(flight, "Visitor", due > 0 ? due * Day : null)!, "Visitor"); var calendar = Calendar.For(flight.System, flight.World);
        output.WriteLine(string.Join(" | ", plan.Options.Select(o => $"day {o.DepartureSeconds / Day:0} +{o.FlightSeconds / Day:0}, {o.LeaveDeltaV:0} m/s, past at {o.Window!.ArrivalSpeed:0}")));
        Assert.Null(plan.Problem); Assert.Equal((TripStep.Leave, TripArrival.Pass, false), (plan.Step, plan.Arrival, plan.TooLateForTheJob)); Assert.NotEmpty(plan.Options); Assert.Equal("Terra", plan.Until!.Value.World);
        double last = Math.Min(due > 0 ? due * Day : double.PositiveInfinity, plan.Until.Value.Seconds) - .99 * TripPlanner.InHand;
        Assert.All(plan.Options, o => { Assert.True(o.ArrivalSeconds <= last && o.DepartureSeconds >= flight.Clock.CurrentSeconds); Assert.Equal(0, o.StopDeltaV); Assert.InRange(o.LeaveDeltaV, 930, 3000); });
        var judged = TripAdvice.Judge(plan, plan.Options[0], new(5000, 2000, 3000, false), calendar); Assert.Equal(TripReach.OneWay, judged.Reach); Assert.StartsWith("Enough to be there when it goes by", judged.Verdict, StringComparison.Ordinal);
        judged = TripAdvice.Judge(plan, plan.Options[0], new(400, 2000, 3000, false), calendar); Assert.Equal(TripReach.TooFar, judged.Reach); Assert.InRange(judged.Missing, plan.Options[0].LeaveDeltaV - 400, plan.Options[0].LeaveDeltaV - 300);
    }

    [Fact]
    public void ALateStartIsToldTheTruth()
    {
        // Five days before the job is over: the Visitor can still be met, but not for that.
        var flight = Waiting(815); var plan = TripPlanner.Plan(TripStart.Of(flight, "Visitor", 820 * Day)!, "Visitor"); Assert.True(plan.TooLateForTheJob); Assert.NotEmpty(plan.Options);
        // And two days before it is here, not at all.
        flight.WarpTo(836.5 * Day); while (flight.WarpTarget is not null) flight.Tick(); plan = TripPlanner.Plan(TripStart.Of(flight, "Visitor")!, "Visitor"); Assert.Empty(plan.Options); Assert.StartsWith("It is too late to meet Visitor", plan.Problem, StringComparison.Ordinal);
    }

    /// <summary>From the first date to the last sensible one, with and without a job that is in a hurry.</summary>
    [Theory, InlineData(5, 820), InlineData(500, 820), InlineData(700, 0), InlineData(810, 0)]
    public void ThePanelAloneLeadsPastIt(int day, int due)
    {
        var flight = Waiting(day); using var desk = new TripDesk(); var pilot = new Autopilot(flight); double least = double.PositiveInfinity, start = flight.Telemetry.TotalDeltaV; var said = new List<string>();
        pilot.Watch = t => { if (t.BodyName == "Visitor") least = Math.Min(least, t.AltitudeDatum); };
        desk.Go("Visitor"); if (due > 0) desk.Due = due * Day; desk.Finish(flight); var (_, foretold, _) = TripAdvice.Needs(desk.Plan!, desk.Plan!.Options[0]);
        bool there = pilot.Travel(desk, "Visitor"); foreach (string line in pilot.Journal) output.WriteLine(line); Assert.True(there); double spent = start - flight.Telemetry.TotalDeltaV;
        output.WriteLine($"{least / 1000:0} km from it on day {flight.Clock.CurrentSeconds / Day:0.0}, {spent:0} m/s spent, {foretold:0} foretold"); Assert.InRange(least, 2e6, 4e6); Assert.InRange(spent, .9 * foretold, 1.1 * foretold);
        if (due > 0) Assert.True(flight.Clock.CurrentSeconds < due * Day);
        // Once it has gone by, chasing it is not suggested.
        flight.WarpTo(flight.Clock.CurrentSeconds + 1500); while (flight.WarpTarget is not null) flight.Tick(); desk.Finish(flight); if (flight.Telemetry.BodyName == "Sun") Assert.Contains("behind you", desk.Plan!.Problem, StringComparison.Ordinal);
    }
}
