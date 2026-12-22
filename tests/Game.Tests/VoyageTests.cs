using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The third act's flights, each its own kind of flying, by the rules a player has. Whole careers fly them too, but only when asked to (<see cref="CareerPlaythroughTests"/>).</summary>
public sealed class VoyageTests(ITestOutputHelper output)
{
    private CareerPlayer Begin(params string[] done)
    {
        var content = ContentDatabase.LoadDefault(); var c = Campaign.New(content, 7); c.State.Funds = 400000; c.State.Science = 0; c.State.Act = 3; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.State.Closed.UnionWith(c.Content.Missions.Values.Where(m => m.Act < 3 || m.Choices.Count > 0).Select(m => m.Id)); c.State.Active.Clear(); c.Played(done);
        return new(content, saved: c.Save());
    }
    private void Told(CareerPlayer p, bool done) { foreach (string line in p.Log) output.WriteLine(line); Assert.True(done); Assert.DoesNotContain(p.Flights, f => !f.Went); }

    /// <summary>Two craft from one launch: the stone falls into Veil and talks by way of the ship, which then goes on to Cinder.</summary>
    [Fact]
    public void TheStoneTalksThroughItsShipAndTheShipGoesOn()
    {
        var p = Begin("postcards-from-rust", "combed-sand", "the-leak"); bool done = p.Play(c => c.State.Completed.ContainsKey("forty-one-seconds"), 12); Told(p, done);
        Assert.Equal("heard", p.C.State.Flag("veil")); Assert.Equal(["Plumb Line", "Plumb Line probe 1"], p.Flights.Select(f => f.Craft)); Assert.True(p.Flights[1].Cost == 0);
        Assert.True(p.C.State.Vessels["Plumb Line"].Landed); Assert.Equal("Cinder", p.C.State.Vessels["Plumb Line probe 1"].Body);
    }

    /// <summary>One ship that stays: into orbit, a moon coming apart from close by, and up to the larger piece of it.</summary>
    [Fact]
    public void OneShipStaysAtGoliathForAllOfIt()
    {
        var p = Begin("postcards-from-rust", "combed-sand", "the-leak", "into-the-kettle", "forty-one-seconds"); bool done = p.Play(c => c.State.Completed.ContainsKey("crumb"), 12); Told(p, done);
        Assert.Single(p.Flights.Select(f => f.Craft).Distinct()); Assert.Equal(3, p.Flights.Count); Assert.Equal("true", p.C.State.Flag("front-row"));
        // It is among the remains now. That must not hold up whatever is flown next.
        double day = p.Today; p.C.AdvanceTime(100 * Units.DaySeconds); Assert.Equal(100, p.Today - day, 1);
    }

    /// <summary>Two launches, one long push: the scales are too heavy for the rocket that brings them up.</summary>
    [Fact]
    public void TheScalesArePushedToSable()
    {
        var p = Begin("postcards-from-rust", "combed-sand", "the-leak", "into-the-kettle", "forty-one-seconds", "the-big-one", "weather-at-goliath", "crumb", "three-small-worlds");
        bool done = p.Play(c => c.State.Completed.ContainsKey("past-the-last-light"), 12); Told(p, done);
        Assert.Equal(["Steelyard", "Clydesdale"], p.Flights.Select(f => f.Craft)); Assert.Equal("well", p.C.State.Flag("weighed")); Assert.Equal("Sable", p.C.State.Vessels["Steelyard"].Body);
        Assert.True(p.Flights.Sum(f => f.Hours) < 3, $"{p.Flights.Sum(f => f.Hours):0.0} hours at the controls");
    }
}
