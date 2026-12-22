using System;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>What happens while nobody is flying: dates, bills, and a universe that does not wait.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignOfficeTests
{
    private const double Day = Units.DaySeconds;
    /// <summary>A comet that takes Luna on day 40 unless somebody rings a bell.</summary>
    private const string Doom = """
        { "id": "doom", "name": "Doom", "headlines": { "luna-goes": { "text": "Luna is gone." } }, "events": [
          { "id": "doom-called", "trigger": { "type": "atTime", "seconds": 0 }, "effects": [ { "type": "addCrater", "target": "Terra", "direction": [ 1, 0, 0 ], "radiusMeters": 900, "depthMeters": 100, "rimHeightMeters": 20 } ] },
          { "id": "luna-goes", "unlessFlag": "bell-rung", "trigger": { "type": "atTime", "seconds": 864000 }, "effects": [ { "type": "removeBody", "target": "Luna" } ] },
          { "id": "doom-over", "trigger": { "type": "atTime", "seconds": 885600 }, "effects": [ { "type": "addCrater", "target": "Terra", "direction": [ 0, 0, 1 ], "radiusMeters": 900, "depthMeters": 100, "rimHeightMeters": 20 } ] } ] }
        """;
    private static string Mission(string id, string rest) => $$"""{ "id": "{{id}}", "title": "{{id}}", "giver": "okafor", "briefing": [ "x" ], {{rest}} }""";
    private const string Far = "\"objectives\": [ { \"type\": \"orbit\", \"minPeriapsis\": 1e9 } ]";
    private static Campaign With(string missions, params (string, string)[] more)
    {
        var c = Campaign.New(CampaignWorld.With([("missions/test.json", "[" + missions + "]"), ("events/doom.json", Doom), .. more]));
        c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); return c;
    }
    private static FlightSession Launch(Campaign c, params string[] crew)
    { c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName); return c.BeginFlight(new(CampaignWorld.Stack("command-S", "tank-S", "starter-S"), c.UnusedName("Test"), crew)); }
    private static void Hop(Campaign c) { var s = Launch(c); s.Tick(); c.Observe(s); c.EndFlight(s); }
    private static readonly string Call = Mission("call", Far + ", \"onAccept\": [ { \"type\": \"startEventsNow\", \"id\": \"doom\" }, { \"type\": \"markDate\", \"id\": \"doom\", \"name\": \"The end of Luna\", \"amount\": 40 } ]");

    // ---- the universe does not wait ----------------------------------------

    [Fact]
    public void WhatIsDueHappensOnItsDateWithNobodyFlying()
    {
        var c = With(Call + "," + Mission("visit", "\"objectives\": [ { \"type\": \"land\", \"body\": \"Luna\" } ]") + "," + Mission("after", Far + ", \"completeWhen\": { \"flags\": { \"seen.doom-over\": true } }"));
        Hop(c); c.Accept("call"); c.Accept("visit"); c.Accept("after"); var heard = new System.Collections.Generic.List<CampaignNotice>(); c.Noticed += heard.Add;
        c.AdvanceTime(39 * Day); Assert.Equal("true", c.State.Flags["seen.doom-called"]); Assert.DoesNotContain("lost.Luna", c.State.Flags.Keys); Assert.Contains("visit", c.State.Active.Keys);
        string save = c.Save(); Assert.Equal(save, Campaign.Load(c.Content.Database, save, out _).Save());
        c.AdvanceTime(2 * Day); Assert.Equal("true", c.State.Flags["lost.Luna"]); Assert.DoesNotContain("visit", c.State.Active.Keys);
        Assert.Contains(heard, n => n is { Kind: NoticeKind.Events, Text: "Luna is gone." }); Assert.Contains("after", c.State.Completed.Keys);
        var s = Launch(c); Assert.DoesNotContain(s.System.Bodies, b => b.Name == "Luna"); Assert.Equal(2, s.System["Terra"].Craters.Count);
    }

    [Fact]
    public void AWarningGivenAtTheDeskIsHeardInTime()
    {
        var c = With(Call + "," + Mission("bell", "\"choices\": [ { \"id\": \"ring\", \"label\": \"Ring\", \"text\": \"x\", \"result\": \"x\", \"actions\": [ { \"type\": \"setFlag\", \"name\": \"bell-rung\" } ] } ]"));
        Hop(c); c.Accept("call"); c.Accept("bell"); c.AdvanceTime(39 * Day); c.Choose("bell", "ring"); c.AdvanceTime(5 * Day);
        Assert.DoesNotContain("lost.Luna", c.State.Flags.Keys); Assert.Equal("true", c.State.Flags["seen.doom-over"]);
    }

    [Fact]
    public void ACraftElsewhereSitsOutTheWaitUnchanged()
    {
        var c = With(Call); var s = Launch(c, "rendell"); s.Tick(); c.Observe(s); c.EndFlight(s); string name = c.State.Vessels.Keys.Single();
        var left = c.State.Vessels[name]; Assert.Equal(CrewStatus.Away, c.State.Crew["rendell"].Status);
        c.Accept("call"); c.AdvanceTime(41 * Day); Assert.Equal("Terra", c.State.Vessels[name].Body); Assert.Equal(CrewStatus.Away, c.State.Crew["rendell"].Status);
        Assert.Equal(left.Orbit, c.State.Vessels[name].Orbit);
    }

    // ---- dates --------------------------------------------------------------

    [Fact]
    public void DatedMissionsOpenAndCloseByTheEventsTheyAreAbout()
    {
        string dated(string id, string rest) => Mission(id, Far + ", \"clock\": \"doom\", " + rest);
        var c = With(string.Join(",", Call, dated("machine", "\"opensDays\": 10, \"deadlineDays\": 30, \"cost\": 5000, \"onFail\": [ { \"type\": \"setFlag\", \"name\": \"too-late\" } ]"),
            dated("taken", "\"deadlineDays\": 20, \"onFail\": [ { \"type\": \"setFlag\", \"name\": \"dropped\" } ]"), dated("prompt", "\"opensDays\": 12, \"autoAccept\": true, \"summary\": \"s\"")));
        Assert.DoesNotContain(c.AvailableMissions, m => m.Id is "machine"); Hop(c); c.Accept("call"); double zero = c.State.TimeSeconds;
        var opening = Assert.Single(c.Agenda, e => e is { Kind: AgendaKind.Opening, Subject: "machine" }); Assert.Equal(10 * Day, opening.AtSeconds - zero, 3);
        Assert.Contains(c.Agenda, e => e is { Kind: AgendaKind.Story, Subject: "doom", Text: "The end of Luna" }); Assert.Equal(c.Agenda.OrderBy(e => e.AtSeconds), c.Agenda);
        c.AdvanceTime(5 * Day); c.Accept("taken"); Assert.Equal(20 * Day, c.State.Active["taken"].DeadlineAt!.Value - zero, 3);
        c.AdvanceTime(6 * Day); Assert.Contains(c.AvailableMissions, m => m.Id == "machine"); c.AdvanceTime(2 * Day); Assert.Contains("prompt", c.State.Active.Keys); Assert.Equal(12 * Day, c.State.Active["prompt"].AcceptedAt - zero, 3);
        double before = c.State.Funds; c.State.Funds = 4999; Assert.False(c.CanAccept("machine")); Assert.Throws<InvalidOperationException>(() => c.Accept("machine")); c.State.Funds = before;
        c.AdvanceTime(10 * Day); Assert.Equal("true", c.State.Flags["dropped"]); Assert.DoesNotContain("too-late", c.State.Flags.Keys);
        c.AdvanceTime(10 * Day); Assert.Equal("true", c.State.Flags["too-late"]); Assert.DoesNotContain(c.AvailableMissions, m => m.Id is "machine" or "taken");
        Assert.Throws<InvalidOperationException>(() => c.Abandon("taken"));
    }

    [Fact]
    public void AMissionWePayForIsPaidOnceAndFinished()
    {
        var c = With(Mission("dear", Far + ", \"cost\": 5000, \"advance\": { \"funds\": 1000 }")); double before = c.State.Funds;
        c.Accept("dear"); Assert.Equal(before - 4000, c.State.Funds); Assert.False(c.CanAbandon("dear")); Assert.Throws<InvalidOperationException>(() => c.Abandon("dear"));
    }

    [Fact]
    public void ActionsMayDependOnTheMoment()
    {
        var c = With(Call + "," + Mission("goal", "\"objectives\": [ { \"type\": \"altitude\", \"min\": 1000 } ], \"bonus\": [ { \"objective\": { \"type\": \"altitude\", \"min\": 2000 }, \"reward\": { \"funds\": 1 } } ], "
            + "\"onComplete\": [ { \"type\": \"setFlag\", \"name\": \"early\", \"when\": { \"min\": { \"until.doom\": 20 } } }, { \"type\": \"setFlag\", \"name\": \"late\", \"when\": { \"max\": { \"until.doom\": 20 } } }, { \"type\": \"setFlag\", \"name\": \"thorough\", \"when\": { \"min\": { \"magnitude\": 1 } } } ]"));
        Hop(c); c.Accept("call"); c.AdvanceTime(25 * Day); c.Accept("goal"); Hop(c);
        Assert.Contains("goal", c.State.Completed.Keys); Assert.DoesNotContain("early", c.State.Flags.Keys); Assert.Equal("true", c.State.Flags["late"]); Assert.Equal("true", c.State.Flags["thorough"]);
    }

    // ---- standing works ------------------------------------------------------

    private const string Works = """
        [ { "id": "lamp", "name": "Lamp", "description": "x", "cost": 1000, "upkeep": 300, "yield": { "science": 10 }, "craftCost": 0.5, "order": 1 },
          { "id": "hut", "name": "Hut", "description": "x", "cost": 0, "upkeep": 500, "body": "Luna", "locked": "Nobody lives there.", "when": { "visited": [ "Luna" ] }, "order": 2 },
          { "id": "secret", "name": "Secret", "description": "x", "when": { "visited": [ "Rust" ] } } ]
        """;

    [Fact]
    public void AFacilityIsBuiltOncePaidMonthlyAndGoesDarkBeforeAnyoneGoesIntoDebt()
    {
        var c = With(Call, ("facilities/works.json", Works)); var craft = CampaignWorld.Stack("command-S", "tank-S", "starter-S"); double price = c.CostOf(craft), month = c.Content.Rules.MonthDays * Day;
        Assert.DoesNotContain(c.Facilities, f => f.Definition.Id == "secret"); Assert.Equal((FacilityStatus.Locked, "Nobody lives there."), c.Facilities.Where(f => f.Definition.Id == "hut").Select(f => (f.Status, f.Blocked)).Single());
        Assert.Throws<InvalidOperationException>(() => c.OpenFacility("hut"));
        double funds = c.State.Funds; c.OpenFacility("lamp"); Assert.Equal(funds - 1300, c.State.Funds); Assert.Equal(300, c.MonthlyUpkeep); Assert.InRange(c.CostOf(craft), price * .5 - 1, price * .5 + 1);
        double science = c.State.Science; funds = c.State.Funds + c.MonthlyGrant - 300; c.AdvanceTime(month); Assert.Equal(funds, c.State.Funds, 6); Assert.Equal(science + 10, c.State.Science, 6);
        c.State.Funds = 0; c.State.Reputation = 0; c.State.QuietMonths = 99; Assert.Equal(30, c.MonthlyUpkeep); c.State.QuietMonths = 0;
        c.CloseFacility("lamp"); Assert.Equal(0, c.MonthlyUpkeep); c.State.Funds = 400; c.OpenFacility("lamp"); Assert.Equal(100, c.State.Funds);   // built already
        c.State.Visited.Add("Luna"); c.State.Funds = 600; c.OpenFacility("hut"); Assert.Equal(100, c.State.Funds);
        c.State.QuietMonths = 6; c.State.Funds = -c.MonthlyGrant + 35; c.State.Funds = Math.Max(0, c.State.Funds); double left = c.State.Funds + c.MonthlyGrant;
        c.AdvanceTime(month); Assert.True(c.State.Funds >= 0); Assert.InRange(c.State.Funds, left - 81, left);
    }

    [Fact]
    public void WhatStandsOnAMoonIsLostWithIt()
    {
        var c = With(Call, ("facilities/works.json", Works)); Hop(c); c.State.Visited.Add("Luna"); c.OpenFacility("hut"); c.Accept("call"); c.AdvanceTime(41 * Day);
        Assert.DoesNotContain("hut", c.State.Facilities.Keys); Assert.Equal(FacilityStatus.Locked, c.Facilities.Single(f => f.Definition.Id == "hut").Status);
    }

    [Fact]
    public void TheTreasuryTakesItsChangeOnceAYearAndSaysSoFirst()
    {
        var c = CampaignWorld.New(); var rules = c.Content.Rules; double month = rules.MonthDays * Day; Assert.True(rules.YearMonths > 1 && double.IsFinite(rules.CarryOver));
        c.AdvanceTime((rules.YearMonths - 1) * month + 1); c.State.Funds = c.CarryOver + 50000;
        var end = Assert.Single(c.Agenda, e => e.Kind == AgendaKind.YearEnd); Assert.Equal(c.State.NextGrantAt, end.AtSeconds); Assert.Equal(-50000 * rules.Reclaim, end.Amount, 6);
        double expected = c.CarryOver + (50000 + c.MonthlyGrant) * (1 - rules.Reclaim); c.AdvanceTime(month); Assert.InRange(c.State.Funds, expected - 1, expected + 1);
        c.State.Funds = c.CarryOver - 1; Assert.Equal(0, c.Reclaimed);
        c.TakeLines(); c.AdvanceTime((rules.YearMonths - 1) * month); Assert.True(c.State.Funds >= c.CarryOver - 1);
        c.State.Funds = c.CarryOver + 50000; c.State.Months = rules.YearMonths - 2; c.AdvanceTime(month); Assert.Contains(c.TakeLines(), l => l.Speaker == "pemberton-ash" && l.Text.Contains("next month", StringComparison.Ordinal) || l.Text.Contains("in a month", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryWreckTeachesALittleLessThanTheLast()
    {
        var c = CampaignWorld.New(); var rules = c.Content.Rules; c.Played("first-hop"); Assert.True(rules.WreckScience > 0); c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Descent, o.VesselName); c.State.Funds = 1e5;
        double Lose() { var s = c.BeginFlight(new(CampaignWorld.Stock("firefly"), c.UnusedName("Brick"))); s.Tick(); c.Observe(s); double before = c.State.Science; var report = c.EndFlight(s); Assert.Equal(report.Lessons, c.State.Science - before, 9); return report.Lessons; }
        Assert.Equal(rules.WreckScience, Lose(), 9); Assert.Equal(rules.WreckScience * rules.WreckRepeat, Lose(), 9);
        for (int i = 0; i < 30; i++) c.State.Count("vesselsLost"); Assert.Equal(0, Lose());
    }
}
