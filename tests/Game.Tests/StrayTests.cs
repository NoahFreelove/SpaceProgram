using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Small bodies on the way from one world to another: the same for the same career, found by the course that is flown, and passed for what was said.</summary>
public sealed class StrayTests(ITestOutputHelper output)
{
    private const double Day = 21600;
    private static readonly ContentDatabase Core = ContentDatabase.LoadDefault();
    private static StarSystem World() => Core.Get<WorldDefinition>("systems", "sol").Build();

    // ---- the sky ----------------------------------------------------------

    [Fact]
    public void TheSameSeedAlwaysDealsTheSameSky()
    {
        var a = StrayField.All(Core, World(), "Terra", 7).Single(); var b = StrayField.All(Core, World(), "Terra", 7).Single(); var c = StrayField.All(Core, World(), "Terra", 8).Single();
        Assert.Equal(a.Family.Belts.Sum(x => x.Count), a.Count); int differ = 0;
        for (int i = 0; i < a.Count; i += 97)
        {
            Assert.Equal(a[i], b[i]); if (a[i].Orbit != c[i].Orbit) differ++; Assert.Equal(a[i], a.Find(a[i].Id));
            var belt = i < a.Family.Belts[0].Count ? a.Family.Belts[0] : i < a.Family.Belts[0].Count + a.Family.Belts[1].Count ? a.Family.Belts[1] : a.Family.Belts[2];
            Assert.InRange(a[i].Orbit.SemiMajorAxis, belt.From, belt.To); Assert.InRange(a[i].Orbit.Eccentricity, 0, belt.Eccentricity); Assert.InRange(a[i].Radius, belt.Smallest, belt.Largest);
        }
        Assert.Equal(a.Count / 97 + 1, differ);
        foreach (string nobody in new[] { "", "lost-property", "lost-property/", "lost-property/-1", $"lost-property/{a.Count}", "lost-property/ 7", "elsewhere/7" }) Assert.Null(a.Find(nobody));
        // Small ones are common, and every kind has its share.
        var all = Enumerable.Range(0, a.Count).Select(i => a[i]).ToArray(); Assert.True(all.Count(s => s.Radius < 2 * 800) > .5 * all.Length);
        double shares = a.Family.Kinds.Sum(k => k.Share); foreach (var k in a.Family.Kinds) Assert.Equal(k.Share / shares, all.Count(s => s.Kind == k) / (double)all.Length, .02);
    }

    [Fact]
    public void NoTwoAreCalledTheSame()
    {
        var field = StrayField.All(Core, World(), "Terra", 3).Single(); int n = field.Family.Names.Length; Assert.True(n >= 60);
        var names = Enumerable.Range(0, 2 * n).Select(field.NameFor).ToArray(); Assert.Equal(2 * n, names.Distinct().Count());
        Assert.All(names.Take(n), x => Assert.Contains(x, field.Family.Names)); Assert.EndsWith(" 2", names[n]);
        Assert.NotEqual(names.Take(5), Enumerable.Range(0, 5).Select(StrayField.All(Core, World(), "Terra", 4).Single().NameFor));
    }

    /// <summary>How many a crossing brings is the whole balance of the thing: too few and nobody ever sees one, too many and they are a chore.</summary>
    [Theory]
    [InlineData("Terra", "Rust", 1, 3.5), InlineData("Terra", "Veil", 1, 4.5), InlineData("Terra", "Goliath", 1, 4)]
    public void ACrossingBringsAFewAndNotAQueue(string from, string to, double least, double most)
    {
        var sky = World(); var (a, b, sun) = (sky[from], sky[to], sky["Sun"]); int found = 0, trips = 0, none = 0; double cheapest = 0;
        foreach (double after in new[] { 90.0, 900 })
        {
            var window = TransferPlanner.NextWindow(a, b, after * Day)!; double leave = window.DepartureSeconds; var at = a.ParentRelativeState(leave);
            var route = new StrayRoute(sun, OrbitalMechanics.FromStateVectors(at.Position, at.Velocity + window.Excess, sun.GravitationalParameter, leave), b, window.ArrivalSeconds);
            for (ulong seed = 1; seed <= 12; seed++)
            {
                var seen = Detours.Along(route, StrayField.All(Core, sky, "Terra", seed), leave + 2 * Day, 1, _ => false, default); trips++; found += seen.Count; if (seen.Count == 0) none++;
                Assert.Equal(seen.OrderBy(s => s.At).Select(s => s.Stray.Id), seen.Select(s => s.Stray.Id)); Assert.All(seen, s => Assert.InRange(s.Detour.Cost, 0, 250));
                Assert.All(seen, s => Assert.True(s.Detour.PassAt > s.At && s.Detour.ArriveAt > s.Detour.PassAt)); if (seen.Count > 0) cheapest += seen.Min(s => s.Detour.Cost);
            }
        }
        output.WriteLine($"{(double)found / trips:0.0} a crossing, none on {none} of {trips}, the cheapest {cheapest / Math.Max(1, trips - none):0} m/s");
        Assert.InRange((double)found / trips, least, most); Assert.InRange(none, 0, trips / 2);
    }

    // ---- flown ------------------------------------------------------------

    private sealed class Trip
    {
        internal Campaign C; internal FlightSession F; internal Autopilot P;
        /// <summary>In low orbit of Terra with a day's fuel, as after a good launch, and then away.</summary>
        internal Trip(string craft, string to, ulong seed, long warp = 100000, string? without = null)
        {
            C = Campaign.New(Core, seed); C.State.Funds = 1e7; foreach (string id in C.Content.Tech.Keys) C.State.Tech.Add(id); C.State.Act = 3; C.Played("first-hop", "postcards-from-rust");
            C.Strays.AtOnce = true; if (C.CanAccept("lost-property")) C.Accept("lost-property");
            C.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site);
            var design = Core.Get<CraftDesign>("crafts", craft); if (without is not null) design = design with { Parts = design.Parts.Where(p => p.Part != without).ToArray() };
            F = C.BeginFlight(new(C.Content.Parts.Catalog.Build(design), "Voyager")); P = new(F) { Watch = _ => C.Observe(F) }; F.Target = to; Warp = warp;
            while (F.Telemetry.TotalDeltaV > 4500) { F.Stage(); Wait(100); }
            Assert.True(P.Fly(TransferPlanner.Next(F, to, 60000)) && P.Until("Sun"));
        }
        internal long Warp; private int Coasts; internal double Now => F.Clock.CurrentSeconds; internal double Left => F.Telemetry.TotalDeltaV;
        internal void Wait(int ticks) { for (int i = 0; i < ticks; i++) P.Tick(); }
        /// <summary>Presses warp once and lets go. True when something stopped it before the end.</summary>
        internal bool Coast(Func<bool> until, double days = 1500)
        {
            if (++Coasts > 60) throw new InvalidOperationException($"day {Now / Day:0.000}, stopped {Coasts} times, appointment in {F.Appointment - Now}, {C.State.Strays.Count} found, {C.Strays.Ahead.Count} ahead, {C.Visiting}, {F.Vessel.Parent.Name}");
            F.RequestedWarp = Warp; P.Tick(); for (double end = Now + days * Day; Now < end && !until(); P.Tick()) if (F.RequestedWarp <= 1) return true; F.RequestedWarp = 1; return false;
        }
    }

    [Fact]
    public void GoingByWayOfOneCostsWhatWasSaidAndStillArrives()
    {
        var t = new Trip("sandpiper", "Rust", 3); double left = t.Left; Assert.Empty(t.C.State.Strays);
        // Warp comes to a stop by itself when there is something to say, and the first word about it names a price.
        Assert.True(t.Coast(() => t.F.Vessel.Parent.Name == "Rust")); Assert.NotEmpty(t.C.State.Strays); Assert.NotEmpty(t.C.Strays.Offers); Assert.Equal(1, t.F.RequestedWarp);
        var offer = t.C.Strays.Offers[0]; output.WriteLine($"{offer.Name}, {offer.Stray.Kind.About}, {offer.Detour.Cost:0} m/s ({offer.Detour.Push:0} + {offer.Detour.Back:0}), day {offer.Detour.PassAt / Day:0}");
        Assert.True(offer.Detour.Cost <= t.C.SpareFor(t.F)); Assert.Null(t.C.Visiting); Assert.Null(t.C.Visit(t.F, offer.Stray.Id)); Assert.Equal(offer.Stray.Id, t.C.Visiting!.Value.Stray.Id);
        var node = Assert.Single(t.F.Plan.Nodes); Assert.True(t.P.Fly(new(node, "Go by", node.DeltaVPnr.Length, 0))); t.Wait(5);
        Assert.InRange(t.C.Visiting!.Value.Pass!.Distance, 0, 3e6);
        // The next stop is the pass itself, and nothing else interrupts on the way there.
        int found = t.C.State.Strays.Count; Assert.True(t.Coast(() => t.F.Vessel.Parent.Name == "Rust")); Assert.Empty(t.F.Plan.Nodes);
        if (t.C.Beside is null) { t.F.RequestedWarp = 10; for (int i = 0; i < 20000 && t.C.Beside is null; i++) t.P.Tick(); }
        Assert.NotNull(t.C.Beside); Assert.Equal(offer.Stray.Id, t.C.Beside.Stray.Id); t.F.RequestedWarp = 1; t.Wait(2);
        var picture = t.C.Experiments(t.F).Single(e => e.Experiment.Id == "imaging"); Assert.Equal(offer.Stray.Kind.Name, picture.Body); Assert.Equal("", picture.Blocked); Assert.True(picture.Value > 0);
        var data = t.C.PerformScience(t.F, "imaging"); Assert.NotNull(data); Assert.Equal(offer.Stray.Kind.Name, data!.Body);
        for (int i = 0; i < 400000 && t.C.State.Strays[offer.Stray.Id].PassedAt is null; i++) { t.F.RequestedWarp = 10; t.P.Tick(); }
        var passed = t.C.State.Strays[offer.Stray.Id]; Assert.NotNull(passed.PassedAt); Assert.InRange(passed.Distance!.Value, 0, 5e6); Assert.Equal("Voyager", passed.By);
        Assert.Equal(1, t.C.State.Statistics["straysPassed"]); Assert.Null(t.C.State.Detour); Assert.Contains("1 of 3", t.C.Checklist("lost-property")[0].Reading);
        t.F.RequestedWarp = 1; Assert.True(t.P.Steer("Rust", 60000), string.Join('\n', t.P.Journal));
        Assert.True(t.P.Settle("Rust", 60000)); double spent = left - t.Left;
        // The same day, the same craft, and nobody turns round for anything.
        var plain = new Trip("sandpiper", "Rust", 3); left = plain.Left; Assert.True(plain.P.Steer("Rust", 60000) && plain.P.Settle("Rust", 60000)); double usual = left - plain.Left;
        output.WriteLine($"{spent:0} m/s with it and {usual:0} without, {found} found\n" + string.Join('\n', t.P.Journal) + "\n--\n" + string.Join('\n', plain.P.Journal));
        Assert.InRange(spent - usual, -40, offer.Detour.Cost + 40);
    }

    [Fact]
    public void WhatIsFoundDoesNotHangOnTheWarp()
    {
        string Found(long warp, double days)
        {
            var t = new Trip("sandpiper", "Rust", 3, warp); double end = t.Now + days * Day; while (t.Now < end) t.Coast(() => t.Now >= end);
            return string.Join("; ", t.C.State.Strays.Select(s => $"{s.Key} {s.Value.Name} {s.Value.FoundAt / Day:0}"));
        }
        string fast = Found(1000000, 160); output.WriteLine(fast); Assert.NotEqual("", fast); Assert.Equal(fast, Found(10000, 160));
    }

    [Fact]
    public void WhoeverTakesNoNoticeArrivesAsBefore()
    {
        var with = new Trip("sandpiper", "Rust", 3); while (with.F.Vessel.Parent.Name == "Sun" && with.Now < 400 * Day) with.Coast(() => with.F.Vessel.Parent.Name != "Sun");
        // The same flight in a world in which nobody ever put a camera on it.
        var sky = new Trip("sandpiper", "Rust", 3); double fuel = sky.Left; var orbit = sky.F.Telemetry.Orbit!.Elements; with.C.State.Strays.Count.ToString(); Assert.NotEmpty(with.C.State.Strays);
        Assert.Equal(fuel, with.Left, 1e-6); Assert.Equal(0, with.C.State.Statistics.GetValueOrDefault("straysPassed")); Assert.Null(with.C.State.Detour);
        Assert.Contains(with.C.State.Active.Keys, k => k == "lost-property"); output.WriteLine($"{with.C.State.Strays.Count} found, all of them ignored; {orbit.SemiMajorAxis:E3}");
    }

    [Fact]
    public void ACraftWithoutACameraSeesNothing()
    {
        var t = new Trip("sandpiper", "Rust", 3, without: "camera"); Assert.False(t.Coast(() => t.Now > 300 * Day)); Assert.Empty(t.C.State.Strays); Assert.NotNull(t.C.Strays.Route); Assert.Empty(t.C.Strays.Offers);
    }

    [Fact]
    public void ADetourSurvivesASaveAndAnOldSaveHasNone()
    {
        var t = new Trip("sandpiper", "Rust", 3); Assert.True(t.Coast(() => false)); var offer = t.C.Strays.Offers[0]; Assert.Null(t.C.Visit(t.F, offer.Stray.Id)); t.Wait(2);
        string saved = t.C.Save(t.F); var again = Campaign.Load(Core, saved, out var flight); Assert.Equal(saved, again.Save(flight)); again.Strays.AtOnce = true;
        Assert.Equal(offer.Stray.Id, again.State.Detour!.Id); for (int i = 0; i < 3; i++) { flight!.Tick(); again.Observe(flight); }
        Assert.Equal(offer.Name, again.Visiting!.Value.Name); Assert.Contains(again.Strays.Offers, o => o.Stray.Id == offer.Stray.Id);
        // A career from before there were any.
        var json = JsonNode.Parse(saved)!; int gone = 0; void Strip(JsonNode? n) { if (n is JsonObject o) { foreach (string k in new[] { "strays", "Strays", "detour", "Detour" }) if (o.Remove(k)) gone++; foreach (var (_, v) in o.ToArray()) Strip(v); } else if (n is JsonArray a) foreach (var v in a) Strip(v); }
        Strip(json); Assert.True(gone >= 2); var old = Campaign.Load(Core, json.ToJsonString(), out var older); Assert.Empty(old.State.Strays); Assert.Null(old.State.Detour); old.Strays.AtOnce = true;
        for (int i = 0; i < 3; i++) { older!.Tick(); old.Observe(older); } Assert.NotNull(old.Strays.Route);
    }

    [Fact]
    public void AMissedOneIsForgottenAndTheFlightGoesOn()
    {
        var t = new Trip("sandpiper", "Rust", 3); Assert.True(t.Coast(() => false)); var offer = t.C.Strays.Offers[0]; Assert.Null(t.C.Visit(t.F, offer.Stray.Id)); t.F.Plan.Clear();
        double end = offer.Detour.PassAt + 3 * Day; while (t.Now < end) t.Coast(() => t.Now >= end); Assert.Null(t.C.State.Detour); Assert.Null(t.C.State.Strays[offer.Stray.Id].PassedAt);
        Assert.NotNull(t.C.Visit(t.F, "nobody")); Assert.Null(t.C.State.Detour);
    }

    /// <summary>With no world ahead there is nothing to be late for, and the push is all it costs.</summary>
    [Fact]
    public void ACraftThatIsGoingNowherePaysOnlyForThePush()
    {
        var sky = World(); var home = sky["Terra"].ParentRelativeState(0); var orbit = OrbitalMechanics.FromStateVectors(home.Position * 1.12, home.Velocity * .97, sky["Sun"].GravitationalParameter, 0);
        var seen = Detours.Along(new(sky["Sun"], orbit, null, orbit.Period), StrayField.All(Core, sky, "Terra", 5), Day, 1, _ => false, default); Assert.NotEmpty(seen);
        Assert.All(seen, s => { Assert.Equal(0, s.Detour.Back); Assert.Equal(s.Detour.Push, s.Detour.Cost); });
    }
}
