using System;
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

namespace Game.Tests;

/// <summary>When a craft counts as gone to another star, what is said of it at home, and what waits at the other end.</summary>
public sealed class LeavingTests
{
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private static readonly Neighbour Star = Heavens.Around(Content, Content.Get<WorldDefinition>("systems", "sol")).First(n => n.System == "kitchen");

    private static Campaign After(string ending, bool open = true)
    { var c = Campaign.Load(Content, SwingTests.Careers[ending], out _); c.State.Funds += 1e5; if (open) c.State.Flags["ps"] = "true"; c.Changed(); c.TakeLines(); return c; }

    /// <summary>A flight whose craft is somewhere round the Sun, going off with this speed left over and so far off the way.</summary>
    private static FlightSession Going(ref Campaign c, string name, double excess, double degrees = 0, string? stock = null)
    {
        c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName, o.Site); var s = c.BeginFlight(new(c.Content.Parts.Catalog.Build(stock is null ? CareerPlayer.Postscript(Content) : Content.Get<CraftDesign>("crafts", stock)), name)); double now = s.Clock.CurrentSeconds; var sun = s.System["Sun"];
        double off = degrees * Math.PI / 180; Vec3d side = Vec3d.Cross(Star.Way, Vec3d.UnitX).Normalized(), way = Star.Way * Math.Cos(off) + side * Math.Sin(off), from = s.System["Terra"].AbsoluteState(now).Position - sun.AbsoluteState(now).Position + way * 8e9;
        // Nothing left over: it goes round the Sun as Terra does.
        var speed = excess > 0 ? Swing.Toward(sun.GravitationalParameter, from, way, excess)!.Value : Vec3d.Cross(Vec3d.UnitY, from).Normalized() * Math.Sqrt(sun.GravitationalParameter / from.Length);
        var path = OrbitalMechanics.FromStateVectors(from, speed, sun.GravitationalParameter, now); var save = JsonNode.Parse(c.Save(s))!; var flight = JsonNode.Parse((string)save["session"]!)!; var world = JsonNode.Parse((string)flight["simulation"]!)!;
        var vessel = world["Vessels"]!.AsArray().First(v => (string?)v!["Name"] == name)!; vessel["Parent"] = "Sun"; var o = vessel["Orbit"]!;
        (o["A"], o["E"], o["I"], o["Raan"], o["ArgPe"], o["MeanAnomalyAtEpoch"], o["Epoch"]) = (path.SemiMajorAxis, path.Eccentricity, path.Inclination, path.LongitudeOfAscendingNode, path.ArgumentOfPeriapsis, path.MeanAnomalyAtEpoch, path.EpochSeconds);
        flight["simulation"] = world.ToJsonString(); save["session"] = flight.ToJsonString(); c = Campaign.Load(Content, save.ToJsonString(), out s!); Assert.Equal("Sun", s!.Vessel.Parent.Name); return s;
    }

    [Fact]
    public void NobodySpeaksOfItBeforeItsTime()
    {
        var c = After("went to meet it", false); Assert.DoesNotContain(c.AvailableMissions, m => m.Id.StartsWith("ps", StringComparison.Ordinal)); var s = Going(ref c, "Early", 3000);
        Assert.Null(c.Onward); Assert.Null(c.Beyond); Assert.NotNull(c.DepartureProblem(s)); Assert.Throws<InvalidOperationException>(() => c.Depart(s)); Assert.Equal(FlightOutcome.LeftInOrbit, c.EndFlight(s).Entry.Outcome);
    }

    [Theory, InlineData(0, 0, "stays with the Sun"), InlineData(1500, 0, "too slow"), InlineData(5600, 0, "too fast"), InlineData(3000, 4, "4° past The Kitchen"), InlineData(3000, .8, null), InlineData(2100, 0, null), InlineData(4900, 0, null)]
    public void ItIsOnlyGoneWhenItGoesThere(double excess, double degrees, string? problem)
    {
        var c = After("pushed Luna"); var s = Going(ref c, "Postscript", excess, degrees); if (problem is null) Assert.Null(c.DepartureProblem(s)); else { Assert.Contains(problem, c.DepartureProblem(s)); Assert.Throws<InvalidOperationException>(() => c.Depart(s)); Assert.True(c.InFlight); }
    }

    [Theory, InlineData("pushed Luna"), InlineData("brought them home"), InlineData("went to meet it")]
    public void ItGoesAndHomeGoesOn(string ending)
    {
        var c = After(ending); c.State.Opened.Add("ps"); c.Changed(); c.Accept("ps"); var s = Going(ref c, "Postscript", 3000); double date = c.State.TimeSeconds, funds = c.State.Funds; string stock = string.Join(",", c.State.Vessels.Keys.Order()); c.TakeLines(); var report = c.Depart(s);
        Assert.Equal(FlightOutcome.Gone, report.Entry.Outcome); Assert.Contains("ps", report.Missions.Select(m => m.Id).Concat(c.State.Completed.Keys)); Assert.Equal("true", c.State.Flag("thrown")); Assert.False(c.InFlight); Assert.Equal(date, c.State.TimeSeconds); Assert.Equal(funds, c.State.Funds); Assert.Equal(stock, string.Join(",", c.State.Vessels.Keys.Order()));
        // What is said about it at home, and what lies between here and there.
        var word = report.Farewell!; Assert.Equal(("Postscript", "The Kitchen"), (word.Vessel, word.Star)); Assert.InRange(word.Speed, 2950, 3050); Assert.Equal(c.State.Places["kitchen"].YearsLater, word.Years); Assert.NotEmpty(word.Text); Assert.Contains(word.Between, line => line.Contains(word.Years.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)); Assert.DoesNotContain(word.Between, line => line.Contains('{'));
        // Nobody promises to keep an eye on it, and nothing over there is work for anybody here.
        Assert.DoesNotContain(c.TakeLines(), l => l.DialogueId.StartsWith("end-orbit", StringComparison.Ordinal)); Assert.DoesNotContain(c.ActiveMissions.Concat(c.AvailableMissions), m => m.Place is not null); Assert.InRange(c.State.Places["kitchen"].YearsLater, 3.0e6, 3.4e6);
        c = Campaign.Load(Content, c.Save(), out _); s = c.ResumeFlight("Postscript"); s.Tick(); c.Observe(s); Assert.Equal(["ps-catch"], c.ActiveMissions.Select(m => m.Id)); Assert.Null(c.Onward); Assert.Equal("The Cruet", s.Vessel.Parent.Name);
        // Its own way in: past the wrong side of the big one, and out again if nobody does anything.
        var legs = TrajectoryPredictor.Predict(s.Vessel.Parent, s.Vessel.Orbit!, s.Clock, s.Clock.Now, 4); Assert.Equal("Tureen", legs[1].Body.Name); Assert.True(legs[2].Elements.IsHyperbolic);
        // It is flown from there on like anything else, and going home in between loses nothing.
        string text = c.Save(s); var again = Campaign.Load(Content, text, out var same); Assert.Equal(text, again.Save(same)); c.EndFlight(s); Assert.DoesNotContain(c.ActiveMissions.Concat(c.AvailableMissions), m => m.Place is not null); Assert.Contains("ps-catch", c.State.Active.Keys);
        s = c.ResumeFlight("Postscript"); s.Tick(); c.Observe(s); Assert.Equal(["ps-catch"], c.ActiveMissions.Select(m => m.Id));
    }

    /// <summary>Somebody who has only a generator aboard hears of it in the hangar, and again before it is too late.</summary>
    [Fact]
    public void NothingWakesUpWithoutLight()
    {
        var c = After("pushed Luna"); c.State.Opened.Add("ps"); c.Changed(); c.Accept("ps"); FlightRequest Of(CraftDesign d) => new(c.Content.Parts.Catalog.Build(d), "Trial");
        Assert.Contains(c.PlanFlight(Of(Content.Get<CraftDesign>("crafts", "plumb-line"))).Warnings, w => w.Contains("solar panels", StringComparison.Ordinal)); Assert.Empty(c.PlanFlight(Of(CareerPlayer.Postscript(Content))).Warnings); Assert.DoesNotContain(c.PlanFlight(Of(Content.Get<CraftDesign>("crafts", "gnat"))).Warnings, w => w.Contains("solar", StringComparison.Ordinal));
        var s = Going(ref c, "Asleep", 3000, stock: "plumb-line"); Assert.Contains("solar panels", c.DepartureProblem(s)); c.EndFlight(s); s = Going(ref c, "Awake", 3000); c.Depart(s); s = c.ResumeFlight("Awake"); var craft = s.Active.Loadout;
        Assert.All(Enumerable.Range(0, craft.Parts.Count), i => Assert.Equal(craft.Parts[i].Definition.GeneratorWatts > 0, craft.Status[i].Broken));
    }

    /// <summary>Another can be sent. It comes in after the first, and the first is still there.</summary>
    [Fact]
    public void AnotherCanBeSent()
    {
        var c = After("brought them home"); var s = Going(ref c, "Postscript", 3000); c.Depart(s); double years = c.State.Places["kitchen"].YearsLater; s = c.ResumeFlight("Postscript"); for (int i = 0; i < 400; i++) { s.RequestedWarp = 100000; s.Tick(); c.Observe(s); }
        c.EndFlight(s); double then = c.State.Places["kitchen"].TimeSeconds; s = Going(ref c, "Postscript 2", 2600); c.Depart(s); var place = c.State.Places["kitchen"]; Assert.Equal(["Postscript", "Postscript 2"], place.Vessels.Keys); Assert.Equal(years, place.YearsLater); Assert.True(place.TimeSeconds > then);
        s = c.ResumeFlight("Postscript 2"); Assert.Equal(2, s.Flyable.Count()); Assert.Equal("The Cruet", s.Vessel.Parent.Name);
    }

    [Fact]
    public void TheDataIsSound() => Assert.Empty(ContentValidation.Run(Content));
}
