using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using Engine.Platform;
using Engine.Core;
using Engine.Sim;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Hangar;
using Game.Client.Screens.Start;
using Game.Client.Ui;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Choosing where a flight of the sandbox begins.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class StartScreenTests(ITestOutputHelper output)
{
    private static CraftLoadout Craft(string id) => new PartCatalog(TestWorld.Content).Build(PartCatalog.StockCrafts(TestWorld.Content).First(c => c.Id == id));
    private static (StartScreen Screen, List<(FlightSession Flight, string? Note)> Flown) Open(ScreenProbe probe, string craft = "lunar-ferry", Action? back = null)
    {
        var flown = new List<(FlightSession, string?)>(); return (new(probe.Services, new(Craft(craft), "Test craft", back ?? (() => { }), "Back to the hangar", (flight, note) => flown.Add((flight, note)))), flown);
    }
    private static void Choose(StartChoice choice, string body) { foreach (var s in choice.Systems) if (s.System.Bodies.FirstOrDefault(b => b.Name == body) is { } found) { choice.Pick(s, found); return; } Assert.Fail(body); }

    [Fact]
    public void TwoClicksAreEnoughForAnOrbitRoundRust()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, flown) = Open(probe); using var _ = screen;
        Assert.True(probe.Click(screen, "Rust")); Assert.True(probe.Click(screen, "In orbit"));
        var (flight, note) = Assert.Single(flown); Assert.Null(note); Assert.Equal("Rust", flight.Vessel.Parent.Name); Assert.NotEqual(VesselMode.Landed, flight.Vessel.Mode); flight.Tick(); Assert.True(flight.Telemetry.Orbit!.Elements.PeriapsisRadius - flight.Vessel.Parent.Radius > (flight.Vessel.Parent.Atmosphere?.TopAltitude ?? 0));
        // The next flight offers the same again, even after the game was closed.
        string file = Path.Combine(Path.GetTempPath(), $"start-{Guid.NewGuid():N}.json");
        try { probe.Services.Settings.Save(file); var kept = GameSettings.Load(file); var again = new StartChoice(TestWorld.Content, null, kept.LastStart); Assert.Equal(("Rust", StartWay.Orbit), (again.Body.Name, again.Way)); } finally { File.Delete(file); }
    }

    /// <summary>The panels of this screen lie over a page that has its own opinion about the arrow keys, and once took every click away from them.</summary>
    [Fact]
    public void ThePanelsOverItAnswerTheMouse()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, _) = Open(probe); using var open = screen; Choose(screen.Choice, "Terra"); var set = screen.Choice.Sets()[0];
        Assert.True(probe.Click(screen, "Unusual events: none")); probe.Frame(screen, 30);
        Assert.True(probe.Click(screen, set.Name)); Assert.Equal([set.Id], screen.Choice.Events);
        Assert.True(probe.Click(screen, "Done")); probe.Frame(screen, 30); Assert.True(Kit.Seen!.ContainsKey($"Unusual events: {set.Name}"));
    }

    [Fact]
    public void APadGetsThereToo()
    {
        using var probe = new ScreenProbe(capture: true); int left = 0; var (screen, flown) = Open(probe, back: () => left++); using var _ = screen;
        void Press(PadButton button) { probe.Hands.Down.Add(button); probe.Step(screen, 2); probe.Hands.Down.Remove(button); probe.Step(screen, 2); }
        probe.Hands.Down.Add(PadButton.Down); probe.Step(screen, 3); probe.Hands.Down.Remove(PadButton.Down); probe.Step(screen, 3);
        var seen = new HashSet<string>(); for (int i = 0; i < 12 && screen.Choice.Body.Name != "Rust"; i++) { Press(i < 2 ? PadButton.Left : i % 2 == 0 ? PadButton.Down : PadButton.Left); seen.Add(screen.Choice.Body.Name); }
        output.WriteLine(string.Join(", ", seen)); Assert.True(seen.Count > 1, "the pad does not get to the worlds"); string chosen = screen.Choice.Body.Name;
        // Its button goes on to the way that is offered first, and the same button flies.
        Press(PadButton.South); if (flown.Count == 0) Press(PadButton.South); Assert.Equal(chosen, Assert.Single(flown).Flight.Vessel.Parent.Name);
        Press(PadButton.East); Assert.Equal(1, left);
    }

    [Fact]
    public void WorldsWithoutGroundOfferAnOrbitAndSayWhy()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, flown) = Open(probe); using var _ = screen;
        foreach (var system in screen.Choice.Systems) foreach (var body in system.Groups.SelectMany(g => g.Worlds))
        {
            screen.Choice.Pick(system, body); probe.Frame(screen, 2); bool ground = body.Terrain is not null;
            foreach (var way in Enum.GetValues<StartWay>()) Assert.Equal(ground || way == StartWay.Orbit, Kit.Seen!.ContainsKey(StartChoice.Name(way)));
            Assert.Equal(ground, screen.Choice.WhyOnlyOrbit is null); if (ground) continue;
            screen.KeyDown(Silk.NET.Input.Key.Number3); Assert.Empty(flown);
        }
    }

    /// <summary>The point between two suns is no place to go to; everything else can be found under the sun it belongs to.</summary>
    [Fact]
    public void EverySunIsFollowedByItsWorlds()
    {
        var kitchen = new StartChoice(TestWorld.Content, null, null).Systems.Single(s => s.Definition.Id == "kitchen"); var list = kitchen.Groups.SelectMany(g => g.Worlds).ToArray();
        Assert.Equal(["Salt", "Pepper", "Crumb", "Elevenses", "Biscuit", "Tureen", "Ladle", "Pilot Light", "Teatime", "Leftovers"], list.Select(b => b.Name)); Assert.Equal("Pilot Light", kitchen.Groups.Single(g => g.Apart).Worlds[0].Name);
        var noon = StartPlan.TimeFor(list[3], Vec3d.UnitX, StartHour.Noon); Assert.True(StartPlan.SunHeight(list[3], Vec3d.UnitX, noon) > 50); Assert.Equal("Salt", FlightStart.SunOf(list[3], noon).Name); Assert.Equal("Pilot Light", FlightStart.SunOf(list[8], noon).Name);
    }

    /// <summary>With four systems and more from mods the list would be longer than any screen. One is open, the others are a line each, and the chosen world is never cut off.</summary>
    [Fact]
    public void OneSystemIsOpenAtATimeAndItsChosenWorldInView()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, _) = Open(probe); using var __ = screen; probe.Frame(screen, 2); float bottom = 0;
        foreach (var system in screen.Choice.Systems)
        {
            if (!ReferenceEquals(system, screen.Choice.System)) Assert.True(probe.Click(screen, "system " + system.Definition.Id)); Assert.Same(system, screen.Choice.System);
            foreach (var body in system.Groups.SelectMany(g => g.Worlds))
            {
                screen.Choice.Pick(system, body); probe.Frame(screen, 3); Assert.Contains(body.Name, Kit.Seen!.Keys); var (min, size) = Kit.Seen[body.Name]; bottom = Math.Max(bottom, min.Y + size.Y);
                Assert.True(min.Y > 40 && min.Y + size.Y < Kit.Seen["Back to the hangar"].Min.Y - 60, $"{body.Name} is cut off at {min.Y}");
                Assert.All(screen.Choice.Systems, s => Assert.Contains("system " + s.Definition.Id, Kit.Seen.Keys)); Assert.DoesNotContain(system.Definition.Id == "kitchen" ? "Rust" : "Crumb", Kit.Seen.Keys);
            }
        }
        output.WriteLine($"lowest {bottom}");
    }

    /// <summary>Whoever starts next door to Teatime should hear beforehand that a trip there does not end well.</summary>
    [Fact]
    public void TheStartNoteOfAWorldIsSaid()
    {
        var choice = new StartChoice(TestWorld.Content, null, null); Choose(choice, "Teatime"); Assert.EndsWith(BodyInfo.For(TestWorld.Content, choice.Body)!.StartNote, choice.Sentence); Assert.Contains("no ready-made craft", choice.Sentence); Choose(choice, "Terra"); Assert.False(choice.Sentence.EndsWith(' '));
    }

    [Fact]
    public void ASystemFromAModStandsUnderItsOwnName()
    {
        string folder = Directory.CreateTempSubdirectory("start-systems-").FullName;
        try
        {
            string mod = Path.Combine(folder, "elsewhere"), systems = Path.Combine(mod, "systems"); Directory.CreateDirectory(systems); string core = TestWorld.Content.Packs[0].Directory;
            File.WriteAllText(Path.Combine(mod, "pack.json"), """{ "id": "elsewhere", "name": "Elsewhere", "version": "1.0", "dependencies": ["core"] }""");
            var other = JsonNode.Parse(File.ReadAllText(Path.Combine(core, "systems", "sol.json")))!; other["id"] = "elsewhere"; other["name"] = "Elsewhere"; other["launchSites"] = JsonNode.Parse("""[{ "id": "first", "name": "First Step", "body": "Luna", "latitude": 4, "longitude": 20 }]"""); File.WriteAllText(Path.Combine(systems, "elsewhere.json"), other.ToJsonString());
            var content = PlayableContent.Load([folder], GameRules.Create()); Assert.Empty(content.Issues); var choice = new StartChoice(content, Craft("lunar-ferry"), new("elsewhere", "Rust", StartWay.Pad));
            Assert.Equal(TestWorld.Content.All<WorldDefinition>("systems").Count() + 1, choice.Systems.Count); Assert.Equal(StartPlan.Home(content).Id, choice.Systems[0].Definition.Id); Assert.Equal(("elsewhere", "Rust"), (choice.System.Definition.Id, choice.Body.Name));
            using var probe = new ScreenProbe(content, new() { LastStart = new("elsewhere", "Rust", StartWay.Pad) }, capture: true); var (screen, flown) = Open(probe); using var _ = screen; probe.Frame(screen); Assert.Contains(probe.Said, s => s.Equals("Elsewhere", StringComparison.OrdinalIgnoreCase));
            screen.Go(StartWay.Pad); var flight = Assert.Single(flown).Flight; Assert.Equal(("elsewhere", "Rust"), (flight.World.Id, flight.Vessel.Parent.Name));
            // Not one of the events of the first system belongs here, except those that say so.
            Assert.DoesNotContain(choice.Sets(), s => s.World == StartPlan.Home(content).Id);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("lander", "Terra", false)] [InlineData("lander", "Luna", true)] [InlineData("lunar-ferry", "Terra", true)]
    public void ACraftThatCannotLiftOffIsToldBeforehand(string craft, string body, bool lifts)
    {
        var choice = new StartChoice(TestWorld.Content, craft == "lander" ? FlightStartTests.Lander(true) : Craft(craft), null); Choose(choice, body); var verdict = choice.Verdict(StartWay.Pad, true); output.WriteLine(verdict?.Text ?? "fine");
        Assert.Equal(!lifts, verdict is { Bad: true }); Assert.Null(choice.Verdict(StartWay.Orbit));
    }

    /// <summary>The warning is worked out on paper, so it is held against what happens when the engines are lit.</summary>
    [Theory, InlineData("Veil"), InlineData("Terra"), InlineData("Murk"), InlineData("Rust"), InlineData("Luna")]
    public void TheWarningIsTrue(string body)
    {
        var wrong = new List<string>();
        // Every ready-made craft can leave every one of these, so a piece of one that cannot comes along.
        foreach (var (name, make) in PartCatalog.StockCrafts(TestWorld.Content).Select(d => (d.Id, (Func<CraftLoadout>)(() => Craft(d.Id)))).Append(("lander", () => FlightStartTests.Lander(true))))
        {
            var choice = new StartChoice(TestWorld.Content, make(), null); Choose(choice, body); var verdict = choice.Verdict(StartWay.Pad, true);
            var s = FlightSession.Begin(TestWorld.Content, choice.System.Definition, make(), new(choice.System.Definition.Id, body, StartWay.Pad)).Session; double before = s.Telemetry.AltitudeTerrain, top = before; s.Controls.Throttle = 1;
            // Some hold their engines for a second press.
            for (int i = 0; i < 1000; i++) { if (i is 0 or 100 && s.Telemetry.ThrustNewtons <= 0) s.Stage(); s.Tick(); top = Math.Max(top, s.Telemetry.AltitudeTerrain); }
            bool rose = top > before + 20; output.WriteLine($"{name,-14} rose {top - before,8:N1} m   {verdict?.Text ?? "fine"}"); if (rose == verdict is { Bad: true }) wrong.Add(name);
        }
        Assert.Empty(wrong);
    }

    /// <summary>The way up through air is worked out beside the picture: nothing is said until it is done, and it is worked out again for another craft.</summary>
    [Fact]
    public async Task WhatThereIsToSayAboutThickAirComesByItself()
    {
        var choice = new StartChoice(TestWorld.Content, Craft("gnat"), null); Choose(choice, "Veil"); var said = choice.Verdict(StartWay.Pad); for (int i = 0; said is null && i < 2000; i++) { await Task.Delay(10); said = choice.Verdict(StartWay.Pad); }
        Assert.Contains("not reach orbit", said!.Value.Text); Assert.False(said.Value.Bad); Assert.Equal(said, choice.Verdict(StartWay.Pad, true));
        choice.Craft = Craft("lunar-ferry"); var other = choice.Verdict(StartWay.Pad, true); Assert.True(other is { Hint: true }); Assert.Contains("straight up", other!.Value.Text);
    }

    [Fact]
    public void LegsAboveOtherStagesAreMentionedOnTheWayDown()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, flown) = Open(probe); using var _ = screen; screen.Choice.Pick(screen.Choice.System, screen.Choice.System.System["Luna"]); screen.Go(StartWay.Descent); Assert.Contains("legs", flown[0].Note);
        screen.Take(FlightStartTests.Lander(true), "Lander"); screen.Go(StartWay.Descent); Assert.Null(flown[1].Note);
    }

    /// <summary>For reading: what the screen says about every ready-made craft on every world.</summary>
    [Fact]
    public void EveryReadyMadeCraftHasAnAnswerForEveryWorld()
    {
        var clock = Stopwatch.StartNew(); int bad = 0, fine = 0;
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var choice = new StartChoice(TestWorld.Content, Craft(design.Id), null); var says = new List<string>();
            foreach (var body in choice.System.System.Bodies.Where(FlightStart.HasGround)) { choice.Pick(choice.System, body); var up = choice.Verdict(StartWay.Ground, true); var down = choice.Verdict(StartWay.Descent); if (up is null) fine++; else bad++; if (up is { } word) output.WriteLine($"    {design.Id} {body.Name}: {word.Text}"); says.Add($"{body.Name}{(up is null ? "+" : up.Value.Bad ? "-" : "~")}{(down is null ? "" : "!")}"); }
            output.WriteLine($"{design.Id,-14} {string.Join(" ", says)}");
        }
        output.WriteLine($"{clock.ElapsedMilliseconds} ms"); Assert.True(bad > 5 && fine > 50);
    }

    [Fact]
    public void ABadSpotIsSaidAndMoved()
    {
        var choice = new StartChoice(TestWorld.Content, Craft("lunar-ferry"), null); Choose(choice, "Terra"); choice.PointAt(20, -150);
        Assert.Contains("water", choice.AboutSpot(StartWay.Ground)); Assert.False(StartSpots.IsWater(choice.Body, choice.SpotFor(StartWay.Ground).Direction)); choice.UsualSpot(); Assert.Null(choice.AboutSpot(StartWay.Ground));
        // Another world has its own spots.
        choice.PointAt(20, -150); Choose(choice, "Luna"); Assert.Null(choice.Asked);
    }

    [Fact]
    public void NoneOfTheEventsHappensUnasked()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, flown) = Open(probe); using var _ = screen; Assert.Empty(screen.Choice.Events); Assert.All(screen.Choice.Sets(), s => Assert.NotEmpty(s.Description));
        screen.Go(StartWay.Orbit); Assert.All(screen.Choice.Sets(), s => Assert.False(flown[0].Flight.HasEvents(s.Id))); foreach (var set in screen.Choice.Sets()) screen.Choice.Events.Add(set.Id); screen.Go(StartWay.Orbit); Assert.All(screen.Choice.Sets(), s => Assert.True(flown[1].Flight.HasEvents(s.Id)));
    }

    [Fact]
    public void ChoosingAWorldTakesNoTimeWorthMentioning()
    {
        using var probe = new ScreenProbe(capture: true); var (screen, _) = Open(probe); using var __ = screen; probe.Frame(screen, 3); double worst = 0; string slowest = "";
        foreach (var body in screen.Choice.System.System.Bodies) { var clock = Stopwatch.StartNew(); screen.Choice.Pick(screen.Choice.System, body); StartChoice.BestSide(TestWorld.Content, body); probe.Frame(screen); double took = clock.Elapsed.TotalMilliseconds; output.WriteLine($"{body.Name} {took:0.0} ms"); if (took > worst) (worst, slowest) = (took, body.Name); }
        Assert.True(worst < 1500, $"{slowest} took {worst:0} ms");
    }

    [Fact]
    public void TheHangarAsksWhereToAndRemembers()
    {
        using var probe = new ScreenProbe(capture: true); var design = PartCatalog.StockCrafts(TestWorld.Content).First(c => c.Id == "lunar-ferry"); using var hangar = new HangarScreen(probe.Services, new(), new(design)); probe.Frame(hangar); Assert.False(Kit.Seen!.ContainsKey("again"));
        hangar.RollOut(); using var start = Assert.IsType<StartScreen>(probe.Next()); Choose(start.Choice, "Luna"); start.Go(StartWay.Pad); using var flight = Assert.IsType<FlightScreen>(probe.Next()); Assert.Equal("Luna", flight.Session.Vessel.Parent.Name);
        flight.ReturnToHangar!(); using var back = Assert.IsType<HangarScreen>(probe.Next()); probe.Frame(back); Assert.True(Kit.Seen!.ContainsKey("again")); Assert.Equal("Luna", back.Panel.Ground.Name);
        back.RollOut(again: true); using var second = Assert.IsType<FlightScreen>(probe.Next()); Assert.Equal(("Luna", StartWay.Pad), (second.Session.Vessel.Parent.Name, second.Session.Start!.Way));
    }

    /// <summary>A career builds for Cape Meridian, whatever was flown in the sandbox.</summary>
    [Fact]
    public void ACareerIsNeverAsked()
    {
        using var probe = new ScreenProbe(settings: new() { LastStart = new(StartPlan.Home(TestWorld.Content).Id, "Luna", StartWay.Pad) }, capture: true); var design = PartCatalog.StockCrafts(TestWorld.Content).First(c => c.Id == "lunar-ferry"); int launched = 0;
        using var hangar = new HangarScreen(probe.Services, new() { Launch = (_, _) => launched++ }, new(design)); probe.Frame(hangar); Assert.False(Kit.Seen!.ContainsKey("again")); Assert.Equal("Terra", hangar.Panel.Ground.Name); hangar.RollOut(); Assert.Equal(1, launched); Assert.Null(probe.Next());
    }

    [Fact]
    public void AWorldWhosePictureIsNotFinishedLetsTheOthersGoFirstAndHasAnotherTurn()
    {
        var turns = new PaintingTurns<int>(); int[] open = [1, 2, 3];
        for (int i = 0; i < PaintingTurns<int>.Patience; i++) { Assert.Equal(1, turns.Next(open, _ => true)); turns.NotYet(1); }
        Assert.Equal(2, turns.Next(open, _ => true)); Assert.Equal(3, turns.Next(open, n => n != 2)); Assert.Equal(1, turns.Next([1], _ => true)); Assert.Null(turns.Next(open, _ => false)); Assert.False(turns.GivenUp(1));
        for (int i = 0; i < PaintingTurns<int>.Patience * PaintingTurns<int>.Rounds; i++) turns.NotYet(1); Assert.True(turns.GivenUp(1));
    }
}
