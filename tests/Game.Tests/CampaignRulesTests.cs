using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>Rules that do not need a rocket to be flown well.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignRulesTests
{
    private static readonly string[] Probe = ["command-XS", "tank-XS", "starter-XS"], Capsule = ["command-S", "tank-S", "starter-S"];

    /// <summary>The stand-in world plus one extra pack of content.</summary>
    private static ContentDatabase With(params (string Path, string Text)[] files)
    {
        string root = Directory.CreateTempSubdirectory("spaceprogram-rules-").FullName;
        try
        {
            CampaignWorld.WriteWorld(root);
            foreach (var (path, text) in files.Append(("pack.json", """{ "id": "zz-test", "name": "Test", "version": "1" }""")))
            { string full = Path.Combine(root, "zz-test", path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
            return ContentDatabase.LoadDefault(root);
        }
        finally { Directory.Delete(root, true); }
    }
    private static Campaign With(string missions) => Ready(Campaign.New(With(("missions/test.json", missions))));
    private static Campaign Ready(Campaign c) { c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); return c; }
    private static string Mission(string id, string rest) => $$"""{ "id": "{{id}}", "title": "{{id}}", "giver": "okafor", "briefing": [ "x" ], {{rest}} }""";
    private static FlightSession Orbit(Campaign c, string[]? parts = null, params string[] crew) => Launch(c, CampaignWorld.Stack(parts ?? Capsule), crew);
    private static FlightSession Launch(Campaign c, Game.Core.Vehicles.CraftLoadout craft, params string[] crew)
    { c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName); return c.BeginFlight(new(craft, c.UnusedName("Test"), crew)); }
    private static void Run(Campaign c, FlightSession s, double seconds) { double end = s.Clock.CurrentSeconds + seconds; while (s.Clock.CurrentSeconds < end) { s.Tick(); c.Observe(s); } }

    [Fact]
    public void EveryFlightEventCanBeAnsweredByDialogue() => Assert.All(Campaign.SignalNames.Values, n => Assert.Contains(n, Triggers.Flight));

    [Fact]
    public void ScienceNamesTheGroundLowDownAndTheRegionFromAbove()
    {
        var content = ContentDatabase.LoadDefault(); var luna = content.Get<WorldDefinition>("systems", "sol").Build()["Luna"];
        Assert.Equal(("Dark plain", "Near Side"), Situations.Where(content, luna, Situations.Landed, 15, 0));
        Assert.Equal(("Near Side", "Near Side"), Situations.Where(content, luna, Situations.LowSpace, 15, 0));
        Assert.Equal(("Everywhere", "Everywhere"), Situations.Where(content, luna, Situations.HighSpace, 15, 0));
    }

    // ---- state ------------------------------------------------------------

    [Fact]
    public void ACareerInFullSwingSavesAndLoadsToTheSameBytes()
    {
        var c = CampaignWorld.Rich(7); c.State.Funds = 0.1 + 0.2; c.State.Flags["zeta"] = "é"; c.State.Flags["Alpha"] = "true"; c.State.Funds = 1e6 / 3;
        c.Played("first-hop", "sound-barrier"); c.Accept(c.AvailableMissions.First(m => m.Kind == MissionKind.Contract).Id);
        var s = Orbit(c, Capsule, "rendell"); Run(c, s, 3); c.PerformScience(s, "crew-report"); c.State.Reputation = 100; c.Adopt(c.AvailableStrategies[0].Id); Run(c, s, .2);
        string first = c.Save(s); var again = Campaign.Load(CampaignWorld.Content, first, out var session);
        Assert.Equal(first, again.Save(session)); Assert.Equal(c.State.Funds, again.State.Funds);
        // Both copies must also have the same future, not only the same past.
        Run(c, s, 5); Run(again, session!, 5); c.EndFlight(s); again.EndFlight(session!); c.AdvanceTime(1e6); again.AdvanceTime(1e6);
        Assert.Equal(c.Save(), again.Save());
    }

    [Fact]
    public void AnUnknownSaveVersionIsRefusedInWords()
    {
        string save = CampaignWorld.New().Save(); Assert.Contains("\"version\":1", save);
        var error = Assert.ThrowsAny<Exception>(() => Campaign.Load(CampaignWorld.Content, save.Replace("\"version\":1", "\"version\":99"), out _)); Assert.Contains("99", error.Message);
    }

    [Fact]
    public void TheSeedDecidesWhichContractsAreDealt()
    {
        static string[] Deal(ulong seed) { var c = CampaignWorld.Rich(seed); c.State.Act = 3; c.AdvanceTime(60 * Units.DaySeconds); return c.AvailableMissions.Where(m => m.Kind == MissionKind.Contract).Select(m => $"{m.Id} {m.Title} {m.Reward.Funds} {string.Join('|', m.Objectives.Select(o => o.Text))}").ToArray(); }
        Assert.NotEmpty(Deal(5)); Assert.Equal(Deal(5), Deal(5)); Assert.True(Enumerable.Range(1, 6).Select(s => string.Join('\n', Deal((ulong)s))).Distinct().Count() > 3);
        Assert.All(Deal(5), line => Assert.DoesNotContain("{", line));
    }

    // ---- money ------------------------------------------------------------

    [Fact]
    public void BankruptcyIsRecoverableAndCostsFace()
    {
        var c = CampaignWorld.New(); c.TakeLines(); c.State.Funds = 40; c.State.Reputation = 20;
        Assert.False(c.PlanFlight(new(CampaignWorld.Stack(Probe), "Broke")).CanLaunch); Assert.True(c.CanRequestRelief);
        double granted = c.RequestRelief();
        Assert.Equal(c.Content.Rules.ReliefTo, 40 + granted, 6); Assert.True(c.State.Reputation < 20); Assert.False(c.CanRequestRelief);
        Assert.Contains(c.TakeLines(), l => l.Speaker == "pemberton-ash");
        Assert.Throws<InvalidOperationException>(() => c.RequestRelief());
        Assert.True(c.PlanFlight(new(CampaignWorld.Stack(Probe), "Solvent")).CanLaunch);
        // The floor rises with the programme, so late careers are not stranded either.
        c.State.Act = 4; c.State.Funds = 100; c.RequestRelief(); Assert.Equal(4 * c.Content.Rules.ReliefTo, c.State.Funds, 6);
    }

    [Fact]
    public void AnAdvanceCannotBeCollectedTwice()
    {
        var c = With("[" + Mission("paid", "\"advance\": { \"funds\": 5000 }, \"objectives\": [ { \"type\": \"altitude\", \"min\": 100000 } ]") + "]");
        c.State.Funds = 1000; c.Accept("paid"); Assert.Equal(6000, c.State.Funds);
        c.State.Funds = 200; // spent on a rocket
        Assert.False(c.CanAbandon("paid")); Assert.Throws<InvalidOperationException>(() => c.Abandon("paid"));
        c.State.Funds = 5200; c.Abandon("paid"); Assert.Equal(200, c.State.Funds); c.Accept("paid"); Assert.Equal(5200, c.State.Funds);
    }

    [Fact]
    public void WaitingAroundIsNotABusiness()
    {
        var c = CampaignWorld.New(); double month = c.Content.Rules.MonthDays * Units.DaySeconds, first = c.MonthlyGrant;
        double before = c.State.Funds; c.AdvanceTime(month); Assert.Equal(before + first, c.State.Funds, 6);
        c.AdvanceTime(12 * month); Assert.True(c.MonthlyGrant < first / 2);
    }

    // ---- the universe -----------------------------------------------------

    [Fact]
    public void AMoonThatIsReplacedByItsOwnPiecesIsStillLost()
    {
        const string Events = """
            { "id": "snap", "name": "Snap", "events": [ { "id": "rime-breaks", "trigger": { "type": "atTime", "seconds": 2 }, "effects": [
              { "type": "disrupt", "target": "Rime", "fragments": [ { "name": "Rime Minor", "fraction": 0.4, "direction": [1, 0, 0] } ], "debrisParticles": 60, "seed": 7, "bandHalfWidthFraction": 0.3 } ] } ] }
            """;
        const string Missions = """
            [ { "id": "watch", "title": "Watch", "giver": "okafor", "briefing": [ "x" ], "onAccept": [ { "type": "startEvents", "id": "snap" } ], "objectives": [ { "type": "witness", "event": "rime-breaks" } ] },
              { "id": "visit", "title": "Visit", "giver": "okafor", "briefing": [ "x" ], "objectives": [ { "type": "reach", "body": "Rime" } ] },
              { "id": "too-late", "title": "Too Late", "giver": "okafor", "briefing": [ "x" ], "objectives": [ { "type": "land", "body": "rime" } ] },
              { "id": "piece", "title": "Piece", "giver": "okafor", "briefing": [ "x" ], "objectives": [ { "type": "land", "body": "rime minor" } ] } ]
            """;
        var c = Ready(Campaign.New(With(("missions/test.json", Missions), ("events/snap.json", Events)))); c.Accept("watch"); c.Accept("visit"); Assert.DoesNotContain(c.AvailableMissions, m => m.Id == "piece");
        var s = Orbit(c); int bodies = s.System.Bodies.Count; Run(c, s, 4);
        Assert.Equal(bodies, s.System.Bodies.Count); Assert.DoesNotContain(s.System.Bodies, b => b.Name == "Rime");
        Assert.Contains("watch", c.State.Completed.Keys); Assert.Equal("true", c.State.Flags["lost.Rime"]);
        Assert.DoesNotContain("visit", c.State.Active.Keys); Assert.DoesNotContain(c.AvailableMissions, m => m.Id is "visit" or "too-late");
        Assert.Equal("true", c.State.Flags["found.Rime Minor"]); Assert.Contains(c.AvailableMissions, m => m.Id == "piece");
        // Nobody puts the moon back together between flights.
        c.EndFlight(s); c.AdvanceTime(Units.DaySeconds); s = Orbit(c); Assert.DoesNotContain(s.System.Bodies, b => b.Name == "Rime"); Assert.Contains(s.System.Bodies, b => b.Name == "Rime Minor");
    }

    [Theory, InlineData(false, 1), InlineData(true, 0)]
    public void AFlagRaisedByAMissionReachesTheUniverse(bool deflect, int craters)
    {
        const string Events = """
            { "id": "rock", "name": "Rock", "events": [ { "id": "rock-lands", "unlessFlag": "rock-deflected", "trigger": { "type": "atTime", "seconds": 3 }, "effects": [
              { "type": "addCrater", "target": "Luna", "direction": [ 1, 0, 0 ], "radiusMeters": 900, "depthMeters": 100, "rimHeightMeters": 20 } ] } ] }
            """;
        var c = Ready(Campaign.New(With(("events/rock.json", Events), ("missions/test.json", "[" + Mission("call", "\"onAccept\": [ { \"type\": \"startEvents\", \"id\": \"rock\" } ], \"objectives\": [ { \"type\": \"orbit\", \"minPeriapsis\": 1e9 } ]") + ","
            + Mission("push", "\"onComplete\": [ { \"type\": \"setFlag\", \"name\": \"rock-deflected\" } ], \"objectives\": [ { \"type\": \"altitude\", \"min\": 1000 } ]") + "]"))));
        c.Accept("call"); var s = Orbit(c); Run(c, s, 1); if (deflect) c.Accept("push"); Run(c, s, 5);
        Assert.Equal(craters, s.System["Luna"].Craters.Count); Assert.Equal(craters == 1, c.State.Flags.ContainsKey("seen.rock-lands"));
    }

    // ---- objectives -------------------------------------------------------

    [Fact]
    public void AMetMissionIsNotFailedByItsDeadlineWhileABonusIsOpen()
    {
        var c = With("[" + Mission("late", "\"kind\": \"Contract\", \"deadlineDays\": 0.001, \"objectives\": [ { \"type\": \"altitude\", \"min\": 1000 } ], \"bonus\": [ { \"objective\": { \"type\": \"land\", \"body\": \"Luna\" }, \"reward\": { \"funds\": 1 } } ], \"reward\": { \"funds\": 100 }") + "]");
        c.Accept("late"); var s = Orbit(c); Run(c, s, 1); Assert.True(c.State.Active["late"].Fulfilled);
        Run(c, s, 60); Assert.Contains("late", c.State.Active.Keys); c.EndFlight(s); Assert.Contains("late", c.State.Completed.Keys);
    }

    [Fact]
    public void OneMissionMayCancelAnotherInTheSameInstant()
    {
        string goal = "\"objectives\": [ { \"type\": \"altitude\", \"min\": 1000 } ]";
        var c = With("[" + Mission("a-first", goal + ", \"onComplete\": [ { \"type\": \"cancelMission\", \"id\": \"b-second\" } ]") + "," + Mission("b-second", goal) + "]");
        c.Accept("a-first"); c.Accept("b-second"); var s = Orbit(c); Run(c, s, .1);
        Assert.Contains("a-first", c.State.Completed.Keys); Assert.DoesNotContain("b-second", c.State.Completed.Keys); Assert.Empty(c.State.Active.Keys.Where(k => k == "b-second"));
    }

    [Fact]
    public void SequencesHoldsAndLimitsMeanWhatTheySay()
    {
        var c = With("[" + string.Join(",",
            Mission("ordered", """ "objectives": [ { "type": "sequence", "of": [ { "type": "altitude", "max": 1000 }, { "type": "altitude", "min": 90000 } ] } ] """),
            Mission("held", """ "objectives": [ { "type": "hold", "seconds": 5, "condition": { "type": "altitude", "min": 90000 } } ] """),
            Mission("light", """ "objectives": [ { "type": "altitude", "min": 90000 }, { "type": "limit", "massKg": 10 } ] """),
            Mission("either", """ "objectives": [ { "type": "any", "of": [ { "type": "land", "body": "Luna" }, { "type": "orbit", "body": "Terra", "minPeriapsis": 70000 } ] } ] """),
            Mission("sober", """ "objectives": [ { "type": "altitude", "min": 90000 }, { "type": "never", "condition": { "type": "crew", "min": 1 } } ] """)) + "]");
        foreach (string id in new[] { "ordered", "held", "light", "either", "sober" }) c.Accept(id);
        var s = Orbit(c, Capsule, "rendell"); Run(c, s, 3);
        Assert.Equal(["either"], new[] { "ordered", "held", "light", "either", "sober" }.Where(c.State.Completed.ContainsKey));
        Assert.Equal(ObjectiveState.Waiting, c.Checklist("ordered")[2].State);
        Assert.InRange(c.Checklist("held")[0].Fraction, .5, .7);
        Assert.Contains(c.Checklist("light"), v => v.State == ObjectiveState.Failed);
        Run(c, s, 3); Assert.Contains("held", c.State.Completed.Keys);
        c.EndFlight(s); Assert.All(new[] { "ordered", "light", "sober" }, id => Assert.Contains(id, c.State.Active.Keys));
    }

    [Theory]
    [InlineData("""{ "type": "altitde", "min": 5 }""", "unknown objective type \"altitde\" (did you mean \"altitude\"?)")]
    [InlineData("""{ "type": "altitude", "minimum": 5 }""", "unknown property \"minimum\"")]
    [InlineData("""{ "type": "altitude" }""", "needs \"min\" or \"max\"")]
    [InlineData("""{ "type": "altitude", "min": "high" }""", "\"min\" must be a number, not \"high\"")]
    [InlineData("""{ "type": "altitude", "min": 9, "max": 5 }""", "larger than")]
    [InlineData("""{ "type": "event", "name": "liftof" }""", "did you mean \"liftoff\"")]
    [InlineData("""{ "type": "science", "experiment": "nope" }""", "unknown experiment \"nope\"")]
    [InlineData("""{ "type": "hold", "seconds": 5, "condition": { "type": "sequence", "of": [ { "type": "mach", "min": 1 } ] } }""", "takes time to complete")]
    [InlineData("""{ "type": "all", "of": [ { "type": "mach", "min": 1 }, { "type": "land", "place": { "radius": 5 } } ] }""", "objectives[0].of[1].place")]
    public void AModdersMistakeIsExplainedWithItsFileAndPath(string objective, string expected)
    {
        var content = With(("missions/oops.json", "[" + Mission("oops", $"\"objectives\": [ {objective} ]") + "]")); var campaign = Campaign.New(content);
        Assert.Null(campaign.Find("oops")); Assert.NotNull(campaign.Find("first-hop"));
        var problems = ContentValidation.Run(content).Select(p => p.ToString()).ToArray();
        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal) && p.Contains("oops", StringComparison.Ordinal));
    }

    // ---- science and tech -------------------------------------------------

    [Fact]
    public void RepeatedMeasurementsAreWorthLessAndRadioLosesSome()
    {
        var c = CampaignWorld.Rich(); var s = Launch(c, CampaignWorld.Stock("firefly")); s.Tick(); c.Observe(s);
        double Worth() => c.Experiments(s).First(e => e.Experiment.Id == "temperature").Value;
        double full = Worth(); Assert.True(full > 0);
        var first = c.PerformScience(s, "temperature"); Assert.Equal("Already aboard.", c.Experiments(s).First(e => e.Experiment.Id == "temperature").Blocked);
        double sent = c.Transmit(first.Id); Assert.Equal(full * c.Content.Experiments["temperature"].Transmit, sent, 9);
        double second = Worth(); Assert.True(second < full && second > 0);
        c.Transmit(c.PerformScience(s, "temperature").Id); Assert.True(Worth() < second);
        Assert.Throws<ArgumentException>(() => c.Transmit(first.Id));
    }

    [Fact]
    public void PartsWaitForTheirResearchAndResearchForItsForebears()
    {
        var c = CampaignWorld.New(); c.State.Funds = 1e6; Assert.True(c.IsPartAvailable("starter-XS")); Assert.False(c.IsPartAvailable("heavy-XL"));
        var plan = c.PlanFlight(new(CampaignWorld.Stack("command-XL", "tank-XL", "heavy-XL"), "Too Soon")); Assert.Contains(plan.Problems, p => p.Contains("not been developed", StringComparison.Ordinal));
        var locked = c.Content.Tech.Values.First(t => c.StatusOf(t) == TechStatus.Locked); c.State.Science = 1e6;
        Assert.Throws<InvalidOperationException>(() => c.Unlock(locked.Id));
        while (c.Content.Tech.Values.FirstOrDefault(t => c.StatusOf(t) == TechStatus.Affordable) is { } next) c.Unlock(next.Id);
        Assert.Equal(c.Content.Tech.Count, c.State.Tech.Count); Assert.True(c.IsPartAvailable("heavy-XL"));
    }

    // ---- people -----------------------------------------------------------

    [Fact]
    public void ACrashIsRememberedByNameAndCassAlwaysWalksAway()
    {
        var c = CampaignWorld.Rich(); var mate = c.Candidates.First(); c.Hire(mate.Id);
        var s = Orbit(c, ["command-M", "tank-M", "starter-M"], "rendell", mate.Id); s.Tick(); c.Observe(s);
        var pilot = new TestPilot(c, s); pilot.Burn(() => -pilot.T.Velocity.Normalized(), () => pilot.T.Orbit is { PeriapsisAltitude: < -200000 }); pilot.HandsOff(); s.Controls.Sas = SasMode.Off;
        pilot.Until(() => false, 3000, () => s.RequestedWarp = 10); Assert.False(pilot.Alive); Assert.True(c.State.Flight!.DestroyedAt > 60, $"{c.State.Flight.DestroyedAt}");
        var report = c.EndFlight(s); Assert.Equal(FlightOutcome.Destroyed, report.Entry.Outcome);
        var lost = Assert.Single(c.Memorial); Assert.Equal(mate.Name, lost.Name); Assert.False(string.IsNullOrWhiteSpace(lost.Epitaph)); Assert.DoesNotContain("{", lost.Epitaph);
        Assert.DoesNotContain(c.Roster, m => m.Id == mate.Id); Assert.Equal(CrewStatus.Injured, c.State.Crew["rendell"].Status);
        Assert.Contains("not available", Assert.Single(c.PlanFlight(new(CampaignWorld.Stack(Capsule), "Again", ["rendell"])).Problems));
        c.AdvanceTime(31 * Units.DaySeconds); Assert.Equal(CrewStatus.Ready, c.State.Crew["rendell"].Status);
        Assert.NotEqual(CampaignWorld.New().Compose("wall").Paragraphs, c.Compose("wall").Paragraphs);
    }

    // ---- story ------------------------------------------------------------

    [Fact]
    public void DecisionsLeaveMarksThatTheEpilogueReads()
    {
        string Ending(params (string Mission, string Choice)[] choices)
        {
            var c = CampaignWorld.Rich(); c.State.Act = 4; c.State.Reputation = 400;
            foreach (var (mission, choice) in choices) { c.State.Opened.Add(mission); c.State.Closed.Remove(mission); c.Changed(); c.Settle(); if (!c.State.Active.ContainsKey(mission)) c.Accept(mission); Assert.False(string.IsNullOrWhiteSpace(c.Choose(mission, choice))); }
            // A decision may show only through the flights it leads to.
            foreach (var next in c.Content.Missions.Values.Where(m => c.State.Opened.Contains(m.Id) && m.Root is not null).ToArray())
            { c.Accept(next.Id); var s = Orbit(c); s.Tick(); c.Observe(s); c.MarkFulfilled(next.Id); c.EndFlight(s); }
            return string.Join("\n", c.Compose("epilogue").Paragraphs.Select(p => p.Text));
        }
        foreach (var decision in CampaignWorld.New().Content.Missions.Values.Where(m => m.Choices.Count > 0))
        {
            var endings = decision.Choices.Select(o => Ending((decision.Id, o.Id))).ToArray();
            Assert.True(endings.Distinct().Count() == endings.Length, $"{decision.Id} does not change the ending");
        }
    }

    [Fact]
    public void ImportantLinesPlayOnceAndChatterKeepsItsDistance()
    {
        var c = CampaignWorld.Rich(); c.TakeLines(); var s = Orbit(c); var heard = new List<(double At, DialogueLine Line)>();
        for (int i = 0; i < 50 * 1200; i++) { s.Tick(); c.Observe(s); foreach (var line in c.TakeLines()) heard.Add((c.State.PlayedSeconds, line)); }
        Assert.InRange(heard.Count, 4, 30); // twenty minutes of coasting
        var once = c.Content.Dialogue.Where(d => d.Once).Select(d => d.Id).ToHashSet();
        Assert.All(heard.GroupBy(h => h.Line.DialogueId).Where(g => once.Contains(g.Key)), g => Assert.Single(g.Select(h => h.At).Distinct()));
        var starts = heard.Where(h => h.Line.Priority < 2).Select(h => h.At).Distinct().ToArray();
        Assert.All(starts.Zip(starts.Skip(1)), p => Assert.True(p.Second - p.First > 5));
    }

    [Fact]
    public void WatchingAFlightCostsNextToNothing()
    {
        var c = CampaignWorld.Rich(); c.State.Act = 3; c.Played(c.Content.Missions.Values.Where(m => m.Act < 3 && m.Choices.Count == 0).Select(m => m.Id).ToArray());
        foreach (var m in c.AvailableMissions.ToArray()) if (c.AvailableMissions.Any(a => a.Id == m.Id)) c.Accept(m.Id);
        Assert.True(c.State.Active.Count >= 5, string.Join(", ", c.State.Active.Keys)); var s = Orbit(c); for (int i = 0; i < 200; i++) { s.Tick(); c.Observe(s); }
        long before = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 1000; i++) c.Observe(s);
        Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - before) / 1000.0, 0, 6000);
    }
}
