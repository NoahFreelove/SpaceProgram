using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Game.Core.Campaigns;

/// <summary>A voice in the story (category <c>characters</c>).</summary>
/// <param name="Color">Hex colour such as <c>#E8B04A</c> for name plates.</param>
/// <param name="Portrait">Free-form hint for the portrait renderer.</param>
/// <param name="Client">True for people outside the programme who commission contracts.</param>
public sealed record CharacterDefinition(string Id, string Name, string Role, string Bio = "", string Color = "#C8D0D8",
    string Portrait = "", bool Client = false);

/// <summary>One line of an exchange.</summary>
public sealed record SpokenLine(string Speaker, string Text);

/// <summary>Something somebody may say when something happens (category <c>dialogue</c>).</summary>
/// <param name="On">Trigger name; see <see cref="Triggers"/>.</param>
/// <param name="Say">Alternatives, used in rotation. Needs <paramref name="Speaker"/>.</param>
/// <param name="Exchange">A conversation, spoken in full and in order.</param>
/// <param name="Priority">0 chatter, 1 remark, 2 important, 3 story. Two and above are never dropped.</param>
/// <param name="Cooldown">Played seconds before this entry may be used again.</param>
public sealed record DialogueDefinition(string Id, string On, string? Speaker = null, string[]? Say = null, SpokenLine[]? Exchange = null,
    Condition? When = null, int Priority = 1, double Cooldown = 90, bool Once = false, double Chance = 1);

/// <summary>Selects parts by any property of their JSON, e.g. <c>{"kind":"Tank","size":"M"}</c>.</summary>
/// <remarks>Property names are matched against the part definition, so new part properties can be
/// used here without a code change. <c>size</c> is the wider end; <c>not</c> excludes.</remarks>
public sealed record PartSelector(Dictionary<string, JsonElement> Is, Dictionary<string, JsonElement>? Not = null);

/// <summary>A node of the tech tree (category <c>tech</c>).</summary>
/// <param name="Column">Layout hint, left to right.</param>
/// <param name="Row">Layout hint, top to bottom.</param>
public sealed record TechDefinition(string Id, string Name, string Description, double Cost, string[]? Requires = null,
    PartSelector[]? Unlocks = null, double Column = 0, double Row = 0);

/// <summary>What an instrument says in one place. The first matching entry with unused text wins.</summary>
public sealed record ScienceResult(string[] Text, string? Body = null, string? Situation = null, string? Biome = null);

/// <summary>An experiment (category <c>science</c>).</summary>
/// <param name="BaseValue">Science for the first complete result near home, before multipliers.</param>
/// <param name="PerBiome">Whether each kind of ground (low down) or broad region (from above) is worth measuring separately.</param>
/// <param name="Repeat">Fraction of the value left after each repeat of the same subject.</param>
/// <param name="Transmit">Fraction credited when radioed home; 0 for samples that must be carried back.</param>
/// <param name="Instrument">Extra part needed aboard. Parts that name this experiment in <c>science.experiment</c>
/// are required without saying so here. Ignored while no installed pack offers a matching part.</param>
public sealed record ExperimentDefinition(string Id, string Name, string Description, double BaseValue, ScienceResult[] Results,
    double Repeat = .35, double Transmit = .5, string[]? Situations = null, bool PerBiome = true, bool NeedsCrew = false,
    PartSelector? Instrument = null);

public enum CrewRole { Pilot, Engineer, Scientist }

/// <summary>A named candidate for the crew office (category <c>crew</c>).</summary>
/// <param name="Essential">Survives anything, eventually. Reserved for people the story needs.</param>
/// <param name="OnStaff">Already on the roster when a campaign starts.</param>
public sealed record CrewDefinition(string Id, string Name, CrewRole Role, string Bio = "", double HireCost = 8000, int Level = 0,
    bool Essential = false, bool OnStaff = false, string? Character = null, string? Epitaph = null, Condition? When = null);

/// <summary>Multipliers that hold for as long as something is in force. 1 changes nothing.</summary>
public interface IStandingEffects
{
    /// <summary>On contract pay.</summary>
    double Funds { get; }
    double Science { get; }
    double Reputation { get; }
    double CraftCost { get; }
    double Recovery { get; }
    /// <summary>How far off strays are noticed.</summary>
    double Sight { get; }
}

/// <summary>A standing policy (category <c>strategies</c>). Multipliers default to 1.</summary>
public sealed record StrategyDefinition(string Id, string Name, string Description, double ReputationCost = 0, double Funds = 1,
    double Science = 1, double Reputation = 1, double CraftCost = 1, double Recovery = 1, Condition? When = null, string? Speaker = null, double Sight = 1) : IStandingEffects;

/// <summary>Something that has to be kept running, and paid for every month (category <c>facilities</c>).</summary>
/// <param name="Cost">Price of building it, once.</param>
/// <param name="Upkeep">Monthly bill while it runs. The first month is paid in advance.</param>
/// <param name="Yield">What it brings in every month while it runs.</param>
/// <param name="Body">Where it stands, if not at home. It is lost with that body.</param>
/// <param name="When">When it can be built.</param>
/// <param name="Locked">Shown instead of the description until then; without one it is not listed at all.</param>
/// <param name="Binding">Signed for: it cannot be closed, and a bill the account cannot cover takes what is there.</param>
public sealed record FacilityDefinition(string Id, string Name, string Description, double Cost = 0, double Upkeep = 0, Reward? Yield = null,
    double Funds = 1, double Science = 1, double Reputation = 1, double CraftCost = 1, double Recovery = 1,
    string? Body = null, Condition? When = null, string Locked = "", string? Speaker = null, int Order = 100, bool Binding = false, double Sight = 1) : IStandingEffects;

/// <summary>One conditional paragraph.</summary>
public sealed record TextPassage(string Text, Condition? When = null, string? Speaker = null, string? Group = null);

/// <summary>Longer prose assembled from what happened (category <c>texts</c>).</summary>
/// <remarks>Passages appear in order. Of passages sharing a <c>group</c> only the first match is used.</remarks>
/// <param name="Closing">More passages for the end, so that others can add to <paramref name="Passages"/> without following the last word.</param>
public sealed record TextDefinition(string Id, TextPassage[] Passages, string Title = "", TextPassage[]? Closing = null)
{ internal IEnumerable<TextPassage> All => Passages.Concat(Closing ?? []); }

public sealed record CurrencyDefinition(string Name = "crowns", string Symbol = "cr");

/// <summary>Costs for parts that do not state their own.</summary>
public sealed record PartPricing(Dictionary<string, double> PerDryKg, double PerFuelKg, double Fixed);

/// <summary>Start conditions and economy of a campaign (category <c>campaign</c>).</summary>
/// <param name="MonthDays">Interval between grants, in Terra days like every authored "days" value.</param>
/// <param name="GrantBase">Monthly grant at zero reputation.</param>
/// <param name="GrantPerReputation">Added to the monthly grant for each point of reputation.</param>
/// <param name="GrantMonths">Months without a finished flight after which only <paramref name="QuietGrant"/> of the grant is paid.</param>
/// <param name="ReliefBelow">The comptroller helps once funds fall below this, times the act.</param>
/// <param name="ReliefTo">Relief tops funds up to this amount, times the act.</param>
/// <param name="ReliefReputation">Reputation lost for each rescue.</param>
/// <param name="YearMonths">Every so many grants the books are closed.</param>
/// <param name="CarryOver">Money that may be kept past the end of the year, times the act.</param>
/// <param name="Reclaim">Share of anything above that which goes back to the Treasury.</param>
/// <param name="WreckScience">Science from picking through the first craft lost for nothing.</param>
/// <param name="WreckRepeat">Share of that which each further wreck still teaches.</param>
/// <param name="CrewSurvivalSpeed">Impact speed in m/s that a strapped-in crew survives.</param>
/// <param name="BodyScience">Science multiplier per body.</param>
/// <param name="CrewSeats">Seats of command parts that do not state their own, by size.</param>
public sealed record CampaignRules(string Id, string Name, string System, string HomeBody, string HomeSite, double StartFunds, string StartMission,
    CurrencyDefinition Currency, PartPricing Pricing, Dictionary<string, double> BodyScience, Dictionary<string, int> CrewSeats,
    double StartScience = 0, double StartReputation = 0, double MonthDays = 36,
    double GrantBase = 2000, double GrantPerReputation = 8, int GrantMonths = 6, double QuietGrant = .1, double ReliefBelow = 5000, double ReliefTo = 12000, double ReliefReputation = 5,
    double CrewSurvivalSpeed = 60, double InjuryDays = 30, double RecoveryNear = .95, double RecoveryFar = .4, double DamagedRecovery = .5,
    int MaxContracts = 4, double ContractRefreshDays = 6, int MaxStrategies = 1, double AbandonReputation = 2,
    int YearMonths = 12, double CarryOver = double.PositiveInfinity, double Reclaim = .5, double WreckScience = 0, double WreckRepeat = .8,
    Crossing[]? Crossings = null);

/// <summary>A way for one of our craft to leave for another system. Nobody flies what lies between.</summary>
/// <param name="To">Id of that system.</param>
/// <param name="Catch">World there that is big enough to slow down what comes in.</param>
/// <param name="Goal">World there that is worth going to, round the same centre.</param>
/// <param name="By">World here whose pull can throw a craft that way. A straight way out is as good, and costs more.</param>
/// <param name="When">Nobody speaks of it before this holds.</param>
/// <param name="Flag">Raised once a craft is on its way.</param>
/// <param name="Least">Slowest speed left over that counts as leaving, m/s.</param>
/// <param name="Most">Fastest that is of any use at the other end, m/s.</param>
/// <param name="Within">How far off the direction may be, degrees.</param>
/// <param name="Distance">How far out the craft wakes, m.</param>
/// <param name="Beside">How far on the wrong side of the big world it would go past if nobody did anything, m.</param>
/// <param name="Debrief">What is said at home when it has gone.</param>
/// <param name="Page">What stands on the page between here and there, a paragraph at a time. <c>{years}</c> is how long it took.</param>
public sealed record Crossing(string To, string Catch, string Goal, string? By = null, Condition? When = null, string? Flag = null, double Least = 2000, double Most = 5000, double Within = 1,
    double Distance = 1.5e11, double Beside = 1.2e8, string Debrief = "", string[]? Page = null);

/// <summary>Something the story does. Which fields apply depends on <paramref name="Type"/>:
/// <c>setFlag</c> (name, value), <c>addFunds|addScience|addReputation|advanceDays</c> (amount), <c>setAct</c> (amount),
/// <c>startEvents|startEventsNow|unlockTech|say|joinCrew|unlockMission|completeMission|cancelMission|openFacility|closeFacility</c> (id),
/// <c>markDate</c> (id, name, amount in days from now),
/// <c>bringHome</c> (id: a body whose stranded crews return).</summary>
/// <param name="When">Skipped unless this holds at that moment. Completing a mission counts its bonuses as <c>magnitude</c>.</param>
public sealed record CampaignAction(string Type, string? Id = null, string? Name = null, JsonElement? Value = null, double Amount = 0, Condition? When = null);

public sealed record Reward(double Funds = 0, double Science = 0, double Reputation = 0)
{
    public static readonly Reward None = new();
    public static Reward operator +(Reward a, Reward b) => new(a.Funds + b.Funds, a.Science + b.Science, a.Reputation + b.Reputation);
    public static Reward operator *(Reward a, double k) => new(a.Funds * k, a.Science * k, a.Reputation * k);
}

/// <summary>An optional goal with its own pay.</summary>
/// <param name="Actions">What else comes of having reached it, carried out when the mission is paid.</param>
public sealed record BonusDefinition(JsonObject Objective, Reward Reward, CampaignAction[]? Actions = null);

/// <summary>Other words or other terms for a mission, because of something decided earlier. Whatever is not stated stays as it was.</summary>
/// <param name="Briefing">Replaces the briefing.</param>
/// <param name="Also">Paragraphs added to the end of the briefing.</param>
internal sealed record MissionVariant(Condition? When = null, string? Summary = null, string[]? Briefing = null, string[]? Also = null, string[]? Debrief = null,
    Reward? Advance = null, Reward? Reward = null, MissionEstimate? Estimate = null, double? Cost = null, double? OpensDays = null, double? DeadlineDays = null)
{
    internal MissionJson Over(MissionJson m) => m with
    {
        Summary = Summary ?? m.Summary, Briefing = [.. Briefing ?? m.Briefing, .. Also ?? []], Debrief = Debrief ?? m.Debrief, Advance = Advance ?? m.Advance,
        Reward = Reward ?? m.Reward, Estimate = Estimate ?? m.Estimate, Cost = Cost ?? m.Cost, OpensDays = OpensDays ?? m.OpensDays, DeadlineDays = DeadlineDays ?? m.DeadlineDays,
    };
}

/// <summary>One answer to a question the story asks.</summary>
/// <param name="Locked">Shown instead of the text while <paramref name="When"/> does not hold.</param>
/// <param name="Speaker">Whoever argues for it.</param>
public sealed record ChoiceDefinition(string Id, string Label, string Text, CampaignAction[] Actions, Condition? When = null, string Locked = "", string Result = "", string? Speaker = null);

/// <summary>What an engineer would tell you before you started building.</summary>
/// <param name="DeltaV">Total m/s for a sensible flight, including launch.</param>
/// <param name="Crew">Seats needed.</param>
/// <param name="Hint">One practical sentence.</param>
public sealed record MissionEstimate(double DeltaV = 0, int Crew = 0, string Hint = "");

public enum MissionKind { Story, Program, Contract }

/// <summary>Raw mission JSON (category <c>missions</c>); <see cref="Mission"/> is the compiled form.</summary>
/// <param name="Cost">What the programme has to put up when it is accepted.</param>
/// <param name="Clock">Event set whose start is day 0 for <paramref name="OpensDays"/> and <paramref name="DeadlineDays"/>,
/// so that a date does not move because somebody was slow to sign.</param>
/// <param name="CompleteWhen">Also completes the mission, at the office as well as in flight.</param>
/// <param name="Variants">The first whose condition holds applies, for as long as it does.</param>
/// <param name="Place">Id of the other system it is about. Its worlds are those of that system, and nothing done at home counts for it.</param>
internal sealed record MissionJson(string Id, string Title, string Giver, string[] Briefing, string[]? Debrief = null, MissionKind Kind = MissionKind.Program,
    int Act = 1, int Order = 100, Condition? Requires = null, Reward? Advance = null, Reward? Reward = null, Reward? Penalty = null,
    JsonObject[]? Objectives = null, BonusDefinition[]? Bonus = null, JsonObject[]? Fail = null, ChoiceDefinition[]? Choices = null,
    CampaignAction[]? OnAccept = null, CampaignAction[]? OnComplete = null, CampaignAction[]? OnFail = null,
    bool AcrossFlights = false, double DeadlineDays = 0, double OfferDays = 0, double Weight = 1, bool Repeatable = false, bool AutoAccept = false, bool Hidden = false,
    MissionEstimate? Estimate = null, JsonObject? Vary = null, string Summary = "",
    double Cost = 0, string? Clock = null, double OpensDays = 0, Condition? CompleteWhen = null, MissionVariant[]? Variants = null, string? Place = null)
{
    /// <summary>Every list of actions in it, wherever it stands.</summary>
    internal IEnumerable<CampaignAction[]> ActionLists =>
        new[] { OnAccept, OnComplete, OnFail }.Concat((Choices ?? []).Select(c => c.Actions)).Concat((Bonus ?? []).Select(b => b.Actions)).OfType<CampaignAction[]>();
}
