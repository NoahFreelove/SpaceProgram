using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>A career in a system where worlds run into each other. No shipped story does that, but a mod may.</summary>
public sealed class CampaignCollisionTests
{
    private const double Day = 21600;
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private static Campaign Career(string events)
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e7; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id); c.TakeLines(); c.State.Events.Add(new(events, c.State.TimeSeconds)); return c;
    }
    private static FlightSession Fly(Campaign c, string name, LaunchKind kind)
    { c.Launcher = o => new(o.Content, o.World, o.Craft, kind, o.VesselName, o.Site); return c.BeginFlight(Order(c, name)); }
    private static FlightRequest Order(Campaign c, string name) => new(c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", "switchboard")), name);

    [Fact]
    public void WhenLunaComesDownOnTerraTheCareerSaysThatThereIsNowhereLeftToLaunchFrom()
    {
        var c = Career("luna-falls"); c.EndFlight(Fly(c, "On The Pad", LaunchKind.Pad)); c.EndFlight(Fly(c, "Up There", LaunchKind.Orbit)); var heard = new List<string>(); c.Noticed += n => heard.Add(n.Text);
        Assert.Null(c.GroundLost()); c.AdvanceTime(5 * Day); Assert.Contains(heard, t => t.StartsWith("Luna has come down on Terra")); Assert.Single(heard, t => t.Contains("Nothing can be launched from there"));
        Assert.Equal("true", c.State.Flag("lost.Luna")); Assert.Equal("true", c.State.Flag("remade.Terra")); Assert.Contains(c.PlanFlight(Order(c, "Next")).Problems, p => p.Contains("has melted"));
        c.AdvanceTime(Day); Assert.Single(heard, t => t.Contains("Nothing can be launched from there")); var again = Campaign.Load(Content, c.Save(), out _); Assert.NotNull(again.GroundLost());
    }

    [Fact]
    public void WhoIsFlyingWhenItHappensIsToldTooAndTheFlightCanBeEnded()
    {
        var c = Career("luna-falls"); var s = Fly(c, "Watcher", LaunchKind.Pad); var heard = new List<string>(); c.Noticed += n => heard.Add(n.Text);
        for (int i = 0; i < 100000 && s.Telemetry.Condition != HullCondition.Destroyed; i++) { s.RequestedWarp = s.Bodies.Collisions.Count > 0 ? 4 : 1000; s.Tick(); c.Observe(s); }
        Assert.Single(heard, t => t.Contains("Nothing can be launched from there")); Assert.Equal("true", c.State.Flag("remade.Terra")); c.EndFlight(s); Assert.False(c.InFlight); Assert.False(c.PlanFlight(Order(c, "Next")).CanLaunch);
    }

    [Fact]
    public void AMoonThatComesDownOnRustTakesNothingFromTheCareerButItself()
    {
        var c = Career("pebble-falls"); c.EndFlight(Fly(c, "Up There", LaunchKind.Orbit)); var heard = new List<string>(); c.Noticed += n => heard.Add(n.Text); c.AdvanceTime(2 * Day);
        Assert.Contains(heard, t => t.Contains("leaves a basin")); Assert.Equal("true", c.State.Flag("lost.Pebble")); Assert.Null(c.GroundLost()); Assert.True(c.PlanFlight(Order(c, "Next")).CanLaunch); Assert.Contains("Up There", c.State.Vessels.Keys);
        var s = Fly(c, "Next", LaunchKind.Pad); Assert.DoesNotContain(s.System.Bodies, b => b.Name == "Pebble"); Assert.Single(s.System["Rust"].Craters);
    }
}
