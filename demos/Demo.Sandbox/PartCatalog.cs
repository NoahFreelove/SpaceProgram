using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Demo.Sandbox;

internal sealed class PartCatalog
{
    internal IReadOnlyList<PartDefinition> Parts { get; }
    private readonly Dictionary<string, PartDefinition> _byId;
    private static readonly JsonSerializerOptions Options = new() {
        PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
    private sealed record Document(int Version, PartDefinition[] Parts);
    private PartCatalog(PartDefinition[] parts)
    {
        _byId = new(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            Validate(part);
            Game.Craft.PartRules.Validate(part);
            if (!_byId.TryAdd(part.Id, part)) throw new InvalidDataException($"Duplicate part: {part.Id}.");
        }
        Parts = Array.AsReadOnly((PartDefinition[])parts.Clone());
    }
    internal static PartCatalog Load(string json)
    {
        var document = JsonSerializer.Deserialize<Document>(json, Options);
        if (document is null || document.Version != 1 || document.Parts is null || document.Parts.Length is < 1 or > 256)
            throw new InvalidDataException("Expected a version 1 catalog with 1–256 parts.");
        return new(document.Parts);
    }
    internal PartDefinition this[string id] => _byId.TryGetValue(id, out var p) ? p : throw new InvalidDataException($"Unknown part: {id}.");
    internal CraftLoadout Starter(PartSize size = PartSize.S, EngineRole role = EngineRole.Starter) => new([
        this[$"command-{size}"], this[$"tank-{size}"], this[$"{EngineKey(role)}-{size}"]]);
    internal CraftLoadout Assemble(PartSize upperSize, EngineRole upperEngine, int upperTanks,
        bool twoStages, PartSize boosterSize, EngineRole boosterEngine, int boosterTanks)
    {
        if (upperTanks is < 1 or > 4 || boosterTanks is < 1 or > 4)
            throw new InvalidDataException("Choose one to four tanks per stage.");
        var parts = new List<PartDefinition> { this[$"command-{upperSize}"] };
        for (int i = 0; i < upperTanks; i++) parts.Add(this[$"tank-{upperSize}"]);
        parts.Add(this[$"{EngineKey(upperEngine)}-{upperSize}"]);
        if (twoStages)
        {
            if (boosterSize < upperSize) throw new InvalidDataException("The booster must be at least as wide as the upper stage.");
            parts.Add(this[$"decoupler-{upperSize}"]);
            for (var size = upperSize; size < boosterSize; size++) parts.Add(this[$"adapter-{size}-{size + 1}"]);
            for (int i = 0; i < boosterTanks; i++) parts.Add(this[$"tank-{boosterSize}"]);
            parts.Add(this[$"{EngineKey(boosterEngine)}-{boosterSize}"]);
        }
        return new(parts.ToArray());
    }
    private static string EngineKey(EngineRole role) => role switch {
        EngineRole.Starter => "starter", EngineRole.Vacuum => "vacuum", EngineRole.HeavyLift => "heavy",
        _ => throw new InvalidDataException("Select an engine role.") };
    internal static double Diameter(PartSize size) => size switch {
        PartSize.XS => .625, PartSize.S => 1.25, PartSize.M => 2.5, PartSize.L => 3.75, PartSize.XL => 5,
        _ => throw new InvalidDataException("Unknown size class.") };
    internal static void Validate(PartDefinition? part)
    {
        if (part is null || string.IsNullOrWhiteSpace(part.Id) || string.IsNullOrWhiteSpace(part.Name) ||
            !Enum.IsDefined(part.Kind) || !Enum.IsDefined(part.Top) || !Enum.IsDefined(part.Bottom) || !Enum.IsDefined(part.Role) ||
            !double.IsFinite(part.DryMassKg) || part.DryMassKg <= 0 || !double.IsFinite(part.FuelKg) || part.FuelKg < 0 ||
            !double.IsFinite(part.ThrustNewtons) || part.ThrustNewtons < 0 || !double.IsFinite(part.ExhaustVelocity) || part.ExhaustVelocity < 0)
            throw new InvalidDataException("Invalid part identity, size or physical properties.");
        if ((part.Kind == PartKind.Engine) != (part.Role != EngineRole.None && part.ThrustNewtons > 0 && part.ExhaustVelocity > 0) ||
            (part.Kind != PartKind.Engine && (part.ThrustNewtons != 0 || part.ExhaustVelocity != 0 || part.Role != EngineRole.None)) ||
            (part.Kind == PartKind.Tank ? part.FuelKg <= 0 : part.FuelKg != 0) ||
            (part.Kind == PartKind.Adapter ? part.Top == part.Bottom : part.Top != part.Bottom))
            throw new InvalidDataException($"Inconsistent capabilities or ports on {part.Id}.");
    }
}

