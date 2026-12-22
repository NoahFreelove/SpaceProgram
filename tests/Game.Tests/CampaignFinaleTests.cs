using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>The last act, flown: every launch leaves the pad on stock craft through the controls a player has, in the real solar system,
/// and the sky and the epilogue at the end have to agree with what was done.</summary>
/// <remarks>One class for each answer, with content of its own, so that they can run side by side.</remarks>
public abstract class CampaignFinale
{
    protected const double Day = 21600;
    protected readonly ContentDatabase Content = ContentDatabase.LoadDefault(); private readonly ITestOutputHelper output;
    protected readonly Campaign _c;
    protected CampaignFinale(ITestOutputHelper output) { this.output = output; _c = Begin(); } private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();
    private protected double Today => (_c.State.TimeSeconds - _c.State.Events.First(e => e.Id == "visitor").StartedAt!.Value) / Day;

    private Campaign Begin()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1.2e6; c.State.Act = 4; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        c.Played("first-hop", "first-light", "what-to-say", "past-the-last-light"); c.State.Flags["disclosure"] = "public"; c.State.Flags["credit"] = "halloran";
        while (c.Roster.Count(p => p.Role == CrewRole.Engineer) == 0) c.Hire(c.Candidates.First(p => p.Role == CrewRole.Engineer).Id);
        return c;
    }

    private protected CraftLoadout Craft(string id) => _c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", id));
    /// <summary>The world has to have been flown in once: a career starts with its first launch.</summary>
    private protected void Decide(string choice, string roof = "keep-it")
    {
        _c.EndFlight(_c.BeginFlight(new(Craft("firefly"), "Weathercock")));
        _c.Played("somewhere-to-put-the-kettle", "first-sight"); Say(); _c.Choose("the-last-window", choice); _c.Choose("the-roof", roof); Say();
        Assert.Contains(_c.State.Flags.Keys, k => k == "found.Visitor");
    }

    private protected Autopilot Launch(string craft, string name, out FlightSession flight, params string[] crew)
    {
        var plan = new FlightRequest(Craft(craft), name, crew); Assert.Empty(_c.PlanFlight(plan).Problems);
        output.WriteLine($"-- day {Today:0}, {_watch.Elapsed.TotalSeconds:0.0} s: {name} ({craft}), {_c.PlanFlight(plan).Cost:N0} cr"); var session = flight = _c.BeginFlight(plan);
        return new(session) { Watch = _ => _c.Observe(session) };
    }
    private protected void Land(Autopilot pilot, FlightSession flight, double longitude = 90) =>
        Assert.True(pilot.Ascend(97000) && pilot.ToMoon("Luna") && pilot.LandNear(longitude, 69), string.Join('\n', pilot.Journal) + "\n" + flight.Telemetry.Condition);
    private protected void Done(Autopilot pilot, FlightSession flight) { foreach (string line in pilot.Journal) output.WriteLine("   " + line); _c.EndFlight(flight); Say(); }
    private protected void Print(string line) => output.WriteLine(line);
    private protected void Say() { foreach (var l in _c.TakeLines()) output.WriteLine($"     {l.SpeakerName}: {l.Text}"); }

    private protected string[] Epilogue(bool luna)
    {
        _c.AdvanceTime((845 - Today) * Day); Say(); output.WriteLine($"-- the day after, {_watch.Elapsed.TotalSeconds:0.0} s"); Assert.Contains("closest-approach", _c.State.Completed.Keys); Assert.Equal(!luna, _c.State.Flags.ContainsKey("lost.Luna"));
        var pad = Launch("firefly", "Fence", out var flight); Assert.Equal(luna, flight.System.Bodies.Any(b => b.Name == "Luna")); Assert.Equal(luna ? 0 : 1, flight.Bodies.DebrisFields.Count); Done(pad, flight);
        var text = _c.Compose("epilogue").Paragraphs.Select(p => p.Text).ToArray(); foreach (string p in text) output.WriteLine("  | " + p); return text;
    }

    private protected void Fulfil(string mission) { _c.Accept(mission); var flight = _c.BeginFlight(new(Craft("firefly"), _c.UnusedName("Paper"))); _c.MarkFulfilled(mission); _c.EndFlight(flight); Assert.Contains(mission, _c.State.Completed.Keys); }

    private protected double Period() { var s = FlightSession.Load(Content, _c.State.World is null ? throw new InvalidOperationException() : WithCraft()); return s.System["Luna"].Orbit!.Value.Period; }
    private protected string WithCraft() { var saved = Campaign.Load(Content, _c.Save(), out _); return saved.BeginFlight(new(Craft("firefly"), "Sextant")).Save(); }
}

public sealed class CampaignFinalePushTests(ITestOutputHelper output) : CampaignFinale(output)
{
    [Fact]
    public void LunaCanBePushedOutOfTheWay()
    {
        Decide("push-luna"); string engineer = _c.Roster.First(p => p.Role == CrewRole.Engineer).Id;
        _c.Accept("the-heel"); var pilot = Launch("sandpiper", "Knock", out var flight); Land(pilot, flight); Assert.True(flight.CollectScience("seismometer")); pilot.Tick(); Done(pilot, flight);
        Assert.Contains("the-heel", _c.State.Completed.Keys); Assert.DoesNotContain(_c.AvailableMissions, m => m.Id == "one-arm");

        _c.AdvanceTime((41 - Today) * Day); _c.Accept("one-arm"); pilot = Launch("percheron", "Left", out flight); Land(pilot, flight); pilot.Tick(); Done(pilot, flight);
        Assert.Equal("one", _c.State.Flag("arms")); Assert.Throws<InvalidOperationException>(() => _c.Accept("the-other-arm"));
        _c.AdvanceTime((241 - Today) * Day); _c.Accept("the-other-arm"); pilot = Launch("percheron", "Right", out flight); Land(pilot, flight); pilot.Tick(); Done(pilot, flight);

        double before = Period(); _c.Accept("one-metre-per-second"); pilot = Launch("lunar-ferry", "Tricycle", out flight, engineer); Land(pilot, flight); pilot.Tick();
        Assert.Equal(("true", "early", "two"), (_c.State.Flag("luna-pushed"), _c.State.Flag("push"), _c.State.Flag("arms")));
        Assert.True(pilot.LeaveSurface() && pilot.HomeFrom("Luna"), string.Join('\n', pilot.Journal)); Done(pilot, flight);
        Assert.Equal(CrewStatus.Ready, _c.State.Crew[engineer].Status);

        var text = Epilogue(luna: true); double after = Period(); Print($"Luna goes round in {before / Day:0.000} days, then {after / Day:0.000}");
        // Her day stays what it was, so she no longer keeps one face to Terra.
        Assert.True(Math.Abs(after - before) > .02 * Day); Assert.Contains(text, p => p.Contains("minding her own business", StringComparison.Ordinal)); Assert.Contains(text, p => p.StartsWith("She turns now", StringComparison.Ordinal));
        Assert.Contains(text, p => p.StartsWith("Item: one hut, built to last a year. Every plate", StringComparison.Ordinal)); Assert.Contains(text, p => p.StartsWith("Item: one question.", StringComparison.Ordinal));
    }
}

public sealed class CampaignFinaleHomeTests(ITestOutputHelper output) : CampaignFinale(output)
{
    [Fact]
    public void TheHutCanBeEmptiedAndLunaKeptOnPaper()
    {
        Decide("empty-the-hut"); _c.Accept("three-seats"); _c.Accept("on-paper");
        var pilot = Launch("omnibus", "Three Seats", out var flight); Land(pilot, flight, 20); Assert.True(pilot.LeaveSurface() && pilot.HomeFrom("Luna"), string.Join('\n', pilot.Journal)); Done(pilot, flight);
        Assert.Contains("three-seats", _c.State.Completed.Keys);

        // One small lander takes the pictures from a steep orbit and then goes down on the side nobody can see.
        pilot = Launch("sandpiper", "Album", out flight); Assert.True(pilot.Ascend(97000) && pilot.ToMoon("Luna") && pilot.Tilt(65), string.Join('\n', pilot.Journal));
        Assert.True(flight.CollectScience("camera")); pilot.Tick(); Assert.True(pilot.LandWithin(0, 180, 150000), string.Join('\n', pilot.Journal)); Assert.True(flight.CollectScience("seismometer")); pilot.Tick(); Done(pilot, flight);
        Assert.DoesNotContain("on-paper", _c.State.Completed.Keys);
        pilot = Launch("lunar-ferry", "Pocket", out flight, "rendell"); Land(pilot, flight, 40); Assert.True(flight.CollectScience("sample")); pilot.Tick();
        Assert.True(pilot.LeaveSurface() && pilot.HomeFrom("Luna"), string.Join('\n', pilot.Journal)); Done(pilot, flight); Assert.Contains("on-paper", _c.State.Completed.Keys);

        var text = Epilogue(luna: false);
        Assert.Contains(text, p => p.StartsWith("Item: one moon, lost.", StringComparison.Ordinal)); Assert.Contains(text, p => p.Contains("Three crew, home.", StringComparison.Ordinal)); Assert.Contains(text, p => p.Contains("telephone number", StringComparison.Ordinal));
    }
}

public sealed class CampaignFinaleMeetTests(ITestOutputHelper output) : CampaignFinale(output)
{
    [Fact]
    public void SomebodyCanGoOutAndMeetTheVisitor()
    {
        Decide("go-and-meet-it"); _c.Accept("through-the-gap");
        var pilot = Launch("switchboard", "Doorbell", out var flight); Assert.True(pilot.Ascend(90000)); flight.ToggleSolarPanels(); Assert.True(pilot.Burn(SasMode.Prograde, () => pilot.Apoapsis > 1.5e7), "raise"); Assert.True(pilot.Coast(() => flight.Telemetry.AltitudeDatum > 1.42e7, 1000));
        _c.PerformScience(flight, "gravity-trace"); pilot.Tick(); Done(pilot, flight); Assert.Contains("through-the-gap", _c.State.Completed.Keys);

        _c.AdvanceTime((225 - Today) * Day); _c.Accept("alongside"); pilot = Launch("long-letter", "Alongside", out flight); double day0 = _c.State.Events.First(e => e.Id == "visitor").StartedAt!.Value;
        // Nothing from here on but what the trip panel says, and it knows no more than the panel in the cockpit does.
        Assert.True(pilot.Ascend(97000)); using var desk = new TripDesk(); desk.Go("Visitor"); desk.Due = flight.Clock.CurrentSeconds + _c.DueDate(_c.ActiveMissions.Single(m => m.Id == "alongside"))!.Value - _c.State.TimeSeconds;
        Assert.True(pilot.Travel(desk, "Visitor"), string.Join('\n', pilot.Journal)); Assert.Equal("Visitor", flight.Telemetry.BodyName); Assert.InRange(flight.Telemetry.AltitudeDatum, 2e6, 4e6); _c.PerformScience(flight, "gravity-trace"); pilot.Tick(); Print($"   beside it on day {(_c.State.TimeSeconds - day0) / Day:0}, {flight.Telemetry.OrbitalSpeed:N0} m/s"); Done(pilot, flight);
        Assert.Contains("alongside", _c.State.Completed.Keys);

        var text = Epilogue(luna: false);
        Assert.Contains(text, p => p.Contains("a little under twenty-five", StringComparison.Ordinal)); Assert.Contains(text, p => p.Contains("nobody has asked", StringComparison.Ordinal));
    }
}

public sealed class CampaignFinaleFailureTests(ITestOutputHelper output) : CampaignFinale(output)
{
    /// <summary>On paper, as the economy tests do it: what is asked here is what the day and the epilogue make of it.</summary>
    [Fact]
    public void AMetrePerSecondThatComesLateLeavesHerLimping()
    {
        Decide("push-luna"); foreach (string id in new[] { "the-heel", "one-arm" }) { _c.AdvanceTime(Math.Max(0, 41 - Today) * Day); Fulfil(id); }
        _c.AdvanceTime((715 - Today) * Day); Fulfil("one-metre-per-second"); Assert.Equal("late", _c.State.Flag("push"));
        var text = Epilogue(luna: true); Assert.Contains(text, p => p.Contains("she is limping", StringComparison.Ordinal)); Assert.Contains(text, p => p.StartsWith("Item: one hut, written off.", StringComparison.Ordinal));
    }

    [Fact]
    public void AnswersThatNeverArriveAreAnswersToo()
    {
        Decide("push-luna"); var text = Epilogue(luna: false); Assert.Contains(text, p => p.StartsWith("Item: one scheme to move the moon.", StringComparison.Ordinal)); Assert.Contains("still-a-direction", _c.State.Active.Keys.Concat(_c.AvailableMissions.Select(m => m.Id)));
    }

    [Fact]
    public void TheRentIsDueEveryMonthAndNobodyCanStopPayingIt()
    {
        double funds = _c.State.Funds; Decide("empty-the-hut", "sell-it"); Assert.InRange(_c.State.Funds, funds + 85000, funds + 90000);
        double rent = _c.Facilities.Single(f => f.Definition.Id == "the-rent").Definition.Upkeep; Assert.True(rent > 0); Assert.Equal(rent, _c.MonthlyUpkeep); Assert.Throws<InvalidOperationException>(() => _c.CloseFacility("the-rent"));
        // It takes what there is and never puts the account in the red.
        _c.State.Funds = 0; _c.State.Reputation = 0; _c.State.QuietMonths = 99; _c.AdvanceTime(_c.Content.Rules.MonthDays * Day * 3); Assert.Equal(0, _c.State.Funds); Assert.True(_c.State.Facilities["the-rent"]);
    }
}
