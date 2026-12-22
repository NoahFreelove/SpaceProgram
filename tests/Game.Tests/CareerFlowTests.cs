using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Client.Screens.Centre;
using Game.Client.Screens.Hangar;
using Game.Core.Campaigns;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Place = Game.Client.Screens.Centre.Place;

namespace Game.Tests;

/// <summary>A career as the client plays it: begun, flown, undone, put away and opened again.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CareerFlowTests : IDisposable
{
    private static readonly PartCatalog Parts = new(CampaignWorld.Content);
    private static readonly CraftDesign Probe = new("hopper", "Hopper",
        [new("pod", "command-XS"), new("tank", "tank-XS", "pod"), new("engine", "starter-XS", "tank")]);
    private readonly string _folder = Directory.CreateTempSubdirectory("spaceprogram-careers-").FullName;
    private readonly CareerStore _store;
    public CareerFlowTests() => _store = new(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    private Career Begin(string title = "Meridian") => Career.Begin(CampaignWorld.Content, _store, title, 5);
    private Career Reopen(Career career, string file = CareerStore.Current) => _store.Read(CampaignWorld.Content, career.Folder, file);
    private static void Launch(Career career, string name = "Hopper 1", params string[] crew) =>
        Assert.Null(career.Launch(new(Parts.Build(Probe), name, crew), Probe));
    private static void Fly(Career career, double seconds)
    {
        var pilot = Ignite(career); double from = pilot.T.AltitudeTerrain;
        pilot.Until(() => false, seconds, () => pilot.Steer(pilot.T.Up)); Assert.True(pilot.T.AltitudeTerrain > from + 5);
    }
    private static TestPilot Ignite(Career career)
    {
        var flight = career.Flight!; flight.Controls.Throttle = .7; if (flight.Active.Engines.Count == 0) flight.Stage();
        return new(career.Campaign, flight);
    }

    [Fact]
    public void ANewCareerFliesItsFirstMissionAndIsTheSameWhenOpenedAgain()
    {
        var career = Begin(); Assert.Contains("first-hop", career.State.Active.Keys);
        var first = Goals.Of(career.Campaign)[0]; Assert.Equal(("first-hop", Place.Hangar), (first.Mission, first.Place!.Value));
        Assert.NotEmpty(career.Waiting); double before = career.State.Funds;

        Launch(career); Assert.True(career.CanUnlaunch); var pilot = Ignite(career);
        Assert.True(pilot.Until(() => pilot.T.AltitudeTerrain > 520, 60, () => pilot.Steer(pilot.T.Up))); Assert.True(pilot.Land());
        var report = career.EndFlight();

        Assert.Equal(FlightOutcome.Recovered, report.Entry.Outcome); Assert.Contains("first-hop", report.Entry.Missions);
        Assert.Null(career.Flight); Assert.False(career.CanUnlaunch); Assert.True(career.State.Funds > before);
        Assert.False(_store.Has(career.Folder, CareerStore.Launch));
        // The ledger explains every coin between the opening balance and now.
        Assert.Equal(career.State.Funds, career.Journal.Ledger[^1].Balance, 6);
        Assert.Equal(career.State.Funds, before + career.Journal.Ledger.Skip(1).Sum(l => l.Amount), 6);
        Assert.Contains(career.Journal.Ledger, l => l.Text == "Launch of Hopper 1" && l.Amount < 0);

        var again = Reopen(career); Assert.Equal(career.Campaign.Save(), again.Campaign.Save());
        Assert.Equal(career.Journal.Ledger, again.Journal.Ledger); Assert.Equal(career.Journal.Spoken, again.Journal.Spoken);
        Assert.Equal(Probe.Parts, again.Journal.LastCraft!.Parts);
    }

    [Fact]
    public void AFlightInProgressIsOpenedInTheCockpit()
    {
        var career = Begin(); Launch(career); Fly(career, 8); double height = career.Flight!.Telemetry.AltitudeTerrain; Assert.True(career.Save());
        var again = Reopen(career); Assert.NotNull(again.Flight); Assert.Equal(height, again.Flight.Telemetry.AltitudeTerrain, 9);
        Assert.True(again.CanUnlaunch); Assert.Equal("Hopper 1 is flying", _store.Find(career.Folder)!.Situation);
    }

    [Fact]
    public void RevertingALaunchPutsTheWholeCampaignBack()
    {
        var career = Begin(); career.Hear(); string before = career.Campaign.Save();
        Launch(career); double paid = career.State.Funds; Fly(career, 25);
        Assert.True(career.State.Active.GetValueOrDefault("first-hop")?.Fulfilled ?? true); Assert.NotEqual(before, career.Campaign.Save());

        Assert.Null(career.Relaunch(Parts)); Assert.Equal(0, career.Flight!.MissionSeconds); Assert.Equal(paid, career.State.Funds);
        Assert.False(career.State.Active["first-hop"].Fulfilled); Assert.Equal("Hopper 1", career.State.Flight!.Vessel);
        Assert.Single(career.Journal.Ledger, l => l.Amount < 0);

        Fly(career, 25); Assert.Null(career.Unlaunch());
        Assert.Null(career.Flight); Assert.Equal(before, career.Campaign.Save()); Assert.Equal(before, Reopen(career).Campaign.Save());
        Assert.Equal(Probe.Parts, career.Journal.LastCraft!.Parts);
    }

    [Fact]
    public void AQuicksaveGoesBackWithinItsOwnFlightOnly()
    {
        var career = Begin(); Launch(career); Fly(career, 5); double height = career.Flight!.Telemetry.AltitudeTerrain;
        Assert.True(career.Save(CareerStore.Quick)); Fly(career, 10); Assert.Null(career.Restore(CareerStore.Quick));
        Assert.Equal(height, career.Flight!.Telemetry.AltitudeTerrain, 9); Assert.True(career.CanUnlaunch);
        // After a revert the next launch must not find the last one's quicksave.
        Assert.Null(career.Relaunch(Parts)); Assert.False(_store.Has(career.Folder, CareerStore.Quick));
        Assert.True(career.Save(CareerStore.Quick)); career.EndFlight(); Assert.False(_store.Has(career.Folder, CareerStore.Quick));
    }

    [Fact]
    public void ALaunchThatIsRefusedCostsNothing()
    {
        var career = Begin(); double before = career.State.Funds;
        Assert.NotNull(career.Launch(new(CampaignWorld.Stock("lunar-ferry"), "Too soon")));
        Assert.Null(career.Flight); Assert.Equal(before, career.State.Funds); Assert.False(career.CanUnlaunch);
    }

    [Fact]
    public void DamagedCareersAreListedExplainedAndCanGoBackOne()
    {
        var career = Begin(); career.Wait(3 * career.Calendar.DaySeconds); Assert.True(career.Save()); double time = career.State.TimeSeconds;
        Assert.True(career.Save()); File.WriteAllText(_store.FileOf(career.Folder), "{ \"format\": 1, \"title\": ");
        var entry = Assert.Single(_store.List()); Assert.NotNull(entry.Problem); Assert.True(entry.HasBackup); Assert.Null(_store.Latest);
        var refusal = Assert.Throws<InvalidDataException>(() => Reopen(career)); Assert.Equal("This file is damaged.", refusal.Message);
        Assert.Equal(time, Reopen(career, CareerStore.Backup).State.TimeSeconds);
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void CareersOfTheSameNameKeepOutOfEachOthersWay()
    {
        var one = Begin(); var two = Begin(); Assert.NotEqual(one.Folder, two.Folder); Assert.Equal(2, _store.List().Count);
        var library = new CraftLibrary(Path.Combine(_folder, "crafts"), CampaignWorld.Content);
        string a = CareerFlow.RequestFor(one).Workspace, b = CareerFlow.RequestFor(two).Workspace, sandbox = new HangarRequest().Workspace;
        Assert.Equal(3, new[] { a, b, sandbox }.Distinct().Count());
        library.SaveDraft(a, new(Probe)); Assert.Null(library.LoadDraft(b)); Assert.Null(library.LoadDraft(sandbox));
        Assert.NotNull(library.LoadDraft(a)); library.DropDraft(a); Assert.Null(library.LoadDraft(a)); library.DropDraft(a);
        _store.Delete(_store.Find(one.Folder)!); Assert.Equal(two.Folder, Assert.Single(_store.List()).Folder);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void TheHangarAsksThePriceTheLaunchWillCost(bool policy)
    {
        var career = Begin(); if (policy) career.State.Strategies.Add("vargas-drawer"); var request = CareerFlow.RequestFor(career);
        foreach (var design in PartCatalog.StockCrafts(CampaignWorld.Content))
            Assert.Equal(career.Campaign.CostOf(Parts.Build(design)), request.CostOf(new CraftEditor(Parts, design).Stats), 6);
    }

    [Theory, InlineData(null), InlineData("commercial-footing")]
    public void ContractsPayWhatTheBoardAndTheReportSay(string? policy)
    {
        var career = Begin(); var c = career.Campaign; if (policy is not null) c.State.Strategies.Add(policy);
        c.State.Active.Clear(); c.State.Completed["first-hop"] = new(0, "", Reward.None, 0, 1); career.Wait(40 * career.Calendar.DaySeconds);
        var contract = c.AvailableMissions.First(m => m.Kind == MissionKind.Contract && m.Bonus.Count == 0); c.Accept(contract.Id);
        var said = CareerFlow.PayOf(c, contract, contract.Reward); Assert.Equal(contract.Reward.Funds * (policy is null ? 1 : 1.2), said.Funds, 6);
        Launch(career); c.State.Active[contract.Id].Fulfilled = true; double before = c.State.Funds; c.Claim(contract.Id);
        Assert.Equal(before + said.Funds, c.State.Funds, 6);
    }

    [Fact]
    public void LockedPartsSayWhichResearchBringsThem()
    {
        var career = Begin(); var request = CareerFlow.RequestFor(career); int locked = 0;
        foreach (var part in Parts.Parts)
        {
            var (available, why) = request.Allows(part); Assert.Equal(career.Campaign.IsPartAvailable(part.Id), available); if (available) continue;
            var from = career.Campaign.Content.Parts.ProvidersOf(part.Id); locked++;
            if (from.Count > 0) Assert.Contains(career.Campaign.Content.Tech[from[0]].Name, why); else Assert.NotNull(why);
        }
        Assert.True(locked > 50);
    }

    [Fact]
    public void ThereIsAlwaysSomethingToDoNext()
    {
        var career = Begin(); var c = career.Campaign; Assert.All(Goals.Of(c), g => Assert.Matches(new Regex(@"\S"), g.Text));
        c.State.Active.Clear(); c.State.Contracts.Clear(); foreach (string id in c.Content.Missions.Keys) c.State.Completed[id] = new(0, id, Reward.None, 0, 1);
        Assert.NotEmpty(Goals.Of(c)); c.State.Funds = 0; Assert.Contains(Goals.Of(c), g => g.Place == Place.Office);
    }

    [Theory, InlineData("42", 42UL), InlineData(" 7 ", 7UL)]
    public void SeedsThatAreNumbersAreUsedAsTheyAre(string text, ulong seed) => Assert.Equal(seed, CareerFlow.SeedOf(text));
    [Fact] public void SeedsThatAreWordsAlwaysMeanTheSame()
    { Assert.Equal(CareerFlow.SeedOf("marmalade"), CareerFlow.SeedOf("marmalade")); Assert.NotEqual(CareerFlow.SeedOf("marmalade"), CareerFlow.SeedOf("Marmalade")); }
}
