using System;
using System.Diagnostics;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The story against the real solar system and its real events. Flying is skipped; what the universe does, and what everybody makes of it, is not.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignStoryTests(ITestOutputHelper output)
{
    private const double Day = 21600;
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private Campaign _c = null!;

    private FlightSession Fly(string name, LaunchKind kind, params string[] crew)
    {
        _c.Launcher = o => new(o.Content, o.World, o.Craft, kind, o.VesselName, o.Site);
        return _c.BeginFlight(new(_c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", crew.Length > 0 ? "first-light" : "switchboard")), name, crew));
    }
    private void Watch(FlightSession s, string sign, double days)
    {
        double end = s.Clock.CurrentSeconds + days * Day; var watch = Stopwatch.StartNew();
        while (!_c.State.Flags.ContainsKey(sign) && s.Clock.CurrentSeconds < end) { s.RequestedWarp = 1000000; s.Tick(); _c.Observe(s); }
        output.WriteLine($"-- {sign} on day {s.Clock.CurrentSeconds / Day:0.0}, {watch.ElapsedMilliseconds} ms"); Say(); Assert.Contains(sign, _c.State.Flags.Keys);
    }
    private void Say() { foreach (var l in _c.TakeLines()) output.WriteLine($"  [{l.DelaySeconds:0.0}] {l.SpeakerName}: {l.Text}"); }

    [Fact]
    public void TheRocksFallOnScheduleAndTheirCratersStay()
    {
        _c = Campaign.New(Content, 3); _c.State.Funds = 1e7; foreach (string id in _c.Content.Tech.Keys) _c.State.Tech.Add(id);
        _c.Played("first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back", "sideways", "somebody-in-it", "go-back-for-it"); _c.TakeLines();

        _c.Accept("first-light"); var s = Fly("Watcher", LaunchKind.Orbit); Watch(s, "seen.first-light-strike", 3); _c.EndFlight(s); Say();
        Assert.Contains("first-light", _c.State.Completed.Keys); Assert.Equal(2, _c.State.Act);

        _c.Played("round-the-back", "the-long-look", "soft-hands", "cass-down-there"); _c.Accept("weather-station");
        s = Fly("Lookout", LaunchKind.Orbit); Assert.Single(s.System["Terra"].Craters); Watch(s, "seen.stray-5-strike", 100);
        Assert.Equal((3, 3), (s.System["Terra"].Craters.Count, s.System["Luna"].Craters.Count)); _c.EndFlight(s); Say();

        _c.Played("weather-station", "working-backwards"); _c.Choose("what-to-say", "publish");
        _c.Played("postcards-from-rust", "into-the-kettle", "combed-sand", "forty-one-seconds", "the-big-one", "three-small-worlds"); _c.Accept("weather-at-goliath");
        s = Fly("Ringside", LaunchKind.Orbit); Assert.Equal(3, s.Crafts.Count); Watch(s, "seen.morsel-breaks", 20); _c.EndFlight(s); Say(); Assert.Contains("weather-at-goliath", _c.State.Completed.Keys);

    }

    [Fact]
    public void TheVisitorTakesLunaAndTheEpilogueKnowsIt()
    {
        _c = Campaign.New(Content, 3); _c.State.Funds = 1e7; _c.State.Act = 4; foreach (string id in _c.Content.Tech.Keys) _c.State.Tech.Add(id);
        _c.Played("first-hop", "first-light", "what-to-say", "past-the-last-light"); _c.Accept("first-sight"); _c.Played("first-sight");
        _c.Choose("the-last-window", "send-the-probe"); Say(); _c.EndFlight(Fly("Gap", LaunchKind.Orbit));
        _c.Played("through-the-gap"); foreach (string flag in new[] { "window-flown", "visitor-measured" }) _c.State.Flags[flag] = "true"; _c.Changed();
        _c.Accept("closest-approach"); _c.AdvanceTime(815 * Day);
        var s = Fly("Balcony", LaunchKind.Orbit, "rendell"); Assert.Equal(["Balcony", "Gap"], s.Crafts.Select(c => c.VesselName).Order());
        string save = _c.Save(s); _c = Campaign.Load(Content, save, out var again); Assert.Equal(save, _c.Save(again)); s = again!;
        Watch(s, "seen.visitor-gone", 60); Assert.Contains("lost.Luna", _c.State.Flags.Keys); _c.EndFlight(s); Say();
        Assert.Contains("closest-approach", _c.State.Completed.Keys); Assert.DoesNotContain(_c.AvailableMissions, m => m.Bodies.Contains("Luna"));

        // The next rocket leaves from under the ring, not from a world put back the way it was.
        s = Fly("Fence", LaunchKind.Pad); Assert.DoesNotContain(s.System.Bodies, b => b.Name == "Luna"); Assert.Single(s.Bodies.DebrisFields);
        Assert.Equal(FlightSituation.Prelaunch, s.Telemetry.Situation); Assert.Equal(3, s.Crafts.Count);
        var epilogue = _c.Compose("epilogue").Paragraphs.Select(p => p.Text).ToArray(); foreach (string p in epilogue) output.WriteLine("  " + p);
        Assert.Contains(epilogue, p => p.StartsWith("Item: one moon, lost.", StringComparison.Ordinal)); Assert.Contains(epilogue, p => p.Contains("It closes.", StringComparison.Ordinal));
    }
}
