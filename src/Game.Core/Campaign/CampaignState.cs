using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Engine.Sim;
using Game.Core.Content;
using Game.Craft;

namespace Game.Core.Campaigns;

public enum CrewStatus { Ready, Flying, Away, Injured, Lost }

/// <summary>One person on the roster, alive or remembered.</summary>
public sealed record CrewMember
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public CrewRole Role { get; init; }
    public string Bio { get; init; } = "";
    public bool Essential { get; init; }
    /// <summary>Speaker id when this person has lines of their own.</summary>
    public string? Character { get; init; }
    public double Experience { get; set; }
    public CrewStatus Status { get; set; }
    /// <summary>Vessel they are aboard while <see cref="CrewStatus.Flying"/> or <see cref="CrewStatus.Away"/>.</summary>
    public string? Vessel { get; set; }
    public double ReadyAt { get; set; }
    public int Flights { get; set; }
    public double SecondsFlown { get; set; }
    public SortedSet<string> Bodies { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Set when lost: how it is remembered on the wall.</summary>
    public string? Epitaph { get; set; }
    public double? LostAt { get; set; }

    private static readonly double[] Levels = [0, 10, 30, 70, 140, 250];
    /// <summary>0 to 5.</summary>
    public int Level => Array.FindLastIndex(Levels, l => Experience >= l);
    public static double ExperienceFor(int level) => Levels[Math.Clamp(level, 0, Levels.Length - 1)];
}

/// <summary>A generated contract: which template, and the values it was dealt.</summary>
public sealed record ContractOffer(string Id, string Template, SortedDictionary<string, JsonElement> Values, Reward Extra, double OfferedAt, double ExpiresAt);

public sealed record ActiveMission(string Id, double AcceptedAt, double? DeadlineAt)
{
    /// <summary>Progress per vessel, or under "*" for missions that span flights.</summary>
    public SortedDictionary<string, ObjectiveProgress[]> Attempts { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Main objectives met; waiting for optional ones or the end of the flight.</summary>
    public bool Fulfilled { get; set; }
}

/// <summary>Work that nobody can do at the moment, because the mod it is from is not in use. It waits as it is until the mod comes back.</summary>
/// <param name="Since">When it was put away. The time until then does not count against it.</param>
/// <param name="Mission">Set when it was under way.</param>
/// <param name="Offer">Set when it is a contract.</param>
public sealed record Shelved(double Since, ActiveMission? Mission, ContractOffer? Offer);

public sealed record CompletedMission(double TimeSeconds, string Title, Reward Paid, int BonusesMet, int Times, string? Choice = null);

/// <summary>A measurement held aboard until it is radioed or carried home.</summary>
/// <param name="Subject">Experiment, body, situation and biome: what diminishing returns are counted against.</param>
public sealed record ScienceData(string Id, string Subject, string Experiment, string Body, string Situation, string Biome, string Region, double Value, double TimeSeconds, string Text);

/// <summary>Everything the campaign remembers about the flight in progress.</summary>
public sealed record FlightRecord
{
    public string Vessel { get; init; } = "";
    /// <summary>The system it takes place in, or null at home. Elsewhere every time in here is by the clock of that <see cref="CareerPlace"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Place { get; init; }
    /// <summary>Campaign time when this session's clock read <see cref="ClockAtStart"/>.</summary>
    public double StartedAt { get; init; }
    public double ClockAtStart { get; init; }
    public double LaunchedAt { get; init; }
    public string[] Crew { get; set; } = [];
    public double Cost { get; set; }
    public double MassKg { get; init; }
    public int Stages { get; init; }
    public int Parts { get; init; }
    public bool HasFlown { get; set; }
    public double MaxAltitude { get; set; }
    public double MaxSpeed { get; set; }
    public double TouchdownSpeed { get; set; }
    /// <summary>Highest impact speed so far if the craft was destroyed.</summary>
    public double? DestroyedAt { get; set; }
    public double ScienceSent { get; set; }
    public List<ScienceData> Data { get; init; } = [];
    public SortedSet<string> Bodies { get; init; } = new(StringComparer.Ordinal);
    public SortedSet<string> Landings { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Once-per-flight signals already given.</summary>
    public SortedSet<string> Given { get; init; } = new(StringComparer.Ordinal);
    public List<string> Completed { get; init; } = [];
}

/// <summary>A craft of ours that is still out there.</summary>
/// <param name="DockedTo">The craft it is attached to and travels with; null when it flies by itself. The world only knows that other one.</param>
public sealed record VesselRecord(string Name, string Body, bool Landed, double Latitude, double Longitude, OrbitalElements? Orbit,
    string[] Crew, double LaunchedAt, double LeftAt, double Cost, FlightRecord Flight,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DockedTo = null);

/// <summary>How a flight ended. <c>Gone</c>: on its way to another star.</summary>
public enum FlightOutcome { Recovered, LeftInOrbit, LeftOnSurface, Destroyed, Scrubbed, Gone }

/// <summary>One line of the logbook.</summary>
public sealed record FlightLogEntry(string Vessel, double LaunchedAt, double EndedAt, FlightOutcome Outcome, string Body, string[] Crew,
    double Cost, double Recovered, double Science, double MaxAltitude, double MaxSpeed, string[] Missions);

/// <summary>Another system that craft of ours have reached. It has a world, craft, books and a clock of its own; the clock began when the first of them came in from
/// outside. What happens there is not known at home, and the calendar at home stands still for it.</summary>
/// <remarks>No clock runs across the gap. After three million years a double is good for four milliseconds only, and a craft would shake by thirty metres.</remarks>
public sealed record CareerPlace
{
    public double TimeSeconds { get; set; }
    /// <summary>How many years after it left the first craft came in here, by the calendar at home.</summary>
    public double YearsLater { get; set; }
    /// <summary>The universe there between flights, as a flight save. Nothing is ever on its way there, so it waits as it was left.</summary>
    public string? World { get; set; }
    public SortedDictionary<string, VesselRecord> Vessels { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, double> Statistics { get; init; } = new(StringComparer.Ordinal);
    public List<FlightLogEntry> Log { get; init; } = [];
}

public sealed record DialogueMemory(int Count, double LastPlayed);

/// <summary>A stray somebody has given a name to.</summary>
public sealed record FoundStray(string Name, double FoundAt)
{
    /// <summary>When a craft of ours went past it, how close, m, and which one it was.</summary>
    public double? PassedAt { get; init; }
    public double? Distance { get; init; }
    public string? By { get; init; }
}
/// <summary>The stray the craft in flight is on its way to, and about when it gets there by the flight's clock.</summary>
public sealed record StrayVisit(string Id, double PassAt);

/// <summary>A date the story has told the player about.</summary>
public sealed record MarkedDate(string Name, double AtSeconds);

/// <summary>An event set the story has called for. It starts with the next flight after that, a launch or a return to a craft of ours, so that nothing is missed while a craft is being built,
/// unless the story said not to wait.</summary>
public sealed record StartedEvents(string Id, double CalledAt, bool AtOnce = false)
{
    public double? StartedAt { get; set; }
    /// <summary>Nothing in it is still to come.</summary>
    public bool Over { get; set; }
}

/// <summary>
/// The whole career as data. Owned by <see cref="Campaign"/>; everything here is
/// saved, nothing derived is. Collections are ordered so that equal states give
/// identical text.
/// </summary>
public sealed record CampaignState
{
    public const int CurrentVersion = 2, OldestReadable = 1;
    /// <summary>Format 2 added <see cref="Places"/>. A career that has none is still written as format 1, which older games read as well.</summary>
    public int Version => Places.Count > 0 ? 2 : 1;
    public string RulesId { get; init; } = "";
    public ulong Seed { get; init; }
    public ulong Random { get; set; }
    public double TimeSeconds { get; set; }
    public double Funds { get; set; }
    public double Science { get; set; }
    public double Reputation { get; set; }
    public int Act { get; set; } = 1;
    public double NextGrantAt { get; set; }
    /// <summary>Grants paid since a flight last ended. The Treasury notices when nothing happens.</summary>
    public int QuietMonths { get; set; }
    /// <summary>Grants paid since the career began; the books close every so many.</summary>
    public int Months { get; set; }
    public double NextContractsAt { get; set; }
    /// <summary>Time spent flying at the controls, independent of warp. Paces dialogue.</summary>
    public double PlayedSeconds { get; set; }
    /// <summary>When somebody last said something, and until when the radio is taken, in the same seconds. What is said next hangs on it, and so does the chance it is drawn with.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double LastSpoke { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double BusyUntil { get; set; }
    public SortedSet<string> Tech { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, ActiveMission> Active { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, CompletedMission> Completed { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Missions the story opened or closed regardless of their requirements.</summary>
    public SortedSet<string> Opened { get; init; } = new(StringComparer.Ordinal);
    public SortedSet<string> Closed { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, ContractOffer> Contracts { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, Shelved> Shelf { get; init; } = new(StringComparer.Ordinal);
    public int ContractsDealt { get; set; }
    public SortedDictionary<string, CrewMember> Crew { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Science already credited per subject.</summary>
    public SortedDictionary<string, double> Collected { get; init; } = new(StringComparer.Ordinal);
    public SortedSet<string> Visited { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Story flags. <c>lost.Luna</c> and <c>seen.stray-1</c> are set by the universe: a body that is gone, an authored event that has happened.</summary>
    public SortedDictionary<string, string> Flags { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, DialogueMemory> Dialogue { get; init; } = new(StringComparer.Ordinal);
    public SortedSet<string> Strategies { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Everything that has been built, and whether it is running.</summary>
    public SortedDictionary<string, bool> Facilities { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, MarkedDate> Dates { get; init; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, double> Statistics { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Strays that have been found, by id. Where they are follows from <see cref="Seed"/>.</summary>
    public SortedDictionary<string, FoundStray> Strays { get; init; } = new(StringComparer.Ordinal);
    public StrayVisit? Detour { get; set; }
    public List<StartedEvents> Events { get; init; } = [];
    public SortedDictionary<string, VesselRecord> Vessels { get; init; } = new(StringComparer.Ordinal);
    public List<FlightLogEntry> Log { get; init; } = [];
    public FlightRecord? Flight { get; set; }
    /// <summary>The universe between flights, as a flight save, and the campaign time it was put away.</summary>
    public string? World { get; set; }
    public double WorldAt { get; set; }
    /// <summary>Save of the session in progress, when the campaign was saved in flight.</summary>
    public string? Session { get; set; }
    /// <summary>Systems besides the one everything began in, by id. Everything else in here is about home. Where the two share a list, as in <see cref="Visited"/>
    /// and <see cref="Collected"/>, worlds elsewhere have their system in front, <c>kitchen:Crumb</c>, because there is a Crumb at home as well.</summary>
    public SortedDictionary<string, CareerPlace> Places { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Days left until a marked date. A date nobody has marked never comes.</summary>
    internal double DaysUntil(string date) => Dates.TryGetValue(date, out var d) ? (d.AtSeconds - TimeSeconds) / Units.DaySeconds : double.PositiveInfinity;
    internal string Flag(string name) => Flags.GetValueOrDefault(name, "false");
    internal void Count(string statistic, double by = 1) => Statistics[statistic] = Statistics.GetValueOrDefault(statistic) + by;
    internal void Record(string statistic, double value) => Statistics[statistic] = Math.Max(Statistics.GetValueOrDefault(statistic), value);

    /// <summary>SplitMix64: every draw advances saved state, so a reload deals the same hand.</summary>
    internal ulong NextRandom()
    {
        ulong z = Random = unchecked(Random + 0x9E3779B97F4A7C15UL);
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL); z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        return z ^ (z >> 31);
    }
    internal int Draw(int count) => (int)(NextRandom() % (ulong)count);
    internal double Roll() => (NextRandom() >> 11) * (1.0 / (1UL << 53));

    private static readonly JsonSerializerOptions Json = new(GameJson.Options)
    { Converters = { new OrdinalCollections() }, TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OnlyElements, OnlyIfAny } } };
    /// <summary>What follows from an orbit's elements is not saved with them: some of it is infinite for a craft that is not coming back, which JSON cannot say.</summary>
    private static void OnlyElements(JsonTypeInfo type)
    { if (type.Type == typeof(OrbitalElements)) foreach (var p in type.Properties.Where(p => p.Set is null)) p.ShouldSerialize = (_, _) => false; }
    /// <summary>What an older game would not know is only written when there is any of it.</summary>
    private static void OnlyIfAny(JsonTypeInfo type)
    { if (type.Type == typeof(CampaignState)) type.Properties.First(p => p.PropertyType == typeof(SortedDictionary<string, CareerPlace>)).ShouldSerialize = (state, _) => ((CampaignState)state).Places.Count > 0; }
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static CampaignState FromJson(string json)
    {
        using (var head = JsonDocument.Parse(json, GameJson.Document))
        {
            if (head.RootElement.ValueKind != JsonValueKind.Object || !head.RootElement.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version)) throw new InvalidDataException("This is not a career save.");
            if (version is < OldestReadable or > CurrentVersion) throw new InvalidDataException(version > CurrentVersion
                ? $"This career was saved by a newer version of the game (format {version}; this version reads {CurrentVersion})."
                : $"This career was saved by an older version of the game (format {version}; this version reads {CurrentVersion}) and cannot be continued.");
        }
        return JsonSerializer.Deserialize<CampaignState>(json, Json) ?? throw new InvalidDataException("Empty campaign save.");
    }
}

/// <summary>Sorted collections of strings keep ordinal order through a reload. The built-in
/// converters rebuild them with the culture's order, which changes the text of the next save.</summary>
internal sealed class OrdinalCollections : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type == typeof(SortedSet<string>) || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SortedDictionary<,>) && type.GenericTypeArguments[0] == typeof(string);
    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => type == typeof(SortedSet<string>) ? new Set()
        : (JsonConverter)Activator.CreateInstance(typeof(Map<>).MakeGenericType(type.GenericTypeArguments[1]))!;

    private sealed class Set : JsonConverter<SortedSet<string>>
    {
        public override SortedSet<string> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(JsonSerializer.Deserialize<string[]>(ref reader, options)!, StringComparer.Ordinal);
        public override void Write(Utf8JsonWriter writer, SortedSet<string> value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
    private sealed class Map<T> : JsonConverter<SortedDictionary<string, T>>
    {
        public override SortedDictionary<string, T> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(JsonSerializer.Deserialize<Dictionary<string, T>>(ref reader, options)!, StringComparer.Ordinal);
        public override void Write(Utf8JsonWriter writer, SortedDictionary<string, T> value, JsonSerializerOptions options)
        { writer.WriteStartObject(); foreach (var (k, v) in value) { writer.WritePropertyName(k); JsonSerializer.Serialize(writer, v, options); } writer.WriteEndObject(); }
    }
}
