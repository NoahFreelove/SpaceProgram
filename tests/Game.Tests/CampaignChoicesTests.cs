using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;

namespace Game.Tests;

/// <summary>What is decided on one day has to show on another: other words, other terms, and craft that go on by themselves.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignChoicesTests
{
    private const string Ladder = """
        [ { "id": "ladder", "title": "Ladder", "giver": "varga", "briefing": [ "One ladder." ], "choices": [
            { "id": "shelf", "label": "Shelf", "text": "x", "when": { "min": { "science": 30 } }, "result": "x", "actions": [ { "type": "addScience", "amount": -30 }, { "type": "setFlag", "name": "ladder", "value": "shelf" } ] },
            { "id": "paint", "label": "Paint", "text": "x", "result": "x", "actions": [ { "type": "setFlag", "name": "ladder", "value": "paint" } ] } ] },
          { "id": "field", "title": "Field", "giver": "halloran", "briefing": [ "First.", "Second." ], "summary": "Plain", "reward": { "funds": 100 }, "advance": { "funds": 5 },
            "objectives": [ { "type": "orbit", "body": "Terra" } ],
            "bonus": [ { "objective": { "type": "limit", "cost": 1e9 }, "reward": { "funds": 1 }, "actions": [ { "type": "setFlag", "name": "thrifty" } ] },
                       { "objective": { "type": "limit", "cost": 1 }, "reward": { "funds": 1 }, "actions": [ { "type": "setFlag", "name": "free" } ] } ],
            "onComplete": [ { "type": "setFlag", "name": "both", "when": { "flags": { "thrifty": true } } } ],
            "variants": [ { "when": { "flags": { "ladder": "shelf" } }, "also": [ "Third." ], "reward": { "funds": 900 }, "debrief": [ "Better." ] },
                          { "when": { "flags": { "ladder": "paint" } }, "briefing": [ "Other." ], "summary": "Painted" } ] } ]
        """;
    private static Campaign With(string missions)
    { var c = Campaign.New(CampaignWorld.With(("missions/test.json", missions))); c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); return c; }
    private static FlightSession Orbit(Campaign c, Game.Core.Vehicles.CraftLoadout craft, params string[] crew)
    { c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName); return c.BeginFlight(new(craft, c.UnusedName("Test"), crew)); }
    private static void Run(Campaign c, FlightSession s, int ticks) { for (int i = 0; i < ticks; i++) { s.Tick(); c.Observe(s); } }

    [Fact]
    public void AMissionHasOtherWordsAndOtherTermsAfterADecision()
    {
        var plain = With(Ladder); Assert.Equal(["First.", "Second."], plain.Find("field")!.Briefing); Assert.Equal(100, plain.Find("field")!.Reward.Funds);
        var painted = With(Ladder); painted.Accept("ladder"); painted.Choose("ladder", "paint"); var m = painted.AvailableMissions.First(a => a.Id == "field");
        Assert.Equal(["Other."], m.Briefing); Assert.Equal("Painted", m.Summary); Assert.Equal(100, m.Reward.Funds);

        var c = With(Ladder); c.State.Science = 100; c.Accept("ladder"); c.Choose("ladder", "shelf"); m = c.Find("field")!; Assert.Equal(["First.", "Second.", "Third."], m.Briefing); Assert.Equal("Plain", m.Summary);
        c.Accept("field"); var s = Orbit(c, CampaignWorld.Stock("postcard")); Run(c, s, 100); c.EndFlight(s);
        Assert.Equal(901, c.State.Completed["field"].Paid.Funds); Assert.Equal(["Better."], c.Find("field")!.Debrief);
        // Only the bonus that was met has consequences, and the mission's own can already see them.
        Assert.Equal("true", c.State.Flag("thrifty")); Assert.Equal("true", c.State.Flag("both")); Assert.NotEqual("true", c.State.Flag("free"));
    }

    [Fact]
    public void ScienceSpentOnAnAnswerIsTakenExactlyAndOnlyIfItIsThere()
    {
        var c = With(Ladder); c.State.Science = 29; c.Accept("ladder"); var shelf = c.Find("ladder")!.Choices[0]; Assert.False(c.IsOpen(shelf)); Assert.Throws<System.InvalidOperationException>(() => c.Choose("ladder", "shelf"));
        c.State.Science = 100; double earned = c.State.Statistics.GetValueOrDefault("scienceEarned"); c.State.Strategies.Add(c.Content.Strategies.Values.OrderByDescending(p => p.Science).First().Id);
        c.Choose("ladder", "shelf"); Assert.Equal(70, c.State.Science); Assert.Equal(earned, c.State.Statistics.GetValueOrDefault("scienceEarned"));
    }

    [Fact]
    public void AVariantNeedsACondition()
    {
        var problems = ContentValidation.Run(CampaignWorld.With(("missions/test.json", """{ "id": "odd", "title": "Odd", "giver": "varga", "briefing": [ "x" ], "objectives": [ { "type": "return" } ], "variants": [ { "summary": "always" } ] }""")));
        Assert.Contains(problems, i => i.Message.Contains("variants[0]", System.StringComparison.Ordinal));
    }

    [Fact]
    public void ASmallMoonIsReachedWithoutFallingUnderItsSpell()
    {
        // The craft is in low orbit of Terra and well outside Luna's own neighbourhood, whose edge is all that the last of the three asks for.
        double away = CampaignWorld.Content.Get<WorldDefinition>("systems", "sol").Build()["Luna"].Orbit!.Value.SemiMajorAxis;
        var c = With($$"""
            [ { "id": "near", "title": "Near", "giver": "varga", "briefing": [ "x" ], "objectives": [ { "type": "reach", "body": "Luna", "within": {{1.3 * away:0}} } ] },
            { "id": "nearer", "title": "Nearer", "giver": "varga", "briefing": [ "x" ], "objectives": [ { "type": "reach", "body": "Luna", "within": {{.6 * away:0}} } ] },
            { "id": "at", "title": "At", "giver": "varga", "briefing": [ "x" ], "objectives": [ { "type": "reach", "body": "Luna" } ] } ]
            """);
        c.Accept("near"); c.Accept("nearer"); c.Accept("at"); var s = Orbit(c, CampaignWorld.Stock("postcard")); Run(c, s, 10);
        Assert.Contains("near", c.State.Completed.Keys); Assert.DoesNotContain("nearer", c.State.Completed.Keys); Assert.DoesNotContain("at", c.State.Completed.Keys);
        Assert.NotEqual("", c.Checklist("nearer")[0].Reading);
    }

    [Fact]
    public void WhatIsLetGoAndCanFlyIsACraftOfOurs()
    {
        var c = CampaignWorld.Rich(); var s = Orbit(c, CampaignWorld.Stock("plumb-line")); Run(c, s, 10); string whole = s.Active.VesselName;
        while (!s.Crafts.Any(f => f != s.Active && !f.IsDebris)) { s.Stage(); Run(c, s, 50); }
        var ship = s.Crafts.First(f => f != s.Active && !f.IsDebris); var line = c.State.Vessels[ship.VesselName]; Assert.Equal("Terra", line.Body); Assert.Contains("Terra", line.Flight.Bodies); Assert.True(line.Cost > 1000);
        // The controls go over and back, and each keeps its own history.
        Assert.True(s.SwitchTo(ship.VesselName)); Run(c, s, 10); Assert.Equal(ship.VesselName, c.State.Flight!.Vessel); Assert.Contains(whole, c.State.Vessels.Keys);
        Assert.True(s.SwitchTo(whole)); Run(c, s, 10); Assert.Equal(whole, c.State.Flight!.Vessel);
        string saved = c.Save(s); var again = Campaign.Load(CampaignWorld.Content, saved, out var session); Assert.Equal(saved, again.Save(session));
        c.EndFlight(s); Assert.Contains(ship.VesselName, c.State.Vessels.Keys); Assert.Contains(whole, c.State.Vessels.Keys);
        var back = c.ResumeFlight(ship.VesselName); Run(c, back, 10); Assert.Equal(ship.VesselName, back.Active.VesselName); Assert.True(back.Telemetry.TotalDeltaV > 1000);
    }

    [Fact]
    public void ASetAboutAMoonThatIsGoneIsLetGoQuietly()
    {
        var c = CampaignWorld.Rich(); c.State.Act = 4; c.EndFlight(Orbit(c, CampaignWorld.Stock("postcard")));
        c.State.World = c.State.World!.Replace("\\u0022Luna\\u0022", "\\u0022Elsewhere\\u0022").Replace("\\\"Luna\\\"", "\\\"Elsewhere\\\"");
        c.State.Events.Add(new("moths", c.State.TimeSeconds, true)); c.AdvanceTime(3 * Units.DaySeconds);
        Assert.NotNull(c.State.Events.First(e => e.Id == "moths").StartedAt); Assert.NotEqual("true", c.State.Flag("seen.moth-1"));
    }
}
