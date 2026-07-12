using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Sim;

/// <summary>
/// The loaded body hierarchy plus name lookup. Built from a JSON system
/// definition (Phase 2). The JSON is SI + radians throughout — no unit
/// conversion happens at load (Invariant 8; converting is a UI/display
/// concern, never a data concern).
/// </summary>
/// <remarks>
/// Schema (all numbers double, case-insensitive property names):
/// <code>
/// { "name": "...", "mu": ..., "radius": ...,
///   "children": [ { "name": "...", "mu": ..., "radius": ...,
///                   "orbit": { "a":, "e":, "i":, "raan":, "argPe":,
///                              "meanAnomalyAtEpoch":, "epoch": },
///                   "children": [...] } ] }
/// </code>
/// The root has no orbit; every child needs one. `orbit.mu` is implied by
/// the parent and not part of the schema (single source of truth).
/// </remarks>
public sealed class StarSystem
{
    private readonly Dictionary<string, CelestialBody> _byName;

    private StarSystem(CelestialBody root, Dictionary<string, CelestialBody> byName)
    {
        Root = root;
        _byName = byName;
    }

    /// <summary>The central star; the origin of absolute coordinates.</summary>
    public CelestialBody Root { get; }

    /// <summary>All bodies, including the root.</summary>
    public IReadOnlyCollection<CelestialBody> Bodies => _byName.Values;

    /// <summary>Lookup by unique name; throws on unknown names.</summary>
    public CelestialBody this[string name] =>
        _byName.TryGetValue(name, out CelestialBody? body)
            ? body
            : throw new KeyNotFoundException($"No body named '{name}'.");

    /// <summary>Parses a system definition from JSON text.</summary>
    public static StarSystem LoadFromJson(string json)
    {
        BodyDto root = JsonSerializer.Deserialize<BodyDto>(json, JsonOptions)
            ?? throw new InvalidDataException("Empty system definition.");
        if (root.Orbit is not null)
            throw new InvalidDataException("The root body must not have an orbit.");

        var byName = new Dictionary<string, CelestialBody>(StringComparer.Ordinal);
        CelestialBody rootBody = Build(root, parent: null, byName);
        return new StarSystem(rootBody, byName);
    }

    /// <summary>Loads a system definition from a file path.</summary>
    public static StarSystem LoadFromJsonFile(string path) =>
        LoadFromJson(File.ReadAllText(path));

    private static CelestialBody Build(
        BodyDto dto, CelestialBody? parent, Dictionary<string, CelestialBody> byName)
    {
        if (dto.Name is null)
            throw new InvalidDataException("Body without a name.");
        if (parent is not null && dto.Orbit is null)
            throw new InvalidDataException($"Child body '{dto.Name}' has no orbit.");

        OrbitalElements? orbit = dto.Orbit is { } o && parent is not null
            ? new OrbitalElements(
                o.A, o.E, o.I, o.Raan, o.ArgPe, o.MeanAnomalyAtEpoch, o.Epoch,
                parent.GravitationalParameter)
            : null;

        var body = new CelestialBody(dto.Name, dto.Mu, dto.Radius, parent, orbit);
        if (!byName.TryAdd(dto.Name, body))
            throw new InvalidDataException($"Duplicate body name '{dto.Name}'.");

        foreach (BodyDto child in dto.Children ?? [])
            Build(child, body, byName);
        return body;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed record BodyDto(
        string? Name,
        double Mu,
        double Radius,
        OrbitDto? Orbit,
        BodyDto[]? Children);

    private sealed record OrbitDto(
        double A,
        double E,
        double I,
        double Raan,
        [property: JsonPropertyName("argPe")] double ArgPe,
        double MeanAnomalyAtEpoch,
        double Epoch);
}
