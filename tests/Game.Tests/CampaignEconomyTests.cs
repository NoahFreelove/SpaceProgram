using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Plays the whole career on paper: real missions, real prices, real tech, and craft
/// that are actually buildable with what has been researched; only the flying is assumed.</summary>
public sealed class CampaignEconomyTests(ITestOutputHelper output)
{
    /// <summary>Its own copy, so that this can run beside the other campaign tests.</summary>
    private static readonly ContentDatabase Content = CampaignWorld.With();
    /// <summary>The search finds bare stacks. Stock craft that do the same jobs carry fins, parachutes, shields,
    /// power and comfort, and cost two to three times as much, so that is what a flight is charged.</summary>
    private const double Fittings = 2.5;
    /// <summary>A generator, a dish that reaches home, instruments, and the extra rocket to lift them.</summary>
    private const double DeepSpaceKit = 20000;
    /// <summary>Days one way. Grants keep arriving during a flight, so leaving time out would flatter the prices.</summary>
    private static readonly Dictionary<string, double> Journeys = new(StringComparer.OrdinalIgnoreCase)
    { ["Luna"] = 2, ["Rust"] = 313, ["Veil"] = 168, ["Cinder"] = 126, ["Goliath"] = 1068, ["Rime"] = 1068, ["Forge"] = 1068, ["Murk"] = 1068, ["Crumb"] = 1068, ["Sable"] = 1772, ["Visitor"] = 560 };
    /// <summary>Jobs that ask for a particular machine, and the stock craft that is one.</summary>
    private static readonly Dictionary<string, string> Machines = new()
    { ["one-arm"] = "percheron", ["the-other-arm"] = "percheron", ["three-seats"] = "omnibus", ["alongside"] = "long-letter", ["somewhere-to-put-the-kettle"] = "omnibus",
      ["somebody-in-it"] = "first-light", ["cass-down-there"] = "lunar-ferry", ["one-metre-per-second"] = "lunar-ferry", ["a-cup-of-sugar"] = "calling-card",
      ["into-the-kettle"] = "plumb-line", ["past-the-last-light"] = "clydesdale", ["one-spare-seat"] = "charabanc" };
    /// <summary>What has to be up there first, for a job that takes two.</summary>
    /// <summary>The way that asks for less, which their briefings offer as well, for somebody who could not pay for the other one twice.</summary>
    private static readonly Dictionary<string, string> Light = new() { ["into-the-kettle"] = "long-letter", ["past-the-last-light"] = "long-letter" };
    private static readonly Dictionary<string, string> Company = new() { ["a-cup-of-sugar"] = "pantry", ["past-the-last-light"] = "steelyard" };
    private static readonly PartCatalog Catalog = new(Content);
    private static CraftLoadout Stock(string id) => Catalog.Build(Content.Get<CraftDesign>("crafts", id));
    private sealed record Design(double Cost, string[] Parts) { internal string? Stock { get; init; } }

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
        /// <summary>What each launch took out of the account, as a share of what was in it, from Act III on.</summary>
        internal readonly List<double> Shares = [];
        /// <summary>What had turned up since the launch before: parts, jobs and people, places and events, and lines never heard.</summary>
        internal readonly List<(int Parts, int Jobs, int World, int Lines, string Names)> News = [];
        internal readonly Dictionary<string, (int Flight, double Day)> Firsts = [];
        private readonly HashSet<string> _parts = [.. campaign.AvailableParts.Select(p => p.Id)], _jobs = [], _world = [], _lines = [];
        private bool _success;

        /// <summary>What was in the account on the morning of each launch, what the launch took, and what else was for sale.</summary>
        internal readonly List<(int Act, double Funds, double Launch, double Wishes, double Science, double Studies)> Desk = [];
        private (int Act, double Funds, double Launch, double Wishes, double Science, double Studies) _desk;
        private static double Asks(ChoiceDefinition choice, string what) => -(choice.Actions ?? []).Where(a => a.Type == what && a.Amount < 0).Sum(a => a.Amount);
        /// <summary>The dearest thing asked for in each open question, the works that are not running, and the drawings within reach.</summary>
        internal void Weigh()
        {
            var asked = campaign.ActiveMissions.Where(m => m.Choices.Count > 0).ToArray(); double works = campaign.Facilities.Where(f => f.Status is FacilityStatus.Available or FacilityStatus.Dark).Sum(f => f.Price);
            double studies = campaign.Content.Tech.Values.Where(t => campaign.StatusOf(t) is TechStatus.Affordable or TechStatus.TooExpensive).Sum(t => t.Cost);
            _desk = (campaign.State.Act, campaign.State.Funds, 0, works + asked.Sum(m => m.Choices.Max(c => Asks(c, "addFunds"))), campaign.State.Science, studies + asked.Sum(m => m.Choices.Max(c => Asks(c, "addScience"))));
        }

        /// <summary>Answers what the story asks. A question that has a price and no date waits until the answer can be paid for and a rocket still bought.</summary>
        internal void Decide(int seed, string? path)
        {
            foreach (var m in campaign.ActiveMissions.Where(m => m.Choices.Count > 0).ToArray())
            {
                var open = m.Choices.Where(campaign.IsOpen).ToArray(); var pick = open.FirstOrDefault(o => o.Id == path);
                if (pick is null && m.Choices.Any(c => Asks(c, "addFunds") + Asks(c, "addScience") > 0))
                {
                    bool Spare(ChoiceDefinition c) => open.Contains(c) && campaign.State.Funds - Asks(c, "addFunds") >= 15000 * campaign.State.Act;
                    var wish = m.Choices[(seed + m.Id.Length) % m.Choices.Count]; pick = Spare(wish) ? wish : campaign.DueDate(m) is null ? null : open.OrderBy(c => Asks(c, "addFunds")).FirstOrDefault();
                    if (pick is null) continue;
                    Diary.Add($"      settles {m.Title}: {pick.Label}");
                }
                if ((pick ?? open.FirstOrDefault()) is { } chosen) campaign.Choose(m.Id, chosen.Id);
            }
        }

        internal void First(string what) => Firsts.TryAdd(what, (Flights, campaign.State.TimeSeconds / Units.DaySeconds));
        private void LookRound()
        {
            var parts = campaign.AvailableParts.Where(p => _parts.Add(p.Id)).Select(p => p.Name).ToArray();
            // A contract dealt again with other numbers is not news. The kind of contract is.
            var jobs = campaign.AvailableMissions.Concat(campaign.ActiveMissions).Where(m => _jobs.Add(m.TemplateId)).Select(m => m.Title).ToArray();
            var world = campaign.State.Flags.Keys.Where(k => k.StartsWith("seen.", StringComparison.Ordinal) || k.StartsWith("found.", StringComparison.Ordinal)).Concat(campaign.State.Visited).Where(_world.Add).ToArray();
            News.Add((parts.Length, jobs.Length, world.Length, campaign.TakeLines().Count(l => _lines.Add(l.Text)), string.Join("; ", jobs.Concat(world).Concat(parts))));
        }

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
            double cost = design is null ? double.PositiveInfinity : design.Cost * Fittings + (days > 100 ? DeepSpaceKit : 0), shed = campaign.State.Facilities.GetValueOrDefault("long-shed") ? .85 : 1;
            if (Machines.TryGetValue(mission.Id, out var stock) && Stock(stock) is var ready && ready.Parts.All(p => campaign.IsPartAvailable(p.Definition.Id)))
            { double machine = campaign.Content.Parts.CostOf(ready); if (need.Crew == 0 || machine < cost) (cost, design) = (machine, new(machine, []) { Stock = stock }); }
            if (Company.TryGetValue(mission.Id, out var other)) cost += campaign.Content.Parts.CostOf(Stock(other));
            if (Light.TryGetValue(mission.Id, out var light) && cost * 2 > campaign.State.Funds) { cost = campaign.Content.Parts.CostOf(Stock(light)); design = new(cost, []) { Stock = light }; }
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
            var craft = design.Stock is { } stock ? Stock(stock) : CraftLoadout.FromStack(design.Parts.Select(id => catalog[id]).ToArray());
            Assert.True(design.Stock is not null || FlightSession.ComputeDeltaV(craft, 0).Total >= need.DeltaV, $"{mission.Id}: {string.Join(' ', design.Parts)}");
            _success = dice.NextDouble() < skill;
            campaign.Launcher = o => new(o.Content, o.World, o.Craft, _success ? LaunchKind.Orbit : LaunchKind.Descent, o.VesselName);
            LookRound(); First("launch"); Desk.Add(_desk with { Launch = cost }); if (campaign.State.Act >= 3) Shares.Add(cost / campaign.State.Funds);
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
            if (_success) { First("success"); if (mission.Kind == MissionKind.Contract) First("contract"); }
            if (campaign.State.Flags.ContainsKey("seen.first-light-strike")) First("event");
            campaign.AdvanceTime((4 + (_success ? days : days / 3)) * Units.DaySeconds);
            Diary.Add($"{Flights,3} day {campaign.State.TimeSeconds / Units.DaySeconds,5:N0} act {campaign.State.Act} {(_success ? "ok  " : "FAIL")} {mission.Id,-28} cost {cost,8:N0} funds {campaign.State.Funds,9:N0} sci {campaign.State.Science,5:N0} rep {campaign.State.Reputation,4:N0} tech {campaign.State.Tech.Count}");
            return true;
        }

        /// <summary>Saves up for the parts of the machine the next job wants; otherwise takes whatever is cheapest.</summary>
        internal void Research()
        {
            var next = campaign.ActiveMissions.Select(m => Machines.GetValueOrDefault(m.Id)).FirstOrDefault(s => s is not null); var wanted = new HashSet<string>(StringComparer.Ordinal);
            void Want(string tech) { if (!campaign.State.Tech.Contains(tech) && wanted.Add(tech)) foreach (string r in campaign.Content.Tech[tech].Requires ?? []) Want(r); }
            if (next is not null)
                foreach (string part in Stock(next).Parts.Select(p => p.Definition.Id).Distinct().Where(p => !campaign.IsPartAvailable(p))) Want(campaign.Content.Parts.ProvidersOf(part).MinBy(t => campaign.Content.Tech[t].Cost)!);
            while (campaign.Content.Tech.Values.Where(t => campaign.StatusOf(t) == TechStatus.Affordable && (wanted.Count == 0 || wanted.Contains(t.Id))).OrderBy(t => t.Cost).FirstOrDefault() is { } tech)
            { campaign.Unlock(tech.Id); wanted.Remove(tech.Id); }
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
            player.Weigh(); player.Research(); player.Build(); player.Decide(seed, path);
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
        var campaign = Campaign.New(Content, (ulong)seed); var player = Play(campaign, seed, skill, spare, path);
        foreach (string line in player.Diary) output.WriteLine(line);
        output.WriteLine($"flights {player.Flights}, failures {player.Failures}, reliefs {player.Reliefs}, lowest {player.Lowest:N0}, days {campaign.State.TimeSeconds / Units.DaySeconds:N0}");
        Assert.Equal("true", campaign.State.Flag("epilogue"));
        Assert.InRange(player.Flights, 20, skill < .6 ? 220 : 120); // half of all flights failing takes 40 to 300 of them, by luck alone
        Assert.True(player.Reliefs <= 2, $"needed {player.Reliefs} bailouts");
        output.WriteLine($"a launch from act III on takes {player.Shares.Order().ElementAt(player.Shares.Count / 2):P0} of the account, one in four takes {player.Shares.Order().ElementAt(player.Shares.Count * 3 / 4):P0}");
        output.WriteLine("firsts: " + string.Join(", ", player.Firsts.Select(f => $"{f.Key} flight {f.Value.Flight} day {f.Value.Day:0}")));
        foreach (var (n, i) in player.News.Take(12).Select((n, i) => (n, i))) output.WriteLine($"news before flight {i + 1}: {n.Parts} parts, {n.Jobs} jobs, {n.World} world, {n.Lines} lines: {n.Names}");
        // Late on, money still decides something: the dearest launch is most of what there was, and the end is not a hoard.
        Assert.True(player.Shares.Max() > .4, $"the dearest late launch took {player.Shares.Max():P0}"); Assert.True(campaign.State.Funds < 300000, $"ended with {campaign.State.Funds:N0}, money has stopped mattering");
        // Early on, no two launches in a row without something new, and the sky falls in while the player is still learning.
        // Somebody who loses every second rocket needs luck for that: over twenty seeds it came on flight 10 in the middle and on flight 67 at worst.
        for (int i = 1; i < 10; i++) Assert.True(player.News[i - 1] is not (0, 0, 0, 0, _) || player.News[i] is not (0, 0, 0, 0, _), $"nothing new before flights {i} and {i + 1}");
        Assert.True(player.News.Take(10).Count(n => n.Parts + n.Jobs + n.World > 0) >= 6, "few new parts, jobs or places"); Assert.InRange(player.Firsts["event"].Flight, 4, skill < .6 ? 20 : 14);
    }

    private const string Survey = "SPACE_SURVEY";
    private sealed class SurveyAttribute : FactAttribute
    { public SurveyAttribute() { if (Environment.GetEnvironmentVariable(Survey) is null or "") Skip = $"Takes minutes. Set {Survey} to a number of seeds to play that many careers of each kind."; } }

    /// <summary>How the prices sit, over many careers: the share of launches at which not everything on offer could be had, and how many such launches the account held.</summary>
    [Survey]
    public void MoneyAndScienceDecideSomethingInEveryAct()
    {
        string[] paths = ["push-luna", "empty-the-hut", "go-and-meet-it"]; int seeds = int.Parse(Environment.GetEnvironmentVariable(Survey)!);
        foreach (var (name, skill, spare) in new (string, double, double)[] { ("careful", 1, 200), ("average", .75, 600), ("clumsy", .5, 900) })
        {
            var careers = Enumerable.Range(1, seeds).AsParallel().Select(seed => { var c = Campaign.New(Content, (ulong)seed); return (Campaign: c, Player: Play(c, seed, skill, spare, paths[seed % 3])); }).ToArray();
            output.WriteLine($"{name}: {careers.Count(c => c.Campaign.State.Flag("epilogue") == "true")} of {seeds} finished, flights {careers.Average(c => c.Player.Flights):0} ({careers.Min(c => c.Player.Flights)} to {careers.Max(c => c.Player.Flights)}), "
                + $"careers with relief {careers.Count(c => c.Player.Reliefs > 0)}, most {careers.Max(c => c.Player.Reliefs)}, end with {careers.Average(c => c.Campaign.State.Funds):N0} (most {careers.Max(c => c.Campaign.State.Funds):N0})");
            foreach (var act in careers.SelectMany(c => c.Player.Desk).GroupBy(d => d.Act).OrderBy(g => g.Key))
            {
                double Median(Func<(int Act, double Funds, double Launch, double Wishes, double Science, double Studies), double> of) => act.Select(of).Order().ElementAt(act.Count() / 2);
                output.WriteLine($"  act {act.Key}: {act.Count() / (double)seeds,4:0.0} launches, money decides at {act.Average(d => d.Funds < d.Launch + d.Wishes ? 1 : 0),4:P0}, account {Median(d => d.Funds),8:N0}, launches in it {Median(d => d.Funds / d.Launch),4:0.0}, "
                    + $"science decides at {act.Average(d => d.Science < d.Studies ? 1 : 0),4:P0}, unspent {Median(d => d.Science),4:N0}, nothing left to buy with it at {act.Average(d => d.Studies == 0 ? 1 : 0):P0}");
            }
        }
    }
}
