using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>The books of craft that are docked: one craft in the world, one line each at the office.</summary>
public sealed class CampaignDockingTests
{
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();

    /// <summary>Port on the nose, a pod for one and a tank that has been drunk from.</summary>
    private static CraftLoadout Capsule(string id) => Built(new(id, id, [
        new("pod", "command-S"), new("door", "dock-S", "pod", DesignSocket.Top), new("chute", "chute-side", "pod", DesignSocket.Side, 90, .4),
            new("shield", "shield-S", "pod"), new("ring", "decoupler-S", "shield"),
        new("tank", "tank-S", "ring"), new("engine", "vacuum-S", "tank"), new("jets", "rcs-block", "tank", DesignSocket.Side, 45, 1, 4),
            new("flask", "mono-side", "tank", DesignSocket.Side, 90, .6)]));
    private static CraftLoadout Built(CraftDesign design)
    {
        var made = DesignCompiler.Compile(design, CraftDesignTests.Catalog); Assert.True(made.CanFly, string.Join(" ", made.Issues.Select(i => i.Message)));
        return new(made.Blueprint!);
    }

    private static Campaign Career()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site); return c;
    }
    private static void Run(Campaign c, FlightSession s, double seconds, Func<bool>? until = null)
    { for (int i = 0; i < seconds * 50 && until?.Invoke() != true; i++) { s.Tick(); c.Observe(s); } }

    /// <summary>"Home Two" with Cass aboard, left in orbit; then "Caller" with somebody else, docked to it.</summary>
    internal static (Campaign C, FlightSession S, string Caller) Docked()
    {
        var c = Career(); string other = c.Candidates[0].Id; c.Hire(other);
        var first = c.BeginFlight(new(Capsule("home"), "Home Two", ["rendell"])); first.Stage(); Run(c, first, 1); c.EndFlight(first);
        c.AdvanceTime(3 * Units.DaySeconds);
        var s = c.BeginFlight(new(Capsule("caller"), "Caller", [other])); s.Stage(); Run(c, s, 1);
        DockingFlightTests.Put(s, "Home Two", "door", "door", 1, .05, .2);
        Run(c, s, 60, () => s.Crafts.Count == 1); Assert.Single(s.Crafts); Assert.Equal("Caller", c.State.Vessels["Home Two"].DockedTo); return (c, s, other);
    }

    [Fact]
    public void ADockedPairIsOneCraftWithTwoLines()
    {
        var (c, s, other) = Docked(); Assert.Equal([("Caller", other), ("Home Two", "rendell")], c.Berths(s).Select(b => (b.Vessel, b.Crew.Single().Id)));
        // Saved in flight and opened again, nothing has moved.
        string save = c.Save(s); c = Campaign.Load(Content, save, out var back); s = back!; Assert.Equal(save, c.Save(s));
        c.EndFlight(s); Assert.Equal(["Caller", "Home Two"], c.State.Vessels.Keys); Assert.Equal(CrewStatus.Away, c.State.Crew["rendell"].Status);
        Assert.Equal(CrewStatus.Away, c.State.Crew[other].Status);
        Assert.Equal(c.State.Vessels["Caller"].Orbit, c.State.Vessels["Home Two"].Orbit);

        // Weeks later, through a save, either line opens the same pair.
        c.AdvanceTime(20 * Units.DaySeconds); c = Campaign.Load(Content, c.Save(), out _); s = c.ResumeFlight("Home Two");
        Assert.Single(s.Crafts); Assert.Equal("Home Two", s.Active.VesselName); Assert.Equal("Home Two", c.State.Flight!.Vessel);
        Assert.Equal(["rendell"], c.State.Flight.Crew); Assert.Equal("Home Two", c.State.Vessels["Caller"].DockedTo);
        Run(c, s, 1); Assert.True(s.Undock("door")); Run(c, s, 1); Assert.Null(c.State.Vessels["Caller"].DockedTo); Assert.Equal(2, s.Crafts.Count);
        c.EndFlight(s); Assert.Equal(["Caller", "Home Two"], c.State.Vessels.Keys); Assert.All(c.State.Vessels.Values, v => Assert.Null(v.DockedTo));
        s = c.ResumeFlight("Caller"); Assert.Equal(2, s.Crafts.Count); Assert.Equal([other], c.State.Flight!.Crew);
    }

    [Fact]
    public void ChangingSeatsInAPairChangesWhoseFlightItIs()
    {
        var (c, s, other) = Docked(); Assert.True(s.SwitchTo("Home Two")); Run(c, s, .1);
        Assert.Equal("Home Two", c.State.Flight!.Vessel); Assert.Equal(["rendell"], c.State.Flight.Crew);
        Assert.Equal("Home Two", c.State.Vessels["Caller"].DockedTo);
        Assert.Equal(CrewStatus.Flying, c.State.Crew["rendell"].Status); Assert.Equal(CrewStatus.Away, c.State.Crew[other].Status);
        Assert.Empty(c.State.Log.Where(l => l.Outcome == FlightOutcome.Destroyed));
    }

    [Fact]
    public void PeopleGoThroughTheHatchWhileThereAreSeats()
    {
        var (c, s, other) = Docked(); Assert.Contains("taken", c.CrewMoveProblem(s, "rendell", "Caller"));
        Assert.Throws<InvalidOperationException>(() => c.MoveCrew(s, "rendell", "Caller"));
        // Room for one more is made by hand here: seats are what the pods have.
        c.State.Flight!.Crew = []; c.State.Crew[other].Status = CrewStatus.Ready; c.State.Crew[other].Vessel = null;
        Assert.Null(c.CrewMoveProblem(s, "rendell", "Caller")); c.MoveCrew(s, "rendell", "Caller");
        Assert.Equal(["rendell"], c.State.Flight.Crew); Assert.Empty(c.State.Vessels["Home Two"].Crew); Assert.Equal("Caller", c.State.Crew["rendell"].Vessel);
        Assert.Equal(CrewStatus.Flying, c.State.Crew["rendell"].Status);
        Assert.True(s.Undock("door")); Run(c, s, .1); c.EndFlight(s); Assert.Empty(c.State.Vessels["Home Two"].Crew);
        Assert.Equal(["rendell"], c.State.Vessels["Caller"].Crew); Assert.Equal(CrewStatus.Away, c.State.Crew["rendell"].Status);
    }

    [Fact]
    public void WhatHappensToThePairHappensToBoth()
    {
        var (c, s, other) = Docked(); string save = c.Save(s);
        typeof(FlightCraft).GetProperty(nameof(FlightCraft.Condition))!.SetValue(s.Active, HullCondition.Destroyed); s.Tick(); c.Observe(s); c.EndFlight(s);
        Assert.Empty(c.State.Vessels); Assert.Equal(["Home Two", "Caller"], c.State.Log.TakeLast(2).Select(l => l.Vessel));
        Assert.All(new[] { "rendell", other }, id => Assert.NotEqual(CrewStatus.Away, c.State.Crew[id].Status));
        Assert.All(c.State.Log.TakeLast(2), l => Assert.Equal(FlightOutcome.Destroyed, l.Outcome));
    }

    /// <summary>The pod of one of the two burns away. Its crew goes with it; the other one's flight goes on, in the books as well.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void LosingOneOfAPairCostsThatOneOnly(bool flown)
    {
        var (c, s, other) = Docked(); string lost = flown ? "Caller" : "Home Two", left = flown ? "Home Two" : "Caller", gone = flown ? other : "rendell", alive = flown ? "rendell" : other;
        int wrecks = (int)(c.State.Statistics.TryGetValue("vesselsLost", out double before) ? before : 0); var l = s.Active.Loadout; DockedLossTests.Burn(s, l.Assembly.Sections[flown ? 0 : 1].Parts.First(i => l.Parts[i].Definition.IsCommand)); c.Observe(s); Run(c, s, .1);
        Assert.Equal(left, s.Active.VesselName); Assert.Equal(left, c.State.Flight!.Vessel); Assert.Equal([alive], c.State.Flight.Crew); Assert.Equal(CrewStatus.Flying, c.State.Crew[alive].Status); Assert.Empty(c.State.Vessels);
        Assert.Equal(gone == "rendell" ? CrewStatus.Injured : CrewStatus.Lost, c.State.Crew[gone].Status); Assert.Null(c.State.Crew[gone].Vessel); Assert.Equal(wrecks + 1, (int)c.State.Statistics["vesselsLost"]);
        var entry = Assert.Single(c.State.Log, x => x.Outcome == FlightOutcome.Destroyed); Assert.Equal(lost, entry.Vessel); Assert.Equal([gone], entry.Crew);
        Assert.Equal([(left, alive)], c.Berths(s).Select(b => (b.Vessel, b.Crew.Single().Id)));
        string save = c.Save(s); c = Campaign.Load(Content, save, out var back); s = back!; Assert.Equal(save, c.Save(s)); Run(c, s, 1); c.EndFlight(s);
        Assert.Equal([left], c.State.Vessels.Keys); Assert.Equal([alive], c.State.Vessels[left].Crew); Assert.Equal(CrewStatus.Away, c.State.Crew[alive].Status); s = c.ResumeFlight(left); Assert.Equal(left, s.Active.VesselName);
    }

    /// <summary>A strapped-in crew lives through a hard landing. There is nothing to be strapped into when the cabin burns away or the hull comes apart at speed.</summary>
    [Theory, InlineData("burns"), InlineData("breaks"), InlineData("drops")]
    public void ACrewLivesThroughABlowAndNotThroughTheLossOfTheCabinInFlight(string how)
    {
        var c = Career(); string who = c.Candidates[0].Id; c.Hire(who); var s = c.BeginFlight(new(Capsule("alone"), "Alone", [who])); s.Stage(); s.Controls.Throttle = .2; Run(c, s, 1); var l = s.Active.Loadout;
        if (how == "burns") DockedLossTests.Burn(s, 0);
        else if (how == "breaks") while (s.Active.Condition != HullCondition.Destroyed) Assert.True(s.Snap(s.Active, "Broke up at 40 g", 2.1));
        else s.Crush(s.Active, 25, new double[l.Parts.Count], 1);
        s.Tick(); c.Observe(s); Assert.Equal(HullCondition.Destroyed, s.Active.Condition); c.EndFlight(s);
        Assert.Equal(how == "drops" ? CrewStatus.Injured : CrewStatus.Lost, c.State.Crew[who].Status);
    }

    [Fact]
    public void ABurnedPortSetsTheGuestFreeInTheBooks()
    {
        var (c, s, other) = Docked(); var l = s.Active.Loadout; var port = l.Assembly.Sections[1].Parts.First(i => l.Parts[i].Definition.Docking is not null);
        DockedLossTests.Burn(s, port); c.Observe(s); Run(c, s, .1); Assert.Null(c.State.Vessels["Home Two"].DockedTo); Assert.Equal(["Caller"], c.Berths(s).Select(b => b.Vessel)); Assert.Equal([other], c.State.Flight!.Crew);
        c.EndFlight(s); Assert.Equal(["Caller", "Home Two"], c.State.Vessels.Keys.Order()); Assert.Equal(CrewStatus.Away, c.State.Crew["rendell"].Status);
    }

    [Fact]
    public void ACampaignFromBeforeDockingReadsAsBefore()
    {
        var c = Career(); var s = c.BeginFlight(new(Capsule("home"), "Home Two", ["rendell"])); Run(c, s, 1); string flying = c.Save(s); c.EndFlight(s);
        string save = c.Save();
        foreach (string word in new[] { "dockedTo", "\"docks\":", "\"company\":", "\"resting\":", "\"turn\":", "\"transfer\":" })
        { Assert.DoesNotContain(word, save, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(word, flying, StringComparison.OrdinalIgnoreCase); }
        Assert.Null(Campaign.Load(Content, save, out _).State.Vessels["Home Two"].DockedTo);
    }

    /// <summary>The wreck of a rammed craft is still in the world, as a wreck. The books must not take that for a craft.</summary>
    [Fact]
    public void ARammedPairIsLostInTheBooksToo()
    {
        var (c, s, other) = Docked(); c.EndFlight(s); string third = c.Candidates[0].Id; c.Hire(third);
        s = c.BeginFlight(new(Capsule("ram"), "Ram", [third])); s.Stage(); Run(c, s, 1);
        DockingFlightTests.Put(s, "Caller", s.Crafts.Single(k => k.VesselName == "Caller").Loadout.Parts.First(p => p.Id.Contains("door")).Id, "door", 60, .05, 80);
        Run(c, s, 3); Assert.All(s.Crafts.Where(k => !k.IsDebris), k => Assert.Equal(HullCondition.Destroyed, k.Condition));
        Assert.Empty(c.State.Vessels); c.EndFlight(s); Assert.Empty(c.State.Vessels); Assert.Equal(3, (int)c.State.Statistics["vesselsLost"]);
        foreach (string id in new[] { "rendell", other, third }) Assert.Contains(c.State.Crew[id].Status, new[] { CrewStatus.Lost, CrewStatus.Injured });
        Assert.Equal(3, c.State.Log.Count(e => e.Outcome == FlightOutcome.Destroyed));
    }

    /// <summary>A pair rams a third craft: the flown half is lost, the other half flies on, and what was hit is lost in the same instant.</summary>
    [Fact]
    public void WhatIsLostInTheMomentTheSeatChangesIsLostInTheBooksToo()
    {
        var (c, s, other) = Docked(); c.EndFlight(s); string third = c.Candidates[0].Id; c.Hire(third);
        var alone = c.BeginFlight(new(Capsule("by"), "Bystander", [third])); alone.Stage(); Run(c, alone, 1); c.EndFlight(alone); s = c.ResumeFlight("Caller"); Run(c, s, 1);
        Assert.Equal(["Bystander", "Home Two"], c.State.Vessels.Keys.Order()); var hit = s.Crafts.Single(k => k.VesselName == "Bystander"); var l = s.Active.Loadout;
        int seat = l.Assembly.Sections[0].Parts.First(i => l.Parts[i].Definition.IsCommand);
        s.Crush(hit, 300, new double[hit.Loadout.Parts.Count], 1); s.Crush(s.Active, 1.05 * PartRules.ImpactSpeed(l.Parts[seat].Definition), l.Parts.Select(p => p.Index == seat ? 0.0 : 1 + p.Index).ToArray(), 1); Run(c, s, 1);
        Assert.Equal("Home Two", c.State.Flight!.Vessel); Assert.DoesNotContain("Bystander", c.State.Vessels.Keys); Assert.NotEqual(CrewStatus.Away, c.State.Crew[third].Status);
        Assert.Equal(["Bystander", "Caller"], c.State.Log.Where(e => e.Outcome == FlightOutcome.Destroyed).Select(e => e.Vessel).Order());
    }

    /// <summary>Time flown is time at the controls. What the craft did while nobody flew it, and what an earlier sitting counted, stays out.</summary>
    [Fact]
    public void EverySittingCountsItsOwnTimeAndLandings()
    {
        var c = Career(); var s = c.BeginFlight(new(Capsule("home"), "Home Two", ["rendell"])); s.Stage(); Run(c, s, 10); s = Sitting(s);
        c.State.Flight!.Landings.Add("Luna"); double landings = c.State.Statistics.GetValueOrDefault("landings");
        for (int i = 0; i < 3; i++) { c.EndFlight(s); c.AdvanceTime(30 * Units.DaySeconds); s = Sitting(c.ResumeFlight("Home Two")); }
        c.EndFlight(s); Assert.InRange(c.State.Statistics["flightSeconds"], 49, 53); Assert.Equal(landings, c.State.Statistics.GetValueOrDefault("landings"));

        FlightSession Sitting(FlightSession flight) { Run(c, flight, 10); return flight; }
    }

    [Fact]
    public void SwitchingToAnotherCraftLosesNoTimeAndCountsNoneTwice()
    {
        var c = Career(); var s = c.BeginFlight(new(Capsule("home"), "Home Two", ["rendell"])); s.Stage(); Run(c, s, 10); c.EndFlight(s); c.AdvanceTime(30 * Units.DaySeconds);
        string other = c.Candidates[0].Id; c.Hire(other); s = c.BeginFlight(new(Capsule("caller"), "Caller", [other])); s.Stage(); Run(c, s, 10);
        double before = c.State.Statistics["flightSeconds"]; Assert.True(s.SwitchTo("Home Two")); Run(c, s, 10); Assert.Equal("Home Two", c.State.Flight!.Vessel);
        c.EndFlight(s); Assert.InRange(c.State.Statistics["flightSeconds"] - before, 19, 22);
    }
}
