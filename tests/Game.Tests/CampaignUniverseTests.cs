using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>What the world keeps between flights: everything that belongs to it, and nothing else.</summary>
public sealed class CampaignUniverseTests
{
    private const double Day = 21600;
    private const string Rock = "First Light", Strike = "first-light-strike";
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();

    private static Campaign Career()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back", "sideways", "somebody-in-it", "go-back-for-it"); c.TakeLines(); c.Accept("first-light");
        return c;
    }
    private static FlightSession Fly(Campaign c, string name, LaunchKind kind)
    {
        c.Launcher = o => new(o.Content, o.World, o.Craft, kind, o.VesselName, o.Site);
        return c.BeginFlight(new(c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", "switchboard")), name));
    }
    private static void Until(Campaign c, FlightSession s, string sign, double days = 3)
    {
        double end = s.Clock.CurrentSeconds + days * Day;
        while (!c.State.Flags.ContainsKey(sign) && s.Clock.CurrentSeconds < end) { s.RequestedWarp = 1000; s.Tick(); c.Observe(s); }
        Assert.Contains(sign, c.State.Flags.Keys);
    }
    private static bool Falling(FlightSession s) => s.Controller.Vessels.Any(v => v.Name == Rock);
    /// <summary>News of the strike, in the cockpit or at the office.</summary>
    private static List<string> News(Campaign c, FlightSession? s = null)
    {
        string text = c.Content.Headlines[Strike]; var heard = new List<string>(); void Hear(string said) { if (said.Contains(text)) heard.Add(text); }
        c.Noticed += n => Hear(n.Text); if (s is not null) s.EventRaised += e => Hear(e.Message); return heard;
    }

    /// <summary>A career with the rock on its way down, and what comes of it when somebody stays up to watch.</summary>
    private static (string Save, Crater Hole) Watched(LaunchKind kind)
    {
        var c = Career(); var s = Fly(c, "Watcher", kind); Until(c, s, "seen.first-light"); Assert.True(Falling(s));
        string save = c.Save(s); var heard = News(c, s); Until(c, s, "seen." + Strike);
        Assert.Single(heard); return (save, Assert.Single(s.System["Terra"].Craters));
    }

    [Theory, InlineData(LaunchKind.Pad), InlineData(LaunchKind.Orbit)]
    public void ARockStillFallsWhenTheFlightThatSawItIsOver(LaunchKind kind)
    {
        var (save, hole) = Watched(kind);
        var c = Campaign.Load(Content, save, out var s); var heard = News(c); c.EndFlight(s!); c.AdvanceTime(Day);
        Assert.Contains("seen." + Strike, c.State.Flags.Keys); Assert.Single(heard); Assert.True(c.State.Events.Single(e => e.Id == "first-light").Over);
        s = Fly(c, "Next", LaunchKind.Pad); Assert.Equal([hole], s.System["Terra"].Craters); Assert.False(Falling(s));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ARockFallsIntoTheNextFlight(bool resumed)
    {
        var (save, hole) = Watched(LaunchKind.Orbit);
        var c = Campaign.Load(Content, save, out var s); c.EndFlight(s!);
        s = resumed ? c.ResumeFlight("Watcher") : Fly(c, "Next", LaunchKind.Pad); Assert.True(Falling(s));
        var heard = News(c, s); Until(c, s, "seen." + Strike); Assert.Single(heard); Assert.Equal([hole], s.System["Terra"].Craters);
    }

    /// <summary>The stock craft called First Light must not keep the rock called First Light from existing.</summary>
    [Fact]
    public void ACraftCannotTakeTheNameOfARock()
    {
        var c = Career(); Assert.NotEqual(Rock, c.UnusedName(Rock));
        var s = Fly(c, c.UnusedName(Rock), LaunchKind.Orbit); Until(c, s, "seen.first-light"); Assert.True(Falling(s));
        Assert.Contains(c.PlanFlight(new(c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", "switchboard")), Rock)).Problems, p => p.Contains(Rock));
    }

    [Fact]
    public void AFlightTakenBackLeavesNothingBehind()
    {
        var c = Career(); c.EndFlight(Fly(c, "Lookout", LaunchKind.Orbit)); string before = c.Save();
        var s = Fly(c, "Watcher", LaunchKind.Orbit); Until(c, s, "seen." + Strike); Assert.Single(s.System["Terra"].Craters);
        c = Campaign.Load(Content, before, out var none); Assert.Null(none); Assert.Equal(before, c.Save());
        s = Fly(c, "Watcher", LaunchKind.Orbit); Assert.Empty(s.System["Terra"].Craters); Assert.False(Falling(s)); Assert.Equal(["Lookout", "Watcher"], s.Controller.Vessels.Select(v => v.Name).Order());
        Until(c, s, "seen." + Strike); Assert.Single(s.System["Terra"].Craters);
    }

    /// <summary>What a flight drops is swept up; what it leaves standing is not.</summary>
    [Fact]
    public void OnlyCraftOfOursStay()
    {
        var c = Career(); var s = Fly(c, "Watcher", LaunchKind.Orbit); while (s.Crafts.Count < 2) { s.Stage(); for (int i = 0; i < 60; i++) { s.Tick(); c.Observe(s); } }
        c.EndFlight(s); s = Fly(c, "Next", LaunchKind.Pad); Assert.Equal(["Next", "Watcher"], s.Controller.Vessels.Select(v => v.Name).Order());
    }

    /// <summary>A career on the last evening before the Visitor, with one craft parked round Terra.</summary>
    private static Campaign Eve()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; c.State.Act = 4; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "first-light", "what-to-say", "past-the-last-light"); c.EndFlight(Fly(c, "Parked", LaunchKind.Orbit));
        c.Played("somewhere-to-put-the-kettle", "first-sight"); c.Choose("the-last-window", "empty-the-hut"); c.AdvanceTime(836.5 * Day);
        return c;
    }

    /// <summary>The Visitor waits until Luna stands where it wants her, which takes up to one of her months. The calendar used to name a day in the middle of
    /// that, so in every second career whoever waited for the date woke up when it was over.</summary>
    [Theory] [InlineData(0)] [InlineData(2.2)] [InlineData(4.4)]
    public void TheVisitorNeverComesBeforeTheDateInTheCalendar(double later)
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; c.State.Act = 4; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "first-light", "what-to-say", "past-the-last-light", "somewhere-to-put-the-kettle"); c.EndFlight(Fly(c, "Parked", LaunchKind.Orbit)); c.AdvanceTime(later * Day);
        c.Played("first-sight"); c.Choose("the-last-window", "empty-the-hut"); double due = c.Agenda.Single(a => a.Text.StartsWith("The Visitor")).AtSeconds;
        c.AdvanceTime(due - c.State.TimeSeconds); Assert.DoesNotContain("seen.visitor-passes", c.State.Flags.Keys);
        c.AdvanceTime(9 * Day); Assert.Contains("seen.visitor-gone", c.State.Flags.Keys);
    }

    /// <summary>Nobody waits for a day in one piece. Parked craft used to be integrated fifty times a second when a wait began inside the encounter.</summary>
    [Fact]
    public void AnEncounterCanBeWaitedOutInPieces()
    {
        string eve = Eve().Save(); var whole = Campaign.Load(Content, eve, out _); var pieces = Campaign.Load(Content, eve, out _);
        whole.AdvanceTime(2 * Day); for (int i = 0; i < 16; i++) pieces.AdvanceTime(Day / 8);
        foreach (var c in new[] { whole, pieces }) { Assert.Contains("seen.visitor-gone", c.State.Flags.Keys); Assert.Contains("lost.Luna", c.State.Flags.Keys); }
        Vessel Parked(Campaign c) => Fly(c, "Next", LaunchKind.Pad).Controller.Vessels.Single(v => v.Name == "Parked");
        var (a, b) = (Parked(whole), Parked(pieces)); Assert.Equal(VesselMode.Rails, b.Mode); Assert.Equal(a.Orbit, b.Orbit);
    }

    /// <summary>A world late in a career takes most of a second to open, and the yard used to open it again for every tick of the clock on the wall.</summary>
    [Fact]
    public void WaitingAtTheDeskIsTheSameWithTheWorldLeftOpenBetweenSteps()
    {
        string eve = Eve().Save(); var open = Campaign.Load(Content, eve, out _); var shut = Campaign.Load(Content, eve, out _);
        foreach (double days in new[] { .1, .001, .3, .2, .5, .001, .4, .5 }) { open.AdvanceTime(days * Day); shut.AdvanceTime(days * Day); shut = Campaign.Load(Content, shut.Save(), out _); }
        Assert.Contains("lost.Luna", open.State.Flags.Keys); Assert.Equal(shut.Save(), open.Save());
    }

    /// <summary>Every career that let Luna go ended here: the first launch afterwards asked for the craft that had been going round her.</summary>
    [Fact]
    public void ACraftThatIsLostWithItsMoonDoesNotStandInTheWayOfTheNextLaunch()
    {
        var c = Eve(); var root = JsonNode.Parse(c.State.World!)!; var world = JsonNode.Parse((string)root["simulation"]!)!; var parked = world["Vessels"]!.AsArray().Single(v => (string)v!["Name"]! == "Parked")!;
        parked["Parent"] = "Luna"; parked["Orbit"]!["A"] = 300000; root["simulation"] = world.ToJsonString(); c.State.World = root.ToJsonString();
        var told = new List<string>(); c.Noticed += n => { if (n is { Kind: NoticeKind.Events, Subject: "Parked" }) told.Add(n.Text); };
        c.AdvanceTime(2 * Day); Assert.Contains("lost.Luna", c.State.Flags.Keys); Assert.Empty(c.State.Vessels); Assert.Single(told);
        Assert.Equal(["Next"], Fly(c, "Next", LaunchKind.Pad).Controller.Vessels.Select(v => v.Name));
    }

    /// <summary>A craft whose orbit crosses the ring Luna leaves, as that of the listening post does, holds every step to a hundred ticks. The yard used to write down
    /// the whole world before each of them. These two days took 24 seconds, and take one now.</summary>
    [Fact]
    public void WaitingAmongTheRemainsOfAMoonIsNoSlowerThanItHasToBe()
    {
        var c = Eve(); var root = JsonNode.Parse(c.State.World!)!; var world = JsonNode.Parse((string)root["simulation"]!)!; var parked = world["Vessels"]!.AsArray().Single(v => (string)v!["Name"]! == "Parked")!;
        parked["Orbit"]!["A"] = 3.35e7; parked["Orbit"]!["E"] = .795;
        root["simulation"] = world.ToJsonString(); c.State.World = root.ToJsonString();
        var clock = System.Diagnostics.Stopwatch.StartNew(); c.AdvanceTime(2 * Day); Assert.Contains("lost.Luna", c.State.Flags.Keys); Assert.True(clock.Elapsed.TotalSeconds < 10, $"{clock.Elapsed.TotalSeconds:0} s");
    }

    [Fact]
    public void AFlightLeftInTheMiddleOfAnEncounterCoastsOutOfIt()
    {
        var c = Eve(); var s = Fly(c, "Balcony", LaunchKind.Orbit); while (s.Bodies.NBodyWindows.Count == 0) { s.RequestedWarp = 100; s.Tick(); c.Observe(s); }
        for (int i = 0; i < 20; i++) { s.Tick(); c.Observe(s); }
        Assert.All(s.Controller.Vessels, v => Assert.Equal(VesselMode.Physics, v.Mode)); double radius = s.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Position.Length;
        Assert.Equal(FlightOutcome.LeftInOrbit, c.PreviewEnd(s).Outcome);
        c.EndFlight(s); for (int i = 0; i < 4; i++) c.AdvanceTime(Day / 2);
        Assert.Contains("seen.visitor-gone", c.State.Flags.Keys); s = Fly(c, "Next", LaunchKind.Pad); Assert.Equal(["Balcony", "Next", "Parked"], s.Controller.Vessels.Select(v => v.Name).Order());
        foreach (var v in s.Controller.Vessels.Where(v => v.Name != "Next")) { Assert.Equal(VesselMode.Rails, v.Mode); Assert.InRange(v.Orbit.PeriapsisRadius, radius * .98, radius * 1.02); Assert.InRange(v.Orbit.Eccentricity, 0, .02); }
    }

    /// <summary>Whoever has a craft in the front row goes back to it to watch. The show used to wait for a launch.</summary>
    [Fact]
    public void WhatTheStoryCalledForAlsoBeginsWhenAParkedCraftIsTakenUpAgain()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back", "sideways", "somebody-in-it", "go-back-for-it");
        c.EndFlight(Fly(c, "Balcony", LaunchKind.Orbit)); c.Accept("first-light"); Assert.Null(c.State.Events.Single().StartedAt);
        var s = c.ResumeFlight("Balcony"); Assert.NotNull(c.State.Events.Single().StartedAt); Until(c, s, "seen." + Strike);
        c.EndFlight(s); Assert.Contains("first-light", c.State.Completed.Keys);
    }

    /// <summary>The first career ever played ended here: a craft on its way past Luna has no period, and the save would not take "infinite" for an answer.
    /// The orbit in the book is the one after the last burn, also when the flight ends the moment the engine stops.</summary>
    [Fact]
    public void ACareerCanBeSavedWithACraftThatIsNotComingBack()
    {
        var c = CampaignWorld.Rich(); c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName);
        var s = c.BeginFlight(new(CampaignWorld.Stack("probe-S", "tank-S-long", "vacuum-S"), "Goodbye")); var pilot = new Autopilot(s) { Watch = _ => c.Observe(s) }; s.Stage();
        Assert.True(pilot.Burn(SasMode.Prograde, () => s.Telemetry.Orbit is { Eccentricity: > 1.05 })); double e = s.Telemetry.Orbit!.Eccentricity;
        c.EndFlight(s); var left = c.State.Vessels["Goodbye"].Orbit!.Value; Assert.Equal(e, left.Eccentricity, 3);
        string saved = c.Save(); var back = Campaign.Load(CampaignWorld.Content, saved, out _); Assert.Equal(left, back.State.Vessels["Goodbye"].Orbit); Assert.Equal(saved, back.Save());
        Assert.Equal("Goodbye", back.ResumeFlight("Goodbye").Vessel.Name);
    }
}
