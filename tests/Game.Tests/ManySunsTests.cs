using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Core;
using Game.Client;
using Game.Client.Screens.Centre;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Flying under more than one sun.</summary>
public sealed class ManySunsTests(ITestOutputHelper output)
{
    /// <summary>A mod with two suns on circles, 90 degrees or more apart for part of every turn, and a slow bare world round both.</summary>
    internal static readonly Lazy<ContentDatabase> Content = new(() =>
    {
        string mods = Directory.CreateTempSubdirectory("many-suns-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(mods, "pair", "systems")); File.WriteAllText(Path.Combine(mods, "pair", "pack.json"), """{ "id": "pair", "name": "Pair", "version": "1" }""");
            File.WriteAllText(Path.Combine(mods, "pair", "systems", "pair.json"), """
                { "id": "pair", "name": "Pair", "launchSites": [ { "id": "here", "name": "Here", "body": "World", "latitude": 0, "longitude": 0 } ], "root":
                  { "name": "Both", "barycentre": { "a": 3e9, "e": 0.0, "i": 0.0, "raan": 0.0, "argPe": 0.0, "meanAnomalyAtEpoch": 1.6, "epoch": 0 }, "children": [
                    { "name": "One", "mu": 9e17, "radius": 2.5e8, "luminosity": 1.2 },
                    { "name": "Other", "mu": 5e17, "radius": 1.6e8, "luminosity": 0.4 },
                    { "name": "World", "mu": 3e12, "radius": 6e5, "physicsAltitude": 12000, "rotation": { "period": 80000, "epochAngle": 0, "epoch": 0 },
                      "orbit": { "a": 1.6e10, "e": 0.0, "i": 0.0, "raan": 0.0, "argPe": 0.0, "meanAnomalyAtEpoch": 0.0, "epoch": 0 } } ] } }
                """);
            var content = PlayableContent.Load([mods], GameRules.Create()); Assert.Empty(content.Issues); return content;
        }
        finally { Directory.Delete(mods, true); }
    });
    private static CraftLoadout Craft(string panel) => CraftDesignTests.Catalog.Build(new("test", "Test", [new("core", "probe-S"), new("t", "tank-S", "core"), new("e", "vacuum-S", "t"), new("p", panel, "t", DesignSocket.Side, 0, 1, 2)]));
    private static FlightSession Orbit(string panel = "solar-wing")
    { var f = new FlightSession(Content.Value, Content.Value.Get<WorldDefinition>("systems", "pair"), Craft(panel), LaunchKind.Orbit); f.Stage(); f.ToggleSolarPanels(); f.Tick(); return f; }

    [Fact]
    public void PanelsLiveOnTheLightOfEverySunThatNothingStandsBefore()
    {
        var f = Orbit(); var system = f.System; int both = 0, alone = 0, none = 0; double used = double.NaN;
        double full = f.Active.Loadout.PowerParts.Sum(i => f.Active.Loadout.Parts[i].Definition.Solar?.Watts ?? 0); Assert.True(full > 0);
        for (int i = 0; i < 4000; i++)
        {
            f.RequestedWarp = 100; f.Tick(); double time = f.Clock.CurrentSeconds; Vec3d here = f.Vessel.AbsolutePosition(time), ground = system["World"].AbsolutePosition(time) - here; var seen = new List<(double Light, Vec3d Way)>();
            foreach (var sun in system.Suns)
            {
                Vec3d to = sun.AbsolutePosition(time) - here, way = to.Normalized(); double along = Vec3d.Dot(ground, way); bool night = along > 0 && (ground - way * along).Length < 6e5;
                var other = system.Suns.Single(s => s != sun).AbsolutePosition(time) - here; double before = Vec3d.Dot(other, way), size = sun.Name == "One" ? 1.6e8 : 2.5e8; bool covered = before > 0 && before < to.Length && (other - way * before).Length < size;
                if (!night && !covered) seen.Add((FlightSession.RatedDistance * FlightSession.RatedDistance * sun.Luminosity / to.LengthSquared, way));
            }
            seen.Sort((a, b) => b.Light.CompareTo(a.Light)); double expected = seen.Count == 0 ? 0 : seen[0].Light + seen.Skip(1).Sum(s => s.Light * Math.Max(0, Vec3d.Dot(s.Way, seen[0].Way)));
            // The craft looks twice a second, so on the edge of a shadow the two may differ.
            if (Math.Abs(f.Telemetry.Sunlight - seen.Sum(s => s.Light)) > .01) continue;
            if (seen.Count == 0) { none++; used = -f.Telemetry.PowerWatts; continue; }
            if (double.IsNaN(used)) continue; Assert.Equal(expected * full, f.Telemetry.PowerWatts + used, full * .02);
            if (seen.Count == 2) both++; else alone++;
        }
        Assert.True(both > 1000, $"{both} with both"); Assert.True(alone > 10, $"{alone} with one"); Assert.True(none > 300, $"{none} with none");
    }

    [Fact]
    public void TheSunsAreRememberedWithTheFlight()
    {
        var f = Orbit(); for (int i = 0; i < 4000 && f.Active.MoreSuns.Length == 0; i++) { f.RequestedWarp = 100; f.Tick(); }
        Assert.Single(f.Active.MoreSuns); var again = FlightSession.Load(Content.Value, f.Save()); Assert.Equal(f.Active.MoreSuns, again.Active.MoreSuns); Assert.Equal(f.Telemetry.Sunlight, again.Telemetry.Sunlight);
        for (int i = 0; i < 200; i++) { f.Tick(); again.Tick(); }
        Assert.Equal(f.Active.Loadout.ChargeJoules, again.Active.Loadout.ChargeJoules); Assert.Equal(f.Telemetry.Sunlight, again.Telemetry.Sunlight);
    }

    /// <summary>In orbit round a world of the Kitchen, on the stages that an ascent leaves over.</summary>
    private static FlightSession Kitchen(string site, double most = 7100)
    {
        var content = Shipped.Value; var flight = new FlightSession(content, content.Get<WorldDefinition>("systems", "kitchen"), new CampaignContent(content).Parts.Catalog.Build(content.Get<CraftDesign>("crafts", "sandpiper")), LaunchKind.Orbit, siteId: site);
        while (flight.Telemetry.TotalDeltaV > most) { flight.Stage(); flight.Tick(); } flight.Tick(); return flight;
    }
    private static readonly Lazy<ContentDatabase> Shipped = new(() => PlayableContent.Load([], GameRules.Create()));

    [Theory] [InlineData("elevenses", "Teatime")] [InlineData("teatime", "Elevenses")] [InlineData("elevenses", "Crumb")]
    public void TheMapFindsAWay(string from, string to)
    {
        var flight = Kitchen(from); var plan = TripPlanner.Plan(TripStart.Of(flight)!, to, TripArrival.Air); output.WriteLine($"{plan.Step} {plan.Problem} {string.Join(" > ", plan.Route.Select(r => r.Kind + " " + r.To))}");
        foreach (var o in plan.Options) output.WriteLine($"leave {(o.DepartureSeconds - flight.Clock.CurrentSeconds) / 21600:0.0} d, flight {o.FlightSeconds:0.00E0} s, {o.LeaveDeltaV:0} + {o.StopDeltaV:0} m/s, home {o.HomeDeltaV:0}");
        Assert.NotEmpty(plan.Options);
    }

    /// <summary>From one sun to a world of the other by the dates and burns that the map offers and nothing else, and it costs what was said.</summary>
    [Fact]
    public void OneCanFlyFromSunToSun()
    {
        var flight = Kitchen("elevenses", 8000); var pilot = new Autopilot(flight); using var desk = new TripDesk(); double start = flight.Telemetry.TotalDeltaV, begun = flight.Clock.CurrentSeconds; desk.Go("Leftovers"); desk.Finish(flight);
        foreach (var o in desk.Plan!.Options) output.WriteLine($"leave {(o.DepartureSeconds - flight.Clock.CurrentSeconds) / 21600:0.0} d, flight {o.FlightSeconds:0.00E0} s, {o.LeaveDeltaV:0} + {o.StopDeltaV:0} m/s, home {o.HomeDeltaV:0}");
        double told = TripAdvice.Needs(desk.Plan!, desk.Plan!.Options.OrderByDescending(o => TripAdvice.Reach(desk.Plan!, o, start)).ThenBy(o => o.DepartureSeconds).First()).OneWay;
        bool there = pilot.Travel(desk, "Leftovers"); foreach (string line in pilot.Journal) output.WriteLine(line);
        double spent = start - flight.Telemetry.TotalDeltaV, took = flight.Clock.CurrentSeconds - begun; output.WriteLine($"spent {spent:0} m/s, told {told:0}, {took:0.0E0} s, at {flight.Telemetry.BodyName}");
        Assert.True(there); Assert.Equal("Leftovers", flight.Telemetry.BodyName); Assert.InRange(spent, .8 * told, 1.15 * told); Assert.InRange(took, 2e7, 3e8);
    }
}
