using System.Linq;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>What the space centre's window shows has to be the sky the next flight will find, and looking must not change it.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignPreviewTests
{
    private const double Day = 21600;
    private static readonly string[] Craft = ["command-XS", "tank-XS", "starter-XS"];
    private readonly Campaign _c = Campaign.New(ContentDatabase.LoadDefault(), 3);

    private void FlyAndComeBack(string name)
    {
        _c.State.Funds = 1e6; var flight = _c.BeginFlight(new(CampaignWorld.Stack(Craft), name)); _c.EndFlight(flight);
    }
    private FlightSession Look() => _c.Preview(CampaignWorld.Stack(Craft));

    [Fact]
    public void Before_the_first_launch_everything_is_as_it_was_found()
    {
        _c.State.TimeSeconds = 3 * Day; string before = _c.State.ToJson(); var view = Look();
        Assert.Equal(_c.Content.World.Build().Bodies.Select(b => b.Name), view.System.Bodies.Select(b => b.Name));
        // The world's clock starts at the hour of the first launch, not at 0.
        var pad = new FlightSession(_c.Content.Database, _c.Content.World, CampaignWorld.Stack(Craft), LaunchKind.Pad, "Pad", _c.Content.Rules.HomeSite);
        Assert.Equal(3 * Day, view.Clock.CurrentSeconds - pad.Clock.CurrentSeconds, .05); Assert.Equal(before, _c.State.ToJson());
    }

    [Fact]
    public void It_shows_the_moon_that_broke_since_the_last_flight_and_leaves_the_career_alone()
    {
        FlyAndComeBack("One"); _c.State.Events.Add(new("ring-maker", _c.State.TimeSeconds));
        // An event set starts with a launch, never because somebody looked out of the window.
        Assert.Null(Look().Bodies.Events); Assert.Null(_c.State.Events[^1].StartedAt);
        var pad = _c.Launcher; _c.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName);
        FlyAndComeBack("Two"); _c.Launcher = pad; Assert.Contains("Two", _c.State.Vessels.Keys);
        Assert.NotNull(_c.State.Events[^1].StartedAt); Assert.Contains(Look().System.Bodies, b => b.Name == "Morsel");

        _c.State.TimeSeconds += 12 * Day; string before = _c.State.ToJson(); var view = Look();
        Assert.DoesNotContain(view.System.Bodies, b => b.Name == "Morsel"); Assert.Contains(view.System.Bodies, b => b.Name == "Crumb");
        Assert.Equal("Goliath", Assert.Single(view.Bodies.DebrisFields).Parent.Name);
        Assert.Equal(before, _c.State.ToJson());

        // With a craft in the world, one encounter between worlds would take the engine minutes. Nobody waits that long for a window.
        Assert.Equal("On display", Assert.Single(view.Crafts).VesselName); Assert.Single(view.Controller.Vessels);

        // The next launch finds the same sky.
        var flight = _c.BeginFlight(new(CampaignWorld.Stack(Craft), "Three"));
        Assert.Equal(view.Clock.TickCount, flight.Clock.TickCount); Assert.Equal(view.System.Bodies.Select(b => b.Name), flight.System.Bodies.Select(b => b.Name));
        double t = view.Clock.CurrentSeconds; Assert.Equal(view.System["Crumb"].AbsolutePosition(t), flight.System["Crumb"].AbsolutePosition(t));
    }

    [Fact]
    public void A_crater_of_an_earlier_flight_is_still_there()
    {
        _c.State.Funds = 1e6; var flight = _c.BeginFlight(new(CampaignWorld.Stack(Craft), "One"));
        flight.Bodies.AddCrater(flight.System["Rust"], new Crater(new(0, 0, 1), 4000, 600, 90)); _c.EndFlight(flight); _c.State.TimeSeconds += Day;
        Assert.Equal(4000, Assert.Single(Look().System["Rust"].Craters).RadiusMeters);
    }
}
