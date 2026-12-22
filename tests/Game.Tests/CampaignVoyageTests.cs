using System;
using System.Linq;
using Engine.Core;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>One mission of each earlier act, flown from the pad on stock craft in the real solar system, by the burns the transfer planner suggests.</summary>
public sealed class CampaignVoyageTests(ITestOutputHelper output)
{
    private readonly ContentDatabase _content = ContentDatabase.LoadDefault();
    private Campaign _c = null!;

    private void Story(int act, params string[] played)
    {
        _c = Campaign.New(_content, 5); _c.State.Funds = 4e5; _c.State.Act = act; foreach (string id in _c.Content.Tech.Keys) _c.State.Tech.Add(id);
        _c.Played(played); _c.TakeLines();
    }
    private Autopilot Launch(string craft, out FlightSession flight, params string[] crew)
    { var session = flight = _c.BeginFlight(new(_c.Content.Parts.Catalog.Build(_content.Get<CraftDesign>("crafts", craft)), "Voyager", crew)); return new(session) { Watch = _ => _c.Observe(session) }; }
    private void Done(Autopilot pilot, FlightSession flight, params string[] missions)
    {
        foreach (string line in pilot.Journal) output.WriteLine("   " + line); _c.EndFlight(flight); foreach (var l in _c.TakeLines()) output.WriteLine($"     {l.SpeakerName}: {l.Text}");
        foreach (string id in missions) Assert.Contains(id, _c.State.Completed.Keys);
    }
    private static string Log(Autopilot pilot) => string.Join('\n', pilot.Journal);

    [Fact]
    public void ActOneSomebodyInIt()
    {
        Story(1, "first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back", "sideways"); _c.Accept("somebody-in-it");
        var pilot = Launch("first-light", out var flight, "rendell"); Assert.True(pilot.Ascend()); double end = flight.Clock.CurrentSeconds + 2.3 * flight.Telemetry.Orbit!.Elements.Period;
        Assert.True(pilot.Coast(() => flight.Clock.CurrentSeconds > end, 50) && pilot.Return()); Done(pilot, flight, "somebody-in-it");
    }

    [Fact]
    public void ActTwoCassDownThere()
    {
        Story(2, "first-hop", "first-light", "round-the-back", "the-long-look", "soft-hands"); _c.Accept("cass-down-there");
        var pilot = Launch("lunar-ferry", out var flight, "rendell"); Assert.True(pilot.Ascend(97000) && pilot.ToMoon("Luna") && pilot.LandNear(0, 69), Log(pilot));
        Assert.True(flight.CollectScience("sample")); pilot.Tick(); Assert.True(pilot.LeaveSurface() && pilot.HomeFrom("Luna"), Log(pilot)); Done(pilot, flight, "cass-down-there");
        Assert.Equal(1, _c.State.Completed["cass-down-there"].BonusesMet);
    }

    [Fact]
    public void ActThreeCombedSand()
    {
        // One lander does both Rust missions: the picture on the way past, and the boulder.
        Story(3, "first-hop", "first-light", "what-to-say"); _c.State.Flags["disclosure"] = "public"; _c.Accept("postcards-from-rust");
        var pilot = Launch("sandpiper", out var flight); Assert.True(pilot.Ascend(97000) && pilot.Voyage("Rust", 60000), Log(pilot)); Assert.True(flight.CollectScience("camera")); pilot.Tick();
        Assert.True(pilot.Settle("Rust", 60000), Log(pilot)); _c.Choose("questions-from-the-floor", "ask-money"); _c.Accept("combed-sand"); Assert.True(pilot.Land(), Log(pilot));
        for (int i = 0; i < 100; i++) pilot.Tick(); Assert.True(flight.CollectScience("camera")); pilot.Tick(); Done(pilot, flight, "postcards-from-rust", "combed-sand"); Assert.Equal(1, _c.State.Completed["combed-sand"].BonusesMet);
    }

    [Fact]
    public void ActThreeIntoTheKettle()
    {
        Story(3, "first-hop", "first-light", "what-to-say", "postcards-from-rust"); _c.State.Flags["disclosure"] = "public"; _c.Accept("into-the-kettle");
        var pilot = Launch("long-letter", out var flight); Assert.True(pilot.Ascend(97000) && pilot.Voyage("Veil", 200000), Log(pilot));
        // Straight in from the transfer it burns up at eighty kilometres. Stopped above the air and dropped, it lasts long enough to talk.
        Assert.True(pilot.Settle("Veil", 200000), Log(pilot)); pilot.Burn(SasMode.Retrograde, () => flight.Telemetry.OrbitalSpeed < 150 || flight.Telemetry.TotalDeltaV < 5);
        output.WriteLine($"   {flight.Telemetry.OrbitalSpeed:0} m/s at {flight.Telemetry.AltitudeDatum:0} m, {flight.Telemetry.TotalDeltaV:0} m/s left");
        Assert.True(pilot.Coast(() => _c.State.Completed.ContainsKey("into-the-kettle") || _c.State.Active["into-the-kettle"].Fulfilled, 10), Log(pilot) + $"\n{flight.Active.Condition} at {flight.Telemetry.AltitudeDatum:0} m, {flight.Telemetry.SurfaceSpeed:0} m/s"); Done(pilot, flight, "into-the-kettle");
    }
}
