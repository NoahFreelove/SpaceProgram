using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Real missions, really flown: only throttle, steering, staging and warp are used.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignFlightTests(ITestOutputHelper output)
{
    private static readonly string[] Probe = ["command-XS", "tank-XS", "starter-XS"];
    private static readonly string[] Launcher = ["command-S", "tank-S", "tank-S", "tank-S", "gear-S", "starter-S", "decoupler-S", "adapter-S-M", "tank-M", "tank-M", "heavy-M"];
    private void Say(Campaign c) { foreach (var line in c.TakeLines()) output.WriteLine($"  [{line.DelaySeconds:0.0}] {line.SpeakerName}: {line.Text}"); }

    [Fact]
    public void TheFirstHopPaysOutAfterASoftLanding()
    {
        var campaign = CampaignWorld.New(); Say(campaign);
        Assert.Contains("first-hop", campaign.State.Active.Keys);
        double before = campaign.State.Funds; var craft = CampaignWorld.Stack(Probe);
        var plan = campaign.PlanFlight(new(craft, "Pathfinder")); Assert.True(plan.CanLaunch, string.Join(' ', plan.Problems));
        var flight = campaign.BeginFlight(new(craft, "Pathfinder")); var pilot = new TestPilot(campaign, flight);
        Assert.Equal(before - plan.Cost, campaign.State.Funds, 6);

        flight.Controls.Throttle = .7;
        Assert.True(pilot.Until(() => pilot.T.AltitudeTerrain > 520, 60, () => pilot.Steer(pilot.T.Up)));
        // The altitude is reached, but the landing bonus is still possible, so nothing is paid yet.
        Assert.True(campaign.State.Active["first-hop"].Fulfilled);
        Assert.Collection(campaign.Checklist("first-hop"), o => Assert.Equal(ObjectiveState.Done, o.State), b => { Assert.True(b.Bonus); Assert.Equal(ObjectiveState.Active, b.State); });
        Assert.True(pilot.Land(), $"touchdown {flight.Vessel.TouchdownSpeed}");
        Say(campaign);
        Assert.Contains("first-hop", campaign.State.Completed.Keys);
        Assert.Equal(1, campaign.State.Completed["first-hop"].BonusesMet);
        var report = campaign.EndFlight(flight); Say(campaign);
        Assert.Equal(FlightOutcome.Recovered, report.Entry.Outcome); Assert.True(report.Fraction > .9);
        Assert.Equal(before - plan.Cost + 5000 + 2000 + report.Refund, campaign.State.Funds, 6);
        Assert.Contains(campaign.AvailableMissions, m => m.Id == "sound-barrier");
    }

    /// <summary>Nobody should have to build, research or read anything before the first launch.</summary>
    [Fact]
    public void OnTheFirstMorningVargasSmallestRocketIsReadyAndDoesTheFirstJob()
    {
        var campaign = CampaignWorld.New(); FlightPlan Plan(string id) => campaign.PlanFlight(new(CampaignWorld.Stock(id), "Trial"));
        var ready = Game.Core.Vehicles.PartCatalog.StockCrafts(CampaignWorld.Content).Where(d => Plan(d.Id).CanLaunch).OrderBy(d => Plan(d.Id).Cost).Select(d => d.Id);
        Assert.Equal(["shuttlecock", "firefly"], ready); Assert.Empty(Plan("shuttlecock").Warnings);
        var flight = campaign.BeginFlight(new(CampaignWorld.Stock("shuttlecock"), "Shuttlecock")); var pilot = new TestPilot(campaign, flight); flight.Controls.Throttle = 1; flight.Stage();
        Assert.True(pilot.Until(() => pilot.T.VerticalSpeed < -30 && pilot.T.AltitudeTerrain < 2000, 300, () => { })); flight.DeployParachutes();
        Assert.True(pilot.Until(() => flight.Vessel.Mode == Engine.Sim.VesselMode.Landed, 300, () => { }));
        Assert.Contains("first-hop", campaign.State.Completed.Keys); Assert.Equal(1, campaign.State.Completed["first-hop"].BonusesMet);
        campaign.EndFlight(flight); Assert.Superset(new HashSet<string> { "sound-barrier", "seventy-kilometres" }, campaign.AvailableMissions.Select(m => m.Id).ToHashSet());
        // With both jobs in hand the next rocket up earns enough to learn something.
        campaign.Accept("sound-barrier"); campaign.Accept("seventy-kilometres"); Assert.Empty(Plan("firefly").Warnings);
    }

    /// <summary>Every launch used to be greeted with a list of all the other work on the board that this craft was never meant for.</summary>
    [Fact]
    public void TheRoomOnlyDoubtsACraftThatIsNoUseForAnythingOnTheBoard()
    {
        var campaign = CampaignWorld.New(); campaign.Played("first-hop", "seventy-kilometres"); campaign.Accept("sound-barrier"); campaign.Accept("sideways");
        IReadOnlyList<string> Doubts(string id) => campaign.PlanFlight(new(CampaignWorld.Stock(id), "Trial")).Warnings;
        Assert.Empty(Doubts("firefly")); Assert.Empty(Doubts("postcard")); Assert.Equal(2, Doubts("shuttlecock").Count);
        campaign.Played("sideways", "bring-it-back"); campaign.Accept("somebody-in-it"); foreach (var t in campaign.Content.Tech.Keys) campaign.State.Tech.Add(t);
        Assert.Empty(Doubts("postcard")); Assert.Contains("aboard", Assert.Single(Doubts("perch")));
    }

    /// <summary>The research room used to point at the dearest thing one could buy, which was never the next rocket.</summary>
    [Fact]
    public void TheNextDrawingLeadsToTheRocketTheNextJobNeeds()
    {
        var c = CampaignWorld.New(); Assert.Null(c.NextDrawing()); // the first rockets can be built from the first day
        foreach (string id in new[] { "first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back" }) c.Played(id);
        c.Accept("sideways"); c.State.Science = 1000; var steps = new List<string>();
        while (c.NextDrawing() is { } next)
        {
            Assert.Equal(TechStatus.Affordable, c.StatusOf(next.Tech)); Assert.Equal("sideways", next.Mission.Id); Assert.True(steps.Count < 10);
            steps.Add(next.Tech.Id); c.Unlock(next.Tech.Id);
        }
        Assert.NotEmpty(steps); var craft = c.Content.Database.All<CraftDesign>("crafts").Select(d => c.Content.Parts.Catalog.Build(d));
        Assert.Contains(craft, x => x.Parts.All(p => c.IsPartAvailable(p.Definition.Id)) && FlightSession.ComputeDeltaV(x, 1).Total >= c.Content.Missions["sideways"].Estimate.DeltaV);
    }

    /// <summary>Somebody who only did as told flew a thermometer through space for three minutes and brought it home unread.</summary>
    [Fact]
    public void AReadingAJobIsWaitingForSaysSoWhileItCanBeTaken()
    {
        var c = CampaignWorld.New(); foreach (string id in new[] { "first-hop", "sound-barrier", "seventy-kilometres" }) c.Played(id);
        c.Accept("bring-it-back"); var flight = c.BeginFlight(new(CampaignWorld.Stock("firefly"), "Reader")); var pilot = new TestPilot(c, flight);
        string? For() => c.Experiments(flight).Single(e => e.Experiment.Id == "temperature").Job;
        flight.Stage(); Assert.True(pilot.Until(() => pilot.T.AltitudeDatum > 20000, 200, Fly)); Assert.Null(For()); // the wrong place for it
        Assert.True(pilot.Until(() => pilot.T.AltitudeDatum > 71000, 200, Fly)); Assert.Equal("What It Is Like Up There", For());
        Assert.All(c.Experiments(flight).Where(e => e.Experiment.Id != "temperature"), e => Assert.Null(e.Job));
        c.PerformScience(flight, "temperature"); Assert.Null(For()); // once is enough
        void Fly() { if (flight.StageSpent && flight.Active.Loadout.RemainingStages.FirstOrDefault() is { DeployInstanceIds: null }) flight.Stage(); }
    }

    [Fact]
    public void OneRocketCanBreakTheSoundBarrierAndReachSpace()
    {
        var campaign = CampaignWorld.New(); campaign.Played("first-hop"); campaign.Accept("sound-barrier");
        var flight = campaign.BeginFlight(new(CampaignWorld.Stock("firefly"), "Louder")); var pilot = new TestPilot(campaign, flight); Say(campaign);
        flight.Controls.Throttle = 1;
        Assert.True(pilot.Until(() => !campaign.State.Active.TryGetValue("sound-barrier", out var m) || m.Fulfilled, 90, pilot.Climb), $"{pilot.T.AltitudeDatum:N0} m, mach {pilot.T.Mach:0.00}, fuel {pilot.T.FuelKg:0}");
        if (campaign.State.Active.ContainsKey("sound-barrier")) campaign.Claim("sound-barrier"); // too high for the bonus, so take the pay now
        campaign.Accept("seventy-kilometres"); // while already on the way up
        Assert.True(pilot.Until(() => pilot.T.AltitudeDatum > 20000, 60, pilot.Climb));
        Assert.True(flight.CollectScience("thermometer")); pilot.Step(); // the player clicks the instrument; the campaign files the result
        var data = Assert.Single(campaign.State.Flight!.Data); Assert.Equal(("temperature", Situations.HighAir), (data.Experiment, data.Situation));
        Assert.Contains(campaign.Experiments(flight), e => e.Experiment.Id == "crew-report" && e.Blocked != "");
        // An instrument nobody brought is refused for that, wherever the craft is: the panel leaves it out by the reason.
        Assert.StartsWith("Needs", campaign.Experiments(flight).Single(e => e.Experiment.Id == "long-exposure").Blocked);
        Assert.True(pilot.Until(() => campaign.State.Completed.ContainsKey("seventy-kilometres"), 300, () =>
        { pilot.Climb(); flight.Controls.Throttle = pilot.T.Orbit is { ApoapsisAltitude: > 76000 } ? 0 : 1; }));
        Assert.Equal(1, campaign.State.Completed["seventy-kilometres"].BonusesMet);
        double science = campaign.State.Science, sent = campaign.Transmit(data.Id);
        Assert.Equal(science + sent, campaign.State.Science, 9); Assert.True(sent > 0);
        pilot.HandsOff(); flight.Controls.Sas = SasMode.Off;
        pilot.Until(() => false, 2000, () => flight.RequestedWarp = 10); Assert.False(pilot.Alive);
        var report = campaign.EndFlight(flight); Say(campaign);
        Assert.Equal(FlightOutcome.Destroyed, report.Entry.Outcome); Assert.Equal(0, report.Refund);
        Assert.Equal(2, report.Entry.Missions.Length);
    }

    [Fact]
    public void CassOrbitsTwiceAndComesHome()
    {
        var campaign = CampaignWorld.Rich(); campaign.Played("first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back");
        campaign.Accept("sideways"); campaign.TakeLines();
        var flight = campaign.BeginFlight(new(CampaignWorld.Stock("first-light"), "Marmalade", ["rendell"])); var pilot = new TestPilot(campaign, flight);
        Assert.True(pilot.ToOrbit(), $"{flight.Telemetry.Orbit}"); pilot.HandsOff(); pilot.Step();
        Assert.True(campaign.State.Completed.ContainsKey("sideways") || campaign.State.Active["sideways"].Fulfilled, string.Join(',', campaign.State.Active.Keys));
        // Complete the other half of the prerequisites in flight, then take on the crewed mission mid-orbit.
        campaign.State.Active.Remove("sideways"); campaign.Played("sideways"); campaign.Accept("somebody-in-it");
        string saved = campaign.Save(flight);
        campaign = Campaign.Load(CampaignWorld.Content, saved, out var restored); Assert.NotNull(restored); Assert.Equal(saved, campaign.Save(restored));
        flight = restored!; pilot = new(campaign, flight);
        Assert.True(pilot.Warp(() => campaign.Checklist("somebody-in-it")[2].State == ObjectiveState.Done, 5000, 50));
        Assert.True(flight.Clock.CurrentSeconds > 3800);
        Assert.True(pilot.Burn(() => -pilot.T.Velocity.Normalized(), () => pilot.T.Orbit is { PeriapsisAltitude: < 25000 }), "deorbit"); pilot.HandsOff();
        Assert.True(pilot.Warp(() => pilot.T.AltitudeDatum < 60000, 4000, 10));
        Assert.True(pilot.Land(), $"touchdown {flight.Vessel.TouchdownSpeed}");
        Say(campaign);
        Assert.Contains("somebody-in-it", campaign.State.Completed.Keys);
        var report = campaign.EndFlight(flight); Say(campaign);
        var cass = Assert.Single(report.Crew); Assert.Equal(CrewStatus.Ready, cass.Status); Assert.True(cass.Experience > 10);
        Assert.InRange(report.Fraction, .3, .97);
        Assert.Contains(campaign.AvailableMissions, m => m.Id == "first-light");
    }

    [Fact]
    public void ASpentStageCanBeLeftAndFoundAgain()
    {
        var campaign = CampaignWorld.Rich(); campaign.Played("first-hop", "sound-barrier", "seventy-kilometres", "sideways");
        campaign.Accept("go-back-for-it"); campaign.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName);
        var flight = campaign.BeginFlight(new(CampaignWorld.Stack(Launcher), "Fetch")); var pilot = new TestPilot(campaign, flight);
        for (int i = 0; i < 20; i++) pilot.Step();
        flight.Stage(); for (int i = 0; i < 50; i++) pilot.Step(); var stage = flight.Crafts.First(c => c.IsDebris);
        Vec3d Offset() => flight.VesselOf(stage).ParentRelativeState(flight.Clock.CurrentSeconds).Position - pilot.T.Position;
        Vec3d Drift() => flight.VesselOf(stage).ParentRelativeState(flight.Clock.CurrentSeconds).Velocity - pilot.T.Velocity;
        Vec3d away = -Offset().Normalized();
        Assert.True(pilot.Burn(() => away, () => Drift().Length > 25, .3)); pilot.HandsOff();
        Assert.True(pilot.Until(() => Offset().Length > 2100, 400, () => pilot.Steer(Offset().Normalized())));
        // Fly the closing velocity towards a braking profile until it is parked alongside.
        bool met = pilot.Until(() => campaign.State.Completed.ContainsKey("go-back-for-it"), 1500, () =>
        {
            double range = Offset().Length; Vec3d closing = Offset().Normalized() * (range < 70 ? 0 : Math.Min(20, (range - 50) * .05)), change = closing + Drift();
            if (change.Length > .3) { Steer(pilot, change.Normalized()); flight.Controls.Throttle = Vec3d.Dot(pilot.T.Orientation.Rotate(Vec3d.UnitY), change.Normalized()) > .99 ? Math.Clamp(change.Length * .05, .005, .4) : 0; }
            else pilot.HandsOff();
        });
        Say(campaign); Assert.True(met, $"range {Offset().Length:0} m, drift {Drift().Length:0.0} m/s; " + string.Join(" | ", campaign.State.Active.Keys));
        static void Steer(TestPilot p, Vec3d d) => p.Steer(d);
    }

    [Fact]
    public void BeingInFlightWhenTheSkyFallsEndsTheFirstAct()
    {
        var campaign = CampaignWorld.Rich(); campaign.Played("first-hop", "sound-barrier", "seventy-kilometres", "bring-it-back", "sideways", "somebody-in-it");
        campaign.Accept("first-light"); Assert.Contains(campaign.State.Events, e => e.Id == "first-light");
        var flight = campaign.BeginFlight(new(CampaignWorld.Stack(Launcher), "Watcher")); Assert.NotNull(campaign.State.Events.Single().StartedAt);
        var pilot = new TestPilot(campaign, flight); flight.Controls.Throttle = 1;
        Assert.True(pilot.Until(() => campaign.State.Active.TryGetValue("first-light", out var m) && m.Fulfilled, 60, () => pilot.Steer(pilot.T.Up)));
        Assert.Contains(flight.System["Terra"].Craters, c => c.RadiusMeters == 6000);
        var report = campaign.EndFlight(flight); Say(campaign);
        Assert.Contains(report.Missions, m => m.Id == "first-light");
        Assert.Equal(2, campaign.State.Act); Assert.True(campaign.State.Events[0].Over); Assert.Equal("true", campaign.State.Flags["seen.first-light-strike"]);
        Assert.Contains(campaign.AvailableMissions, m => m.Id == "round-the-back");
        // The hole is still there the next time anybody flies, and it is not news twice.
        campaign.AdvanceTime(5 * Units.DaySeconds); campaign.TakeLines(); var next = campaign.BeginFlight(new(CampaignWorld.Stack(Probe), "Next"));
        Assert.Single(next.System["Terra"].Craters); for (int i = 0; i < 100; i++) { next.Tick(); campaign.Observe(next); }
        Assert.DoesNotContain(campaign.TakeLines(), l => l.Text.Contains("plate", StringComparison.Ordinal));
    }

    [Fact]
    public void AProbeSwingsPastLunaAndCanBeResumedLater()
    {
        var campaign = CampaignWorld.Rich(); campaign.State.Act = 2; campaign.Played(campaign.Content.Missions.Values.Where(m => m.Act == 1).Select(m => m.Id).ToArray());
        campaign.Accept("round-the-back"); campaign.Launcher = o => new(o.Content, o.World, o.Craft, LaunchKind.Orbit, o.VesselName);
        var flight = campaign.BeginFlight(new(CampaignWorld.Stack("command-S", "tank-S", "tank-S", "vacuum-S"), "Postcard")); var pilot = new TestPilot(campaign, flight);
        double Lead()
        {
            double t = flight.Clock.CurrentSeconds; Vec3d luna = flight.System["Luna"].ParentRelativeState(t).Position, here = pilot.T.Position, n = Vec3d.Cross(here, pilot.T.Velocity).Normalized();
            double a = Math.Atan2(Vec3d.Dot(Vec3d.Cross(here, luna), n), Vec3d.Dot(here, luna)) * 180 / Math.PI; return (a + 360) % 360;
        }
        Assert.True(pilot.Until(() => Math.Abs(Lead() - 116) < 1.5, 4000, () => flight.RequestedWarp = 10)); flight.RequestedWarp = 1;
        Assert.True(pilot.Burn(() => pilot.T.Velocity.Normalized(), () => pilot.T.Orbit is null or { ApoapsisAltitude: > 11600000 })); pilot.HandsOff();
        Assert.False(campaign.State.Completed.ContainsKey("round-the-back"));

        // Leave it coasting, do something else for a while, and come back to it.
        Assert.Equal(FlightOutcome.LeftInOrbit, campaign.PreviewEnd(flight).Outcome); campaign.EndFlight(flight);
        Assert.True(campaign.State.Vessels.ContainsKey("Postcard")); double left = campaign.State.TimeSeconds;
        campaign.AdvanceTime(6000); string saved = campaign.Save();
        campaign = Campaign.Load(CampaignWorld.Content, saved, out var none); Assert.Null(none); Assert.Equal(saved, campaign.Save());
        double clock = flight.Clock.CurrentSeconds; flight = campaign.ResumeFlight("Postcard"); pilot = new(campaign, flight);
        Assert.Equal(clock + 6000, flight.Clock.CurrentSeconds, 1);
        bool passed = pilot.Warp(() => campaign.State.Active.TryGetValue("round-the-back", out var m) && m.Fulfilled || campaign.State.Completed.ContainsKey("round-the-back"), 60000, 1000);
        Say(campaign); Assert.True(passed, $"{flight.Telemetry.BodyName} {flight.Telemetry.AltitudeDatum:N0} {flight.Telemetry.Orbit}");
        Assert.Contains("Luna", campaign.State.Visited); Assert.True(campaign.State.TimeSeconds > left + 6000);
    }

    [Fact]
    public void EveryFlightHappensInTheSameUniverse()
    {
        var campaign = CampaignWorld.Rich(); FlightSession Launch(string name, LaunchKind kind, params string[] crew)
        { campaign.Launcher = o => new(o.Content, o.World, o.Craft, kind, o.VesselName, o.Site); return campaign.BeginFlight(new(CampaignWorld.Stack(Launcher), name, crew)); }
        campaign.AdvanceTime(40 * Units.DaySeconds + 1234);
        var first = Launch("Old Faithful", LaunchKind.Orbit, "rendell"); Assert.InRange(first.Clock.CurrentSeconds - campaign.State.TimeSeconds, -1, 60); Assert.InRange(first.MissionSeconds, 0, 1);
        for (int i = 0; i < 60; i++) { first.Tick(); campaign.Observe(first); }
        first.Stage(); for (int i = 0; i < 60; i++) { first.Tick(); campaign.Observe(first); }
        Assert.Equal(2, first.Crafts.Count); campaign.EndFlight(first); var left = first.VesselOf(first.Active).Orbit;
        Assert.Equal(CrewStatus.Away, campaign.State.Crew["rendell"].Status);

        // A week later there is a new craft on the pad and the old one is still going round; its spent stage is not our problem.
        campaign.AdvanceTime(7 * Units.DaySeconds); campaign = Campaign.Load(CampaignWorld.Content, campaign.Save(), out _);
        var second = Launch("Newcomer", LaunchKind.Pad); Assert.Equal(["Newcomer", "Old Faithful"], second.Crafts.Select(c => c.VesselName).Order());
        Assert.InRange(second.Clock.CurrentSeconds - campaign.State.TimeSeconds, -1, 60); Assert.Equal(VesselMode.Landed, second.Telemetry.Mode); Assert.InRange(second.Telemetry.AltitudeTerrain, 0, 50);
        var old = second.Controller.Vessels.Single(v => v.Name == "Old Faithful"); Assert.Equal(1, old.Orbit.SemiMajorAxis / left.SemiMajorAxis, 6);
        string save = campaign.Save(second); campaign = Campaign.Load(CampaignWorld.Content, save, out var restored); second = restored!; Assert.Equal(save, campaign.Save(second));

        // Changing seats mid-flight changes whose flight it is.
        typeof(FlightSession).GetProperty(nameof(FlightSession.Active))!.SetValue(second, second.Crafts.Single(c => c.VesselName == "Old Faithful")); second.Tick(); campaign.Observe(second);
        Assert.Equal("Old Faithful", campaign.State.Flight!.Vessel); Assert.Equal(["rendell"], campaign.State.Flight.Crew); Assert.Equal(["Newcomer"], campaign.State.Vessels.Keys);
        campaign.EndFlight(second); Assert.Equal(["Newcomer", "Old Faithful"], campaign.State.Vessels.Keys);
        var again = campaign.ResumeFlight("Old Faithful"); Assert.Equal("Old Faithful", again.Active.VesselName); Assert.Equal(CrewStatus.Flying, campaign.State.Crew["rendell"].Status);
        Assert.InRange(again.MissionSeconds, 7 * Units.DaySeconds, 7 * Units.DaySeconds + 60);
    }
}
