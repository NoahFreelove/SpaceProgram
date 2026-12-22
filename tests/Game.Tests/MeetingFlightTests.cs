using System;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Two stock craft, two launches from the pad, and everything in between by what a player can see and press.</summary>
public sealed class MeetingFlightTests(ITestOutputHelper output)
{
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private void Tell(Autopilot pilot) { output.WriteLine("   " + string.Join("\n   ", pilot.Journal)); pilot.Journal.Clear(); }

    [Fact]
    public void LaunchMeetDockPumpUndockAndLand()
    {
        var c = Campaign.New(Content, 3); c.State.Funds = 1e6; foreach (string id in c.Content.Tech.Keys) c.State.Tech.Add(id);
        FlightSession Fly(string craft, string name, params string[] crew) =>
            c.BeginFlight(new(c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", craft)), name, crew));
        Autopilot Pilot(FlightSession f) => new(f) { Watch = _ => c.Observe(f) };

        // Varga's errand, which is what all of this is for.
        c.State.Act = 2; c.Played("cass-down-there"); c.Accept("a-cup-of-sugar");

        // The Pantry goes up first and is left there with the lights on.
        var s = Fly("pantry", "Pantry"); var pilot = Pilot(s); Assert.True(pilot.Ascend(130000));
        while (s.Active.Loadout.RemainingStages.FirstOrDefault() is { ArmEngineGroupIds.Count: > 0 }) s.Stage();
        s.ToggleSolarPanels(); pilot.Tick(); c.EndFlight(s); c.AdvanceTime(2 * Units.DaySeconds + 4000);

        s = Fly("calling-card", "Calling Card", "rendell"); pilot = Pilot(s); Assert.True(pilot.Ascend(90000)); s.ToggleSolarPanels();
        double after = s.Telemetry.TotalDeltaV; using var desk = new TripDesk();
        bool met = pilot.Meet(desk, "Pantry"); Tell(pilot); Assert.True(met); output.WriteLine($"meeting took {after - s.Telemetry.TotalDeltaV:0} m/s");
        Assert.InRange(s.TargetInfo!.Distance, 15, 120);
        bool docked = pilot.Dock("Pantry"); Tell(pilot); Assert.True(docked); Assert.Equal("Calling Card", c.State.Vessels["Pantry"].DockedTo);
        Assert.Single(s.Crafts);

        // Saved while docked, opened again, and the valve turned.
        c = Campaign.Load(Content, c.Save(s), out var back); s = back!; pilot = Pilot(s); var stores = s.Active.Loadout.StoresOf(1);
        double had = s.Active.Loadout.StoresOf(0).Propellant.Now, there = stores.Propellant.Now;
        Assert.True(s.StartTransfer(StoreKind.Propellant, 1, 0)); for (int i = 0; i < 300 * 50 && s.Transfer is not null; i++) pilot.Tick();
        double gained = s.Active.Loadout.StoresOf(0).Propellant.Now - had;
        output.WriteLine($"pumped {gained:0} kg, {s.Telemetry.TotalDeltaV:0} m/s for the pair"); Assert.True(gained > 200, $"{gained}");
        Assert.Equal(there - gained, s.Active.Loadout.StoresOf(1).Propellant.Now, 6);

        Assert.True(c.State.Active["a-cup-of-sugar"].Fulfilled);

        Assert.True(pilot.Leave("door")); output.WriteLine($"{s.Telemetry.TotalDeltaV:0} m/s after letting go");
        Assert.Null(c.State.Vessels["Pantry"].DockedTo); s.Controls.Rcs = false;
        Assert.True(pilot.Return(), "home"); Assert.Equal(HullCondition.Intact, s.Active.Condition); var end = c.EndFlight(s);
        Assert.Equal(CrewStatus.Ready, c.State.Crew["rendell"].Status); Assert.Equal(["Pantry"], c.State.Vessels.Keys);
        Assert.Contains(c.State.Log, l => l.Vessel == "Calling Card" && l.Outcome == FlightOutcome.Recovered);
        Assert.Equal(1, c.State.Completed["a-cup-of-sugar"].BonusesMet);
    }
}
