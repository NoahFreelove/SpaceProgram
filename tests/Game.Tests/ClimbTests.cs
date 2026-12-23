using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The climb on paper is what the start screen says about reaching orbit, so it is held against climbs that are flown.</summary>
public class ClimbTests(ITestOutputHelper output)
{
    /// <summary>On the two worlds with thick air every ready-made craft is asked about, on the others a few of each kind.</summary>
    [Theory, InlineData("Veil"), InlineData("Murk"), InlineData("Terra", "first-light", "firefly", "omnibus", "shuttlecock"), InlineData("Rust", "gnat", "steelyard", "perch", "shuttlecock")]
    public void WhatIsSaidAboutReachingOrbitIsWhatHappens(string world, params string[] only)
    {
        var content = TestWorld.Content; var lines = new ConcurrentBag<string>(); var wrong = new ConcurrentBag<string>();
        Parallel.ForEach(PartCatalog.StockCrafts(content).Where(d => only.Length == 0 || only.Contains(d.Id)), new ParallelOptions { MaxDegreeOfParallelism = 6 }, design =>
        {
            var craft = new PartCatalog(content).Build(design); var flight = FlightSession.Begin(content, TestWorld.World, craft, new(TestWorld.World.Id, world, StartWay.Pad)).Session; string broken = "";
            flight.EventRaised += e => { if (e.Subject == flight.Active.VesselName && e.Kind is FlightEventKind.PartFailed or FlightEventKind.StructuralFailure) broken = e.Message; };
            var paper = Climb.Of(craft.Assembly, flight.Vessel.Parent, flight.Telemetry.AltitudeDatum, flight.Telemetry.LatitudeDegrees)!; bool there = new Autopilot(flight).Climb(paper.Profile) && broken == ""; double spare = flight.Telemetry.TotalDeltaV;
            // A craft that tumbled for a while is a matter of some hundred metres a second; whether it gets there is not.
            if (there != paper.Reaches || there && Math.Abs(spare - paper.SpareDeltaV) > (paper.Lost ? 600 : 250)) wrong.Add(design.Id);
            lines.Add($"{design.Id,-14} {(there ? $"reached orbit with {spare:0} m/s" : $"did not reach orbit {broken}")}, on paper {(paper.Reaches ? "yes" : "no")} {paper.SpareDeltaV:0} {paper.Burned?.Name}");
        });
        foreach (string line in lines.Order()) output.WriteLine(line); Assert.Equal(only.Length == 0 ? PartCatalog.StockCrafts(content).Count() : only.Length, lines.Count); Assert.Empty(wrong);
    }

    [Fact]
    public void ThereIsNothingToFlyThroughWithoutAir()
    {
        var craft = new PartCatalog(TestWorld.Content).Build(PartCatalog.StockCrafts(TestWorld.Content).First()); var system = FlightSession.Begin(TestWorld.Content, TestWorld.World, craft, new(TestWorld.World.Id, "Luna", StartWay.Pad)).Session.System;
        Assert.Null(Climb.Of(craft.Assembly, system["Luna"])); Assert.NotNull(Climb.Of(craft.Assembly, system["Terra"]));
    }
}
