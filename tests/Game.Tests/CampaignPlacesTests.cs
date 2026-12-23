using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>A career that has reached another system: two worlds, two clocks, and neither knows anything of the other.</summary>
public sealed class CampaignPlacesTests
{
    private const double Day = 21600;
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private static WorldDefinition Kitchen => Content.Get<WorldDefinition>("systems", "kitchen");
    private static Game.Core.Vehicles.CraftLoadout Craft(Campaign c) => c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", "switchboard"));

    /// <summary>A career in full swing: work taken on, something built on another world, a craft of ours in orbit and a rock on its way.</summary>
    private static Campaign Busy()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back", "sideways", "somebody-in-it", "go-back-for-it"); c.Accept("first-light");
        c.State.Facilities["the-hut"] = true;
        c.EndFlight(InOrbit(c, "Left at home")); c.TakeLines(); return c;
    }

    /// <summary>The same career in the middle of a flight that takes place somewhere else.</summary>
    private static Campaign Elsewhere(Campaign c, WorldDefinition where, LaunchKind kind, out FlightSession flight)
    {
        flight = new(Content, where, Craft(c), kind, "Away"); var save = JsonNode.Parse(c.Save())!;
        save["flight"] = new JsonObject { ["vessel"] = "Away", ["startedAt"] = 0, ["clockAtStart"] = flight.Clock.CurrentSeconds }; save["session"] = flight.Save();
        var away = Campaign.Load(Content, save.ToJsonString(), out var loaded); flight = loaded!; return away;
    }

    [Theory, InlineData(LaunchKind.Orbit), InlineData(LaunchKind.Descent)]
    public void AFlightInAnotherSystemIsNoNewsAtHome(LaunchKind kind)
    {
        var home = Busy(); var before = JsonNode.Parse(home.Save())!; double from = home.State.TimeSeconds; var c = Elsewhere(home, Kitchen, kind, out var s); int news = 0; c.Noticed += _ => news++;
        for (int i = 0; i < 2000; i++) { s.RequestedWarp = 10; s.Tick(); c.Observe(s); }
        Assert.DoesNotContain(c.State.Flags.Keys, k => k.StartsWith("lost.", StringComparison.Ordinal) || k == "stranded");
        c.EndFlight(s); Assert.Empty(c.TakeLines()); Assert.Equal(0, news); Assert.Equal(from, c.State.TimeSeconds);
        // Everything that is said of home is as it was: what is lost, what is built, what is being worked on, who is out there, and the world itself.
        var after = JsonNode.Parse(c.Save())!; foreach (string of in new[] { "timeSeconds", "funds", "science", "reputation", "random", "flags", "facilities", "active", "contracts", "completed", "vessels", "visited", "collected", "statistics", "events", "world", "worldAt", "quietMonths", "nextGrantAt" })
            Assert.True(JsonNode.DeepEquals(before[of], after[of]), of);
        c.AdvanceTime(3 * Day); Assert.DoesNotContain(c.State.Flags.Keys, k => k.StartsWith("lost.", StringComparison.Ordinal) || k == "stranded"); Assert.Contains("Left at home", c.State.Vessels.Keys);
        Assert.Contains(c.BeginFlight(new(Craft(c), "Next")).System.Bodies, b => b.Name == "Terra");
    }

    // ---- there and back ---------------------------------------------------

    /// <summary>In from far outside, 2.8 km/s when nothing pulls yet, 1.1e11 m away.</summary>
    private static Arrival FromOutside(WorldDefinition where, double at = 4e6) => new(where.Id, OpenPath.Inbound(where.Build().Root.GravitationalParameter, new(.6, .1, -.7), 2800, 2e10, Vec3d.UnitY, 1.1e11), at);
    private static FlightSession InOrbit(Campaign c, string name) { c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site); var s = c.BeginFlight(new(Craft(c), name)); for (int i = 0; i < 50; i++) { s.Tick(); c.Observe(s); } return s; }
    private static void Coast(Campaign c, FlightSession s, int ticks, long warp = 100) { for (int i = 0; i < ticks; i++) { s.RequestedWarp = warp; s.Tick(); c.Observe(s); } s.RequestedWarp = 1; }
    private static string Whereabouts(FlightSession s) { var at = s.Vessel.ParentRelativeState(s.Clock.CurrentSeconds); return $"{s.Clock.TickCount} {s.Vessel.Parent.Name} {at.Position} {at.Velocity} {s.Vessel.Orientation} {s.Vessel.MassKg:R}"; }

    [Fact]
    public void ACraftComesInFromOutsideAsItLeft()
    {
        var c = Busy(); var s = InOrbit(c, "Away"); s.Controls.Throttle = 1; s.Stage(); Coast(c, s, 100, 1); s.Controls.Throttle = 0; Coast(c, s, 5, 1); double mass = s.Vessel.MassKg, burnt = s.Active.Loadout.FuelKg, cost = c.State.Flight!.Cost;
        Assert.Null(c.PlaceOf("Away")); var before = JsonNode.Parse(c.Save(s))!; double date = c.State.TimeSeconds; var arrival = FromOutside(Kitchen); var report = c.Cross(s, arrival);
        Assert.Equal(FlightOutcome.LeftInOrbit, report.Entry.Outcome); Assert.False(c.InFlight); Assert.Equal(date, c.State.TimeSeconds); Assert.Equal("kitchen", c.PlaceOf("Away")); Assert.DoesNotContain("Away", c.State.Vessels.Keys); Assert.True(JsonNode.DeepEquals(before["flags"], JsonNode.Parse(c.Save())!["flags"]));
        // Nobody can use its name again, and the rest of what is out there stays where it is.
        Assert.Contains(c.PlanFlight(new(Craft(c), "Away")).Problems, p => p.Contains("already")); Assert.Contains("Left at home", c.State.Vessels.Keys); Assert.DoesNotContain(JsonNode.Parse(c.State.World!)!["crafts"]!.AsArray(), v => (string?)v!["vesselName"] == "Away"); Assert.DoesNotContain("\\u0022Name\\u0022:\\u0022Away\\u0022", c.State.World);

        c = Campaign.Load(Content, c.Save(), out var none); Assert.Null(none); s = c.ResumeFlight("Away"); double now = s.Clock.CurrentSeconds;
        Assert.Equal(arrival.AtSeconds, now, 6); Assert.Equal(0, s.MissionSeconds); Assert.Equal(mass, s.Vessel.MassKg); Assert.Equal(burnt, s.Active.Loadout.FuelKg); Assert.Equal(cost, c.State.Flight!.Cost); Assert.Equal("The Kitchen", s.Vessel.Parent.Name); Assert.Contains(s.System.Bodies, b => b.Name == "Tureen");
        var at = s.Vessel.ParentRelativeState(now); Assert.True((at.Position - arrival.Coming.Position).Length < 1e-9 * at.Position.Length); Assert.True((at.Velocity - arrival.Coming.Velocity).Length < 1e-9 * at.Velocity.Length);
        // The worlds stand where they would on that day whoever looks, and the days there are counted from the arrival.
        var day = Kitchen.Build(); foreach (var body in s.System.Bodies) Assert.Equal(day[body.Name].AbsoluteState(now), body.AbsoluteState(now));
        Coast(c, s, 300, 10000); Assert.True(s.MissionSeconds > 20000); Assert.Equal(s.MissionSeconds, c.State.Places["kitchen"].TimeSeconds, 6); Assert.Equal(date, c.State.TimeSeconds); Assert.True(s.Vessel.ParentRelativeState(s.Clock.CurrentSeconds).Position.Length < 1.1e11);
    }

    /// <summary>Somebody who goes home in the middle, lets a year go by there, flies something else and comes back finds the same flight as somebody who stayed.</summary>
    [Fact]
    public void GoingHomeInBetweenChangesNothing()
    {
        string save; { var c = Busy(); c.Cross(InOrbit(c, "Away"), FromOutside(Kitchen)); save = c.Save(); }
        string Fly(bool restless)
        {
            var c = Campaign.Load(Content, save, out _); var s = c.ResumeFlight("Away"); Coast(c, s, 200, 1000); string text = c.Save(s); c = Campaign.Load(Content, text, out s); Assert.Equal(text, c.Save(s)); if (!restless) { Coast(c, s!, 400, 1000); return Whereabouts(s!); }
            // Here it goes past the two suns too slowly for an open path round them, and is not lost for that.
            Assert.True(s!.Telemetry.Orbit is { Eccentricity: < 1 } o && o.ApoapsisAltitude > s.Vessel.Parent.SoiRadius);
            Assert.Equal(FlightOutcome.LeftInOrbit, c.EndFlight(s!).Entry.Outcome); Assert.Single(c.State.Places["kitchen"].Log); double date = c.State.TimeSeconds;
            c.AdvanceTime(400 * Day); var other = c.ResumeFlight("Left at home"); Coast(c, other, 200); c.EndFlight(other); c.EndFlight(InOrbit(c, "Another")); Assert.True(c.State.TimeSeconds > date + 400 * Day);
            Assert.Equal(200 * 1000 * FlightSession.TickSeconds, c.State.Places["kitchen"].TimeSeconds, 3); Assert.DoesNotContain(c.State.Flags.Keys, k => k.StartsWith("lost.", StringComparison.Ordinal));
            s = c.ResumeFlight("Away"); Assert.Equal(200 * 1000 * FlightSession.TickSeconds, s.MissionSeconds, 3); Coast(c, s, 400, 1000); return Whereabouts(s);
        }
        Assert.Equal(Fly(false), Fly(true));
    }

    /// <summary>Both systems have a Crumb. Having been to one is not having been to the other, and neither is having measured it.</summary>
    [Fact]
    public void AWorldElsewhereIsNotTheOneOfTheSameNameAtHome()
    {
        var c = Busy(); var s = InOrbit(c, "Away"); double at = 4e6; var crumb = Kitchen.Build()["Crumb"]; var there = crumb.AbsoluteState(at); Vec3d aside = Vec3d.UnitY; double science = c.State.Science;
        c.Cross(s, new("kitchen", new(there.Position + aside * (1.2 * crumb.SoiRadius), there.Velocity - aside * 900 + Vec3d.UnitX * 90), at)); s = c.ResumeFlight("Away"); for (int i = 0; i < 4000 && s.Vessel.Parent.Name != "Crumb"; i++) Coast(c, s, 1);
        Assert.Equal("Crumb", s.Vessel.Parent.Name); Coast(c, s, 1); Assert.Contains("kitchen:Crumb", c.State.Visited); Assert.DoesNotContain("Crumb", c.State.Visited); Assert.DoesNotContain(c.State.Visited, v => v.Contains("Cruet")); Assert.Contains("Crumb", c.State.Flight!.Bodies);
        var open = c.Experiments(s).First(o => o.Blocked.Length == 0); var reading = c.PerformScience(s, open.Experiment.Id); Assert.Equal("Crumb", reading.Body); Assert.Contains("/kitchen:Crumb/", reading.Subject);
        Assert.Equal(0, reading.Value); Assert.Equal(science, c.State.Science); Assert.True(new Condition(Visited: ["kitchen:Crumb"]).Holds(c.State, TriggerContext.About(""))); Assert.False(new Condition(Visited: ["Crumb"]).Holds(c.State, TriggerContext.About("")));
        Assert.True(new Condition(Place: "kitchen").Holds(c.State, TriggerContext.About(""))); c.EndFlight(s); Assert.False(new Condition(Place: "kitchen").Holds(c.State, TriggerContext.About("")));
    }

    /// <summary>A second one can be sent. The first waits for it, going round as it did.</summary>
    [Fact]
    public void AnotherMayFollow()
    {
        var c = Busy(); c.Cross(InOrbit(c, "Away"), FromOutside(Kitchen)); Assert.Throws<ArgumentException>(() => { var early = Campaign.Load(Content, c.Save(), out _); early.Cross(InOrbit(early, "Too early"), FromOutside(Kitchen, 3e6)); });
        c.Cross(InOrbit(c, "Away 2"), FromOutside(Kitchen, 5e6)); var place = c.State.Places["kitchen"]; Assert.Equal(["Away", "Away 2"], place.Vessels.Keys); Assert.Equal(1e6, place.TimeSeconds, 3);
        var s = c.ResumeFlight("Away"); Assert.Equal(5e6, s.Clock.CurrentSeconds, 3); Assert.Equal(1e6, s.MissionSeconds, 3); Assert.Equal(2, s.Crafts.Count); Assert.True(s.SwitchTo("Away 2")); Coast(c, s, 3, 1); Assert.Equal("Away 2", c.State.Flight!.Vessel); Assert.Equal("kitchen", c.State.Flight.Place); Assert.Contains("Away", place.Vessels.Keys);
    }

    [Fact]
    public void NobodyIsSentAlong()
    {
        var c = Busy(); var pilot = c.Roster.First(m => m.Status == CrewStatus.Ready); var s = c.BeginFlight(new(c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", "omnibus")), "Omnibus", [pilot.Id])); s.Tick(); c.Observe(s);
        Assert.Equal("Nobody lives long enough to get there.", c.CrossingProblem(s)); Assert.Throws<InvalidOperationException>(() => c.Cross(s, FromOutside(Kitchen))); Assert.True(c.InFlight); Assert.Empty(c.State.Places);
    }

    /// <summary>A system from a mod can be taken away under a ship that is in it. The career goes on at home, and the ship is found where it was when the mod comes back.</summary>
    [Fact]
    public void AShipWaitsForASystemThatIsNotInstalled()
    {
        string attic = File.ReadAllText(Content.Find("systems", "kitchen")!.SourcePath).Replace("\"id\": \"kitchen\"", "\"id\": \"attic\""); string root = Directory.CreateTempSubdirectory("spaceprogram-attic-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "attic", "systems")); File.WriteAllText(Path.Combine(root, "attic", "pack.json"), """{ "id": "attic", "name": "Attic", "version": "1" }"""); File.WriteAllText(Path.Combine(root, "attic", "systems", "attic.json"), attic); var with = ContentDatabase.LoadDefault(root);
            var c = Campaign.Load(with, Busy().Save(), out _); c.Cross(InOrbit(c, "Away"), FromOutside(with.Get<WorldDefinition>("systems", "attic"))); var s = c.ResumeFlight("Away"); Coast(c, s, 100, 1000); string flying = c.Save(s), at = Whereabouts(s); c.EndFlight(s); string parked = c.Save();
            foreach (string save in new[] { flying, parked })
            {
                var without = Campaign.Load(Content, save, out var flight); Assert.Null(flight); Assert.False(without.InFlight); Assert.False(without.CanVisit("attic")); Assert.Equal("attic", without.PlaceOf("Away")); Assert.Throws<InvalidOperationException>(() => without.ResumeFlight("Away")); without.AdvanceTime(5 * Day);
                var back = Campaign.Load(with, without.Save(), out _); Assert.True(back.CanVisit("attic")); Assert.Equal(at, Whereabouts(back.ResumeFlight("Away")));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory, InlineData("""{ "place": "kitchen", "visited": ["kitchen:Elevenses"] }""", null), InlineData("""{ "place": "kichen" }""", "did you mean \"kitchen\""), InlineData("""{ "visited": ["kitchen:Terra"] }""", "unknown body \"kitchen:Terra\""), InlineData("""{ "visited": ["Elevenses"] }""", "unknown body \"Elevenses\"")]
    public void AConditionMaySpeakOfAnotherSystem(string when, string? problem)
    {
        var content = CampaignWorld.With(("dialogue/there.json", $$"""[ { "id": "there", "on": "quiet", "speaker": "okafor", "say": ["Hello."], "when": {{when}} } ]""")); var said = ContentValidation.Run(content).Select(p => p.ToString()).Where(p => p.Contains("there")).ToArray();
        if (problem is null) Assert.Empty(said); else Assert.Contains(said, p => p.Contains(problem));
    }

    // ---- careers from before ------------------------------------------------

    /// <summary>Written on 2026-12-23 by the game as it was before a career could have more than one place: from every act, after each of the three endings, by somebody clumsy, on the pad and in flight.</summary>
    private static readonly SortedDictionary<string, string> Old = Read();
    private static SortedDictionary<string, string> Read()
    { using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Saves", "careers.json.br")); using var text = new BrotliStream(file, CompressionMode.Decompress); return JsonSerializer.Deserialize<SortedDictionary<string, string>>(text)!; }
    public static TheoryData<string> Careers => new(Old.Keys);

    /// <summary>They are written again as they were, to the last letter, so that an older game can still read them.</summary>
    [Theory, MemberData(nameof(Careers))]
    public void AnOldCareerIsWrittenAsItWas(string which)
    { var c = Campaign.Load(Content, Old[which], out var flight); Assert.Equal(1, c.State.Version); Assert.Equal(Old[which], c.Save(flight)); }

    /// <summary>And one that does send a ship to another system is still the same career in everything else.</summary>
    [Theory, InlineData("act 2"), InlineData("pushed Luna"), InlineData("brought them home"), InlineData("went to meet it"), InlineData("clumsy, brought them home")]
    public void AnOldCareerIsTheSameAfterAVisitElsewhere(string which)
    {
        var c = Campaign.Load(Content, Old[which], out _); c.State.Funds += 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); c.Cross(InOrbit(c, "Away"), FromOutside(Kitchen)); c.TakeLines(); var before = JsonNode.Parse(c.Save())!.AsObject();
        var s = c.ResumeFlight("Away"); Coast(c, s, 300, 10000); c.EndFlight(s); Assert.Empty(c.TakeLines()); Assert.Equal(2, c.State.Version); c = Campaign.Load(Content, c.Save(), out _); var after = JsonNode.Parse(c.Save())!.AsObject();
        // Time at the controls is the player's, wherever it is spent.
        foreach (var (name, value) in before) if (name is not ("places" or "playedSeconds" or "lastSpoke")) Assert.True(JsonNode.DeepEquals(value, after[name]), name);
        c.AdvanceTime(30 * Day); Assert.DoesNotContain(c.State.Flags.Keys.Except(before["flags"]!.AsObject().Select(f => f.Key)), k => k.Contains("lost") || k.Contains("found"));
    }

    [Fact]
    public void ACareerFromALaterGameIsTurnedAwayPolitely()
    {
        var c = Busy(); c.Cross(InOrbit(c, "Away"), FromOutside(Kitchen)); string save = c.Save(); Assert.StartsWith("{\"version\":2,", save);
        Assert.Contains("newer version", Assert.Throws<InvalidDataException>(() => Campaign.Load(Content, save.Replace("{\"version\":2,", "{\"version\":3,"), out _)).Message);
    }
}
