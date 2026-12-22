using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Plays the whole career on paper: real missions, real prices, real tech, and craft
/// that are actually buildable with what has been researched; only the flying is assumed.</summary>
[Collection(CampaignWorld.Serial)]
public sealed class CampaignEconomyTests(ITestOutputHelper output)
{
    /// <summary>The search finds bare stacks. Stock craft that do the same jobs carry fins, parachutes, shields,
    /// power and comfort, and cost two to three times as much, so that is what a flight is charged.</summary>
    private const double Fittings = 2.5;
    /// <summary>A generator, a dish that reaches home, instruments, and the extra rocket to lift them.</summary>
    private const double DeepSpaceKit = 20000;
    /// <summary>Days one way. Grants keep arriving during a flight, so leaving time out would flatter the prices.</summary>
    private static readonly Dictionary<string, double> Journeys = new(StringComparer.OrdinalIgnoreCase)
    { ["Luna"] = 2, ["Rust"] = 313, ["Veil"] = 168, ["Cinder"] = 126, ["Goliath"] = 1068, ["Rime"] = 1068, ["Forge"] = 1068, ["Murk"] = 1068, ["Sable"] = 1772, ["Visitor"] = 560 };
    /// <summary>Jobs that ask for a particular machine, and the stock craft that is one.</summary>
    private static readonly Dictionary<string, string> Machines = new()
    { ["one-arm"] = "percheron", ["the-other-arm"] = "percheron", ["three-seats"] = "omnibus", ["alongside"] = "long-letter", ["somewhere-to-put-the-kettle"] = "omnibus" };
    private sealed record Design(double Cost, string[] Parts);

    /// <summary>Cheapest stack of up to three stages that has the delta-v and can lift itself.</summary>
    private static Design? Cheapest(Campaign campaign, double deltaV, int crew, bool legs)
    {
        var index = campaign.Content.Parts; var open = campaign.AvailableParts.ToDictionary(p => p.Id);
        Design? best = null;
        PartDefinition? Part(string id) => open.GetValueOrDefault(id);
        void Extend(List<string> parts, double mass, double gained, double cost, PartSize width, int stage)
        {
            if (stage == 3 || best is not null && cost >= best.Cost) return;
            for (var size = width; size <= PartSize.XL; size++)
            {
                if (size > width && Part($"adapter-{size - 1}-{size}") is null) break;
                if (Part($"tank-{size}") is not { } tank) continue;
                var joint = new List<string>(); if (stage > 0) { if (Part($"decoupler-{width}") is null) continue; joint.Add($"decoupler-{width}"); }
                for (var s = width; s < size; s++) joint.Add($"adapter-{s}-{s + 1}");
                if (stage == 0 && legs) { if (Part($"gear-{size}") is null) continue; }
                double jointMass = joint.Sum(id => open[id].DryMassKg), jointCost = joint.Sum(id => index.CostOf(open[id]));
                foreach (string kind in new[] { "starter", "vacuum", "heavy" })
                {
                    if (Part($"{kind}-{size}") is not { } engine) continue;
                    var gear = stage == 0 && legs ? open[$"gear-{size}"] : null;
                    for (int n = 1; n <= 5; n++)
                    {
                        double dry = mass + jointMass + n * tank.DryMassKg + engine.DryMassKg + (gear?.DryMassKg ?? 0), wet = dry + n * tank.FuelKg;
                        double price = cost + jointCost + n * (index.CostOf(tank) + index.FuelCost(tank.FuelKg)) + index.CostOf(engine) + (gear is null ? 0 : index.CostOf(gear));
                        if (best is not null && price >= best.Cost) break;
                        double total = gained + engine.ExhaustVelocity * Math.Log(wet / dry), ground = engine.ThrustNewtons * engine.SeaLevelThrustFactor / (wet * 9.81);
                        if (engine.ThrustNewtons / (wet * 9.81) < .3) break;
                        var list = new List<string>(parts); list.AddRange(joint); for (int i = 0; i < n; i++) list.Add(tank.Id); if (gear is not null) list.Add(gear.Id); list.Add(engine.Id);
                        // The last stage added is the one that leaves the pad, partly through thick air.
                        if (ground > 1.25 && gained + engine.ExhaustVelocity * (1 + engine.SeaLevelExhaustFactor) / 2 * Math.Log(wet / dry) >= deltaV) best = new(price, list.ToArray());
                        Extend(list, wet, total, price, size, stage + 1);
                    }
                }
            }
        }
        foreach (var pod in open.Values.Where(p => p.Kind == PartKind.Command && index.SeatsOf(p) >= crew)) Extend([pod.Id], pod.DryMassKg, 0, index.CostOf(pod), pod.Bottom, 0);
        return best;
    }

    private sealed class Player(Campaign campaign, Random dice, double skill, double spare)
    {
        internal int Flights, Failures, Reliefs; internal double Lowest = double.MaxValue; internal readonly List<string> Diary = [];
        private bool _success;

        private readonly Dictionary<(int, double, int, bool), Design?> _designs = [];
        private Design? For(double deltaV, int crew, bool legs)
        {
            var key = (campaign.State.Tech.Count, deltaV, crew, legs);
            return _designs.TryGetValue(key, out var known) ? known : _designs[key] = Cheapest(campaign, deltaV, crew, legs);
        }

        /// <summary>What a flight costs somebody who builds with a margin, or takes the stock craft if that is cheaper.</summary>
        internal (double Cost, double Days, Design? Design) Price(Mission mission)
        {
            var need = mission.Estimate; bool legs = mission.Objectives.Any(o => o.Text.Contains("Land", StringComparison.Ordinal)) || need.Crew > 0; double speed = need.DeltaV * 1.05 + spare;
            double days = mission.Bodies.Select(b => Journeys.GetValueOrDefault(b)).DefaultIfEmpty(0).Max(); var design = For(speed, need.Crew, legs) ?? For(speed, need.Crew, false);
            if (design is null) return (double.PositiveInfinity, days, null);
            double cost = design.Cost * Fittings + (days > 100 ? DeepSpaceKit : 0), shed = campaign.State.Facilities.GetValueOrDefault("long-shed") ? .85 : 1;
            if (Machines.TryGetValue(mission.Id, out var stock)) { double machine = campaign.Content.Parts.CostOf(CampaignWorld.Stock(stock)); cost = need.Crew > 0 ? Math.Min(cost, machine) : machine; }
            return (cost * shed, days, design);
        }
        /// <summary>What a job is worth to somebody who knows how often it goes wrong.</summary>
        internal double Worth(Mission mission) => skill * mission.Reward.Funds + mission.Advance.Funds - mission.Cost - Price(mission).Cost;

        internal bool Fly(Mission mission)
        {
            var need = mission.Estimate; var (cost, days, design) = Price(mission);
            if (mission.Id == "closest-approach" && campaign.Agenda.FirstOrDefault(a => a.Subject == "passage") is { } passage)
            {
                // The day comes when it comes: anything else with a date is worth another try first.
                if (campaign.ActiveMissions.Any(m => m.Json.Clock is not null)) return false;
                campaign.AdvanceTime(passage.AtSeconds - campaign.State.TimeSeconds + 2 * Units.DaySeconds); Diary.Add($"      waits for the day with {campaign.State.Funds:N0}, bills {campaign.MonthlyUpkeep:N0} a month"); return true;
            }
            // Nobody sends the pad crew off to Goliath in the middle of a countdown.
            if (days > 100 && mission.Json.Clock is null && campaign.Agenda.Any(a => a.Kind == AgendaKind.Story) || design is null || cost > campaign.State.Funds) return false;
            while (campaign.Roster.Count(c => c.Status == CrewStatus.Ready && c.Role == CrewRole.Pilot) < Math.Min(1, need.Crew) || campaign.Roster.Count(c => c.Status == CrewStatus.Ready) < need.Crew)
            {
                var next = campaign.Candidates.OrderByDescending(c => c.Role == CrewRole.Pilot).ThenBy(c => c.HireCost).First();
                if (campaign.State.Funds < next.HireCost) return false;
                campaign.Hire(next.Id);
            }
            if (cost > campaign.State.Funds) return false;
            var catalog = campaign.Content.Parts.Catalog; var crew = campaign.Roster.Where(c => c.Status == CrewStatus.Ready).OrderBy(c => c.Role).Take(need.Crew).Select(c => c.Id).ToArray();
            var craft = CraftLoadout.FromStack(design.Parts.Select(id => catalog[id]).ToArray());
            Assert.True(FlightSession.ComputeDeltaV(craft, 0).Total >= need.DeltaV, $"{mission.Id}: {string.Join(' ', design.Parts)}");
            _success = dice.NextDouble() < skill;
            campaign.Launcher = o => new(o.Content, o.World, o.Craft, _success ? LaunchKind.Orbit : LaunchKind.Descent, o.VesselName);
            var session = campaign.BeginFlight(new(craft, campaign.UnusedName("Test"), crew)); Flights++; campaign.State.Funds = Math.Max(0, campaign.State.Funds - (cost - design.Cost));
            session.Tick(); campaign.Observe(session);
            Lowest = Math.Min(Lowest, campaign.State.Funds);
            if (_success)
            {
                foreach (var option in campaign.Experiments(session).Where(o => o.Blocked == "" && o.Experiment.Transmit > 0)) campaign.Transmit(campaign.PerformScience(session, option.Experiment.Id).Id);
                if (campaign.State.Active.ContainsKey(mission.Id)) campaign.MarkFulfilled(mission.Id);
                // Pessimistic: nothing is ever recovered, but the crew does come home.
            }
            else Failures++;
            campaign.EndFlight(session);
            foreach (var c in campaign.State.Crew.Values) if (c.Status == CrewStatus.Away) { c.Status = CrewStatus.Ready; c.Vessel = null; }
            campaign.AdvanceTime((4 + (_success ? days : days / 3)) * Units.DaySeconds);
            Diary.Add($"{Flights,3} day {campaign.State.TimeSeconds / Units.DaySeconds,5:N0} act {campaign.State.Act} {(_success ? "ok  " : "FAIL")} {mission.Id,-28} cost {cost,8:N0} funds {campaign.State.Funds,9:N0} sci {campaign.State.Science,5:N0} rep {campaign.State.Reputation,4:N0} tech {campaign.State.Tech.Count}");
            return true;
        }

        internal void Research()
        {
            while (campaign.Content.Tech.Values.Where(t => campaign.StatusOf(t) == TechStatus.Affordable).OrderBy(t => t.Cost).FirstOrDefault() is { } tech) campaign.Unlock(tech.Id);
        }

        /// <summary>Opens whatever the account can carry with a flight's worth to spare.</summary>
        internal void Build()
        {
            foreach (var f in campaign.Facilities.Where(f => f.Blocked == "" && f.Status != FacilityStatus.Running).OrderBy(f => f.Price).ToArray())
                if (campaign.State.Funds > f.Price * 2 + 30000 * campaign.State.Act && campaign.MonthlyUpkeep + f.Definition.Upkeep < campaign.MonthlyGrant * 1.2) { campaign.OpenFacility(f.Definition.Id); Diary.Add($"      opened {f.Definition.Name} for {f.Price:N0}"); }
        }
    }

    private Player Play(Campaign campaign, int seed, double skill, double spare = 200, string? path = null)
    {
        var player = new Player(campaign, new Random(seed), skill, spare);
        for (int turn = 0; turn < 400 && campaign.State.Flag("epilogue") != "true"; turn++)
        {
            player.Research(); player.Build();
            foreach (var decision in campaign.ActiveMissions.Where(m => m.Choices.Count > 0).ToArray())
            { var open = decision.Choices.Where(campaign.IsOpen).ToArray(); campaign.Choose(decision.Id, (open.FirstOrDefault(o => o.Id == path) ?? open[0]).Id); }
            foreach (var offer in campaign.AvailableMissions.Where(m => m.Kind != MissionKind.Contract).ToArray()) if (campaign.CanAccept(offer.Id)) campaign.Accept(offer.Id);
            // Work through story and programme first; fall back to whatever contract is affordable.
            if (campaign.ActiveMissions.Where(m => m.Root is not null && m.Kind != MissionKind.Contract).Any(player.Fly)) continue;
            var contract = campaign.ActiveMissions.Concat(campaign.AvailableMissions).Where(m => m.Kind == MissionKind.Contract && player.Worth(m) > 0).OrderByDescending(player.Worth)
                .FirstOrDefault(m => { bool mine = campaign.State.Active.ContainsKey(m.Id); if (!mine) campaign.Accept(m.Id); return player.Fly(m); });
            if (contract is not null) continue;
            if (campaign.CanRequestRelief) { campaign.RequestRelief(); player.Reliefs++; } else { player.Diary.Add($"      waits a month with {campaign.State.Funds:N0}"); campaign.AdvanceTime(campaign.Content.Rules.MonthDays * Units.DaySeconds); }
        }
        return player;
    }

    /// <summary>Spare delta-v stands for the over-built rockets people actually fly.</summary>
    [Theory]
    [InlineData(1, .75, 600, "push-luna")]
    [InlineData(2, .75, 1200, "empty-the-hut")]
    [InlineData(3, .6, 900, "go-and-meet-it")]
    [InlineData(4, 1, 200, "push-luna")]
    [InlineData(5, .5, 800, "empty-the-hut")]
    public void ASensiblePlayerReachesTheEpilogueWithoutGoingBroke(int seed, double skill, double spare, string path)
    {
        var campaign = CampaignWorld.New((ulong)seed); var player = Play(campaign, seed, skill, spare, path);
        foreach (string line in player.Diary) output.WriteLine(line);
        output.WriteLine($"flights {player.Flights}, failures {player.Failures}, reliefs {player.Reliefs}, lowest {player.Lowest:N0}, days {campaign.State.TimeSeconds / Units.DaySeconds:N0}");
        Assert.Equal("true", campaign.State.Flag("epilogue"));
        Assert.InRange(player.Flights, 20, 120);
        Assert.True(player.Reliefs <= 2, $"needed {player.Reliefs} bailouts");
        Assert.True(campaign.State.Funds < 900000, $"ended with {campaign.State.Funds:N0}, money has stopped mattering");
    }
}
