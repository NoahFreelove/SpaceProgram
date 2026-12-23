using System;
using System.IO;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client;
using Game.Client.Screens;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Sol goes sun, planet, moon. A mod may hang a moon from a moon, and the map and the planner have to follow it there.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class MoonOfAMoonTests(ITestOutputHelper output)
{
    /// <summary>Thimble goes round Luna and Cork round Murk. Pound is a large planet next door to Terra, easy to run into.</summary>
    private static readonly Lazy<ContentDatabase> Content = new(() =>
    {
        string mods = Directory.CreateTempSubdirectory("moon-of-a-moon-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(mods, "deep", "systems")); File.WriteAllText(Path.Combine(mods, "deep", "pack.json"), """{ "id": "deep", "name": "Deep", "version": "1" }""");
            File.WriteAllText(Path.Combine(mods, "deep", "systems", "sol.json"), """
                { "id": "sol", "$patch": true,
                  "launchSites": { "$append": [ { "id": "Thimble", "name": "Eye", "body": "Thimble", "latitude": 0, "longitude": 0 }, { "id": "Cork", "name": "Bottle", "body": "Cork", "latitude": 0, "longitude": 0 },
                    { "id": "Luna", "name": "Sea", "body": "Luna", "latitude": 0, "longitude": 0 } ] },
                  "root": { "children": {
                    "$append": [ { "name": "Pound", "mu": 5e14, "radius": 3e6, "orbit": { "a": 1.55e10, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0.2, "epoch": 0 } } ],
                    "$items": {
                      "Terra": { "children": { "$items": { "Luna": { "children": [ { "name": "Thimble", "mu": 2e8, "radius": 20000,
                        "orbit": { "a": 1.2e6, "e": 0.01, "i": 0.05, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 1, "epoch": 0 } } ] } } } },
                      "Goliath": { "children": { "$items": { "Murk": { "children": [ { "name": "Cork", "mu": 5e9, "radius": 90000,
                        "orbit": { "a": 5e6, "e": 0.02, "i": 0.1, "raan": 1, "argPe": 0, "meanAnomalyAtEpoch": 2, "epoch": 0 } } ] } } } } } } } }
                """);
            var content = PlayableContent.Load([mods], GameRules.Create()); Assert.Empty(content.Issues); return content;
        }
        finally { Directory.Delete(mods, true); }
    });

    /// <summary>In orbit round a world, on the stages that an ascent leaves over.</summary>
    private static FlightSession Orbiting(string world)
    {
        var content = Content.Value; var flight = new FlightSession(content, content.Get<WorldDefinition>("systems", "sol"), new CampaignContent(content).Parts.Catalog.Build(content.Get<CraftDesign>("crafts", "sandpiper")), LaunchKind.Orbit, siteId: world == "Terra" ? null : world);
        while (flight.Telemetry.TotalDeltaV > 7100) { flight.Stage(); flight.Tick(); } flight.Tick(); return flight;
    }

    /// <summary>Out of the reach of Thimble, Luna and Terra, and into that of a planet: five stretches. Only four were looked at, and the
    /// panel of the burn asked for the height at which the fifth passes and stopped the game.</summary>
    [Fact]
    public void ABurnThatLeavesThreeWorldsAndMeetsAnotherSaysHowHighItPasses()
    {
        using var probe = new ScreenProbe(Content.Value); var flight = Orbiting("Thimble"); using var screen = new FlightScreen(probe.Services, flight); var orbit = flight.Telemetry.Orbit!.Elements;
        PlannedManeuver Burn(int i) => new(flight.Clock.TickCount + (long)((300 + i * orbit.Period * .37) / flight.Clock.FixedDeltaTime), new(800, 0, 0));
        var node = Enumerable.Range(0, 2000).Select(Burn).First(n => TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, orbit, flight.Clock, [n]).Legs.Where(l => l.AfterNode == 0).ElementAtOrDefault(3)?.Leg.NextBody?.Name == "Pound");
        flight.Plan.Add(node); screen.ToggleMap(); probe.Frame(screen, 3); screen.Map.SelectedNode = 0; probe.Frame(screen, 3); output.WriteLine(string.Join(" | ", probe.Said)); Assert.Contains("Pound periapsis", probe.Said);
    }

    /// <summary>The way out of Thimble leads down to Luna first. That stretch alone was named as the price of the whole trip.</summary>
    [Theory] [InlineData("Thimble", "Terra")] [InlineData("Thimble", "Rust")] [InlineData("Terra", "Thimble")] [InlineData("Terra", "Cork")] [InlineData("Cork", "Rime")] [InlineData("Luna", "Thimble")]
    public void ATripCostsWhatWasSaid(string from, string to)
    {
        var flight = Orbiting(from); var pilot = new Autopilot(flight); using var desk = new TripDesk(); double start = flight.Telemetry.TotalDeltaV; desk.Go(to); desk.Finish(flight);
        double told = TripAdvice.Needs(desk.Plan!, desk.Plan!.Options.OrderByDescending(o => TripAdvice.Reach(desk.Plan!, o, start)).ThenBy(o => o.DepartureSeconds).First()).OneWay; bool there = pilot.Travel(desk, to); foreach (string line in pilot.Journal) output.WriteLine(line);
        double spent = start - flight.Telemetry.TotalDeltaV; output.WriteLine($"spent {spent:0} m/s, told {told:0}"); Assert.True(there); Assert.Equal(to, flight.Telemetry.BodyName); Assert.InRange(spent, .8 * told, 1.15 * told);
    }

    [Fact]
    public void TheWayHomeFromAMoonOfAMoonIsPricedToo()
    {
        var system = Content.Value.Get<WorldDefinition>("systems", "sol").Build(); CelestialBody terra = system["Terra"]; double Home(string from) => TransferEstimates.HomeFrom(system[from], terra);
        Assert.InRange(Home("Thimble"), Home("Luna") + 50, Home("Luna") + 400); Assert.InRange(Home("Cork"), Home("Murk") + 100, Home("Murk") + 1200);
    }

    /// <summary>Everything the map offers, tried at random from every kind of place.</summary>
    [Theory] [InlineData("Terra")] [InlineData("Luna")] [InlineData("Thimble")] [InlineData("Cork")]
    public void NothingOnTheMapStumblesOverAMoonOfAMoon(string from)
    {
        int runs = int.TryParse(Environment.GetEnvironmentVariable("SPACE_MAP_RUNS"), out int many) ? many : 2; string last = "nothing"; int steps = 0;
        for (int run = 0; run < runs; run++)
        {
            var random = new Random(run); using var probe = new ScreenProbe(Content.Value); var flight = Orbiting(from); using var screen = new FlightScreen(probe.Services, flight); string[] worlds = flight.System.Bodies.Select(b => b.Name).ToArray(); screen.ToggleMap(); probe.Frame(screen, 2);
            try
            {
                for (int step = 0; step < 90; step++, steps++)
                {
                    string world = random.Next(3) == 0 ? random.Next(2) == 0 ? "Thimble" : "Cork" : worlds[random.Next(worlds.Length)]; var orbit = flight.Telemetry.Orbit!.Elements;
                    switch (random.Next(9))
                    {
                        case 0: last = $"focus {world}"; screen.Map.FocusOn(flight, world); screen.Map.Frame(flight); screen.Map.Settle(); break;
                        case 1: last = $"target {world}"; flight.Target = world; break;
                        case 2: last = $"trip to {world}"; screen.Map.TravelTo(flight, world); screen.Map.Desk.Finish(flight); break;
                        case 3 when screen.Map.Desk.Plan is { } plan: last = $"leave for {plan.To}"; screen.Map.Desk.Accept(flight, plan.Options.ElementAtOrDefault(random.Next(3))); screen.Map.Desk.Finish(flight); break;
                        case 4: last = "a burn"; double wait = orbit.IsHyperbolic ? 4000 : 3 * orbit.Period; flight.Plan.Add(new(flight.Clock.TickCount + 100 + (long)(random.NextDouble() * wait / flight.Clock.FixedDeltaTime), new(random.Next(-300, 1500), random.Next(-200, 200), random.Next(-200, 200)))); screen.Map.SelectedNode = random.Next(flight.Plan.Nodes.Count); break;
                        case 5: last = "clear"; flight.Plan.Clear(); break;
                        case 6: last = "time"; flight.WarpTo(flight.Clock.CurrentSeconds + random.NextDouble() * 20000); for (int i = 0; i < 400 && flight.WarpTarget is not null; i++) flight.Tick(); flight.CancelWarp(); break;
                        case 7: var seen = Kit.Seen!.Keys.Where(k => k is not ("Menu" or "Help")).ToArray(); if (seen.Length == 0) break; last = $"press {seen[random.Next(seen.Length)]}"; probe.Click(screen, last[6..]); break;
                        default: last = "a mark"; screen.Map.Pick("body:" + world); break;
                    }
                    probe.Frame(screen, 2); Assert.DoesNotContain(probe.Said, s => s.Contains("NaN", StringComparison.Ordinal) || s.Contains('∞'));
                }
            }
            catch (Exception ex) { throw new InvalidOperationException($"run {run}, after {last}, at {flight.Telemetry.BodyName}", ex); }
        }
        output.WriteLine($"{steps} steps");
    }

    /// <summary>Terra puts out the light at Luna now and then, and at Thimble with it.</summary>
    [Fact]
    public void ThePlanetOfTheMoonHidesTheSunAsWell()
    {
        var flight = Orbiting("Thimble"); var system = flight.System; CelestialBody terra = system["Terra"], luna = system["Luna"], thimble = system["Thimble"]; double now = flight.Clock.CurrentSeconds;
        bool Behind(CelestialBody body, double margin, double t)
        {
            Vec3d eye = thimble.AbsolutePosition(t), star = system.Root.AbsolutePosition(t) - eye, way = star.Normalized(), at = body.AbsolutePosition(t) - eye; double along = Vec3d.Dot(at, way); return along > 0 && (at - way * along).Length < body.Radius + margin;
        }
        // Dark by Terra alone, whichever side of Thimble the craft is on.
        double dark = Enumerable.Range(1, 200000).Select(i => now + 200.0 * i).First(t => Behind(terra, -2e5, t) && !Behind(luna, 1e5, t)); flight.WarpTo(dark); for (int i = 0; i < 2_000_000 && flight.WarpTarget is not null; i++) flight.Tick();
        Assert.InRange(flight.Clock.CurrentSeconds, dark - 1, dark + 5); Assert.Equal(0, flight.Telemetry.Sunlight);
    }

    /// <summary>The list of worlds in the observatory, and every world on it.</summary>
    [Fact]
    public void TheObservatoryKnowsThemToo()
    {
        string folder = Directory.CreateTempSubdirectory("moon-of-a-moon-").FullName;
        try
        {
            var career = Career.Begin(Content.Value, new CareerStore(folder), "Meridian", 5); career.MarkSeen("opening"); career.MarkSeen("act-1"); career.Waiting.Clear();
            using var probe = new ScreenProbe(Content.Value); using var centre = new SpaceCentreScreen(probe.Services, career); centre.Open(Game.Client.Screens.Centre.Place.Observatory); probe.Frame(centre, 40);
            foreach (var (world, around) in new[] { ("Thimble", "Luna"), ("Cork", "Murk"), ("Luna", "Terra") })
            { Assert.True(probe.Click(centre, "b" + world)); probe.Frame(centre, 3); output.WriteLine(string.Join(" | ", probe.Said.SkipWhile(s => s != "Hush").Skip(1))); Assert.Contains($"From {around}", probe.Said); }
        }
        finally { Directory.Delete(folder, true); }
    }
}
