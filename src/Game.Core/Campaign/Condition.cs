using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Game.Core.Campaigns;

/// <summary>
/// The one "when does this apply" vocabulary shared by missions, dialogue, texts,
/// crew and strategies. Every stated part must hold.
/// </summary>
/// <param name="Missions">Completed missions.</param>
/// <param name="NotMissions">Missions that must not be completed.</param>
/// <param name="Active">Missions being worked on.</param>
/// <param name="Flags">Story flags and their values; an unset flag equals <c>false</c>.</param>
/// <param name="Facilities">Facilities that are running.</param>
/// <param name="Visited">Bodies some craft of ours has reached; one in another system with that system in front, as in <c>kitchen:Elevenses</c>.</param>
/// <param name="Min">Lower bounds on named quantities (<see cref="Quantities"/>).</param>
/// <param name="Max">Upper bounds, inclusive.</param>
/// <param name="Body">Body the triggering flight is at.</param>
/// <param name="Subject">What the trigger was about: a mission, body, crew member, outcome or event id.</param>
/// <param name="Kind">For mission triggers: <c>story</c>, <c>program</c> or <c>contract</c>.</param>
/// <param name="Aboard">Crew member on the triggering flight.</param>
/// <param name="Crewed">Whether anybody is aboard.</param>
/// <param name="Place">Id of the other system the flight takes place in. Without it something is about home, and is never said anywhere else.</param>
public sealed record Condition(string[]? Missions = null, string[]? NotMissions = null, string[]? Active = null,
    Dictionary<string, JsonElement>? Flags = null, string[]? Tech = null, string[]? Visited = null,
    Dictionary<string, double>? Min = null, Dictionary<string, double>? Max = null,
    string? Body = null, string? Subject = null, string? Aboard = null, bool? Crewed = null, MissionKind? Kind = null, string[]? Facilities = null, string? Place = null)
{
    /// <summary>Names usable in <c>min</c> and <c>max</c> besides campaign statistics.</summary>
    public static readonly IReadOnlySet<string> Quantities = new HashSet<string>(StringComparer.Ordinal)
    { "act", "funds", "science", "reputation", "days", "magnitude", "altitude", "speed", "crew", "missionSeconds", "onStaff" };
    /// <summary>Followed by the id of a marked date: the days left until it, negative once it has passed.</summary>
    internal const string Until = "until.";

    internal static string FlagText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!, JsonValueKind.True => "true", JsonValueKind.False or JsonValueKind.Null => "false", _ => value.GetRawText(),
    };

    internal bool Holds(CampaignState state, in TriggerContext context)
    {
        if (Subject is not null && !string.Equals(Subject, context.Subject, StringComparison.OrdinalIgnoreCase)) return false;
        if (Body is not null && !string.Equals(Body, context.Body, StringComparison.OrdinalIgnoreCase)) return false;
        if (Kind is not null && Kind != context.Kind) return false;
        if (Place is not null && Place != state.Flight?.Place) return false;
        if (Crewed is { } crewed && crewed != context.Crew.Count > 0) return false;
        if (Aboard is not null && !context.Crew.Contains(Aboard)) return false;
        if (Missions is not null && !Missions.All(state.Completed.ContainsKey)) return false;
        if (NotMissions is not null && NotMissions.Any(state.Completed.ContainsKey)) return false;
        if (Active is not null && !Active.All(state.Active.ContainsKey)) return false;
        if (Tech is not null && !Tech.All(state.Tech.Contains)) return false;
        if (Facilities is not null && !Facilities.All(f => state.Facilities.GetValueOrDefault(f))) return false;
        if (Visited is not null && !Visited.All(state.Visited.Contains)) return false;
        if (Flags is not null) foreach (var (name, value) in Flags) if (state.Flag(name) != FlagText(value)) return false;
        if (Min is not null) foreach (var (name, bound) in Min) if (!(Quantity(name, state, context) >= bound)) return false;
        if (Max is not null) foreach (var (name, bound) in Max) if (!(Quantity(name, state, context) <= bound)) return false;
        return true;
    }

    private static double Quantity(string name, CampaignState state, in TriggerContext context) => name switch
    {
        "act" => state.Act, "funds" => state.Funds, "science" => state.Science, "reputation" => state.Reputation, "days" => state.TimeSeconds / Units.DaySeconds,
        "magnitude" => context.Magnitude, "altitude" => context.Telemetry?.AltitudeDatum ?? 0, "speed" => context.Telemetry?.SurfaceSpeed ?? 0,
        "crew" => context.Crew.Count, "missionSeconds" => context.MissionSeconds, "onStaff" => state.Crew.Values.Count(c => c.Status != CrewStatus.Lost),
        _ when name.StartsWith(Until, StringComparison.Ordinal) => state.DaysUntil(name[Until.Length..]), _ => state.Statistics.GetValueOrDefault(name),
    };
}

/// <summary>What happened, for conditions and dialogue.</summary>
internal readonly record struct TriggerContext(string Subject, string Body, double Magnitude, IReadOnlyList<string> Crew, Flight.FlightTelemetry? Telemetry, double MissionSeconds, MissionKind? Kind = null)
{
    internal static TriggerContext About(string subject, double magnitude = 0) => new(subject, "", magnitude, [], null, 0);
    internal static TriggerContext About(Mission mission, double magnitude = 0) => new(mission.TemplateId, "", magnitude, [], null, 0, mission.Kind);
}

/// <summary>Trigger names dialogue can listen to.</summary>
public static class Triggers
{
    /// <summary>Raised between flights.</summary>
    public static readonly IReadOnlySet<string> Office = new HashSet<string>(StringComparer.Ordinal)
    { "campaignStarted", "actBegan", "missionAccepted", "missionCompleted", "missionFailed", "missionAbandoned", "choiceMade", "techUnlocked",
      "crewHired", "crewLost", "crewInjured", "crewReturned", "crewPromoted", "fundsLow", "reliefGranted", "strategyAdopted", "monthPassed", "flightEnded",
      "facilityOpened", "facilityClosed", "facilityDark", "yearEnding", "yearEnd" };

    /// <summary>Raised by a flight in progress. The universe does not wait for one: <c>worldEvent</c>, <c>bodyLost</c>, <c>worldsCollided</c> and <c>eventsOver</c> also reach the office.</summary>
    public static readonly IReadOnlySet<string> Flight = new HashSet<string>(StringComparer.Ordinal)
    { "flightBegan", "ignition", "shutdown", "flameout", "stageSeparated", "liftoff", "touchdown", "damaged", "destroyed", "gearDeployed", "gearRetracted",
      "parachuteDeployed", "overheating", "maneuverComplete", "partFailed", "supersonic", "space", "orbit", "escape", "reentry", "enteredBody", "landed",
      "worldEvent", "impact", "bodyLost", "eventsOver", "science", "objectiveMet", "objectiveFailed", "objectivesComplete", "highG", "lowFuel", "tumbling", "waiting", "quiet",
      "splashdown", "chuteTorn", "powerLost", "powerRestored", "stageActivated", "tippedOver", "structuralFailure", "fairingJettisoned", "panelsDeployed", "panelsRetracted", "overstressed",
      "collision", "portsCaught", "docked", "undocked", "storesMoved", "blast", "worldsClosing", "worldsCollided", "strayFound", "strayPassed" };

    public static bool IsKnown(string name) => Office.Contains(name) || Flight.Contains(name);
}
