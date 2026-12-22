using System.Text.Json.Serialization;

namespace Game.Core.Vehicles;

/// <summary>Where a one-way or folding device is in its life.</summary>
public enum PartPhase
{
    /// <summary>Folded, packed, closed or unused.</summary>
    Stowed,
    /// <summary>Parachute: released and waiting for thick enough air.</summary>
    Armed,
    /// <summary>Parachute: partly open.</summary>
    Reefed,
    /// <summary>Open. A fairing in this phase has been jettisoned; a single-use experiment has been used.</summary>
    Deployed,
    /// <summary>Torn off or snapped.</summary>
    Lost,
    /// <summary>Parachute: on the ground, finished.</summary>
    Spent,
}

/// <summary>Live condition of one installed part, in the same order as <see cref="CraftLoadout.Parts"/>.</summary>
public record struct PartStatus
{
    public PartStatus() { }
    public double MonopropellantKg { get; set; }
    public double ChargeJoules { get; set; }
    public double AblatorKg { get; set; }
    public double TemperatureK { get; set; } = 290;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public PartPhase Phase { get; set; }
    /// <summary>How far the current phase has opened, 0 to 1.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Opening { get; set; }
    /// <summary>Engine: share of its thrust held back by the pilot; 1 is shut down.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Cutback { get; set; }
    /// <summary>Crushed or snapped: still attached and heavy, no longer useful.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Broken { get; set; }
}
