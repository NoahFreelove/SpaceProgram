using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// { "name": "...", "mu": ..., "radius": ..., "physicsAltitude": ...,
///   "rotation": { "period":, "epochAngle":, "axis": [x,y,z], "epoch": },
///   "atmosphere": { "seaLevelDensity":, "scaleHeight":, "topAltitude":,
///                   "composition": "..." },
///   "children": [ { "name": "...", "mu": ..., "radius": ...,
///                   "orbit": { "a":, "e":, "i":, "raan":, "argPe":,
///                              "meanAnomalyAtEpoch":, "epoch": },
///                   "children": [...] } ] }
/// </code>
/// The root has no orbit; every child needs one. `orbit.mu` is implied by
/// the parent and not part of the schema (single source of truth).
/// `rotation` and `atmosphere` are optional on any body (Phase 7):
/// rotation.axis defaults to +Y (ecliptic normal), negative period spins
/// retrograde, and a tidally locked moon simply sets period = its orbital
/// period. `physicsAltitude` (round 7) is optional too: it defaults to the
/// atmosphere top, or to 2% of the radius on an airless body, and is the
/// height below which vessels are integrated rather than propagated
/// analytically (PRECISION.md §38).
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

    /// <summary>Parses a system definition from JSON text. Validates first
    /// (<see cref="StarSystemValidator"/>) and refuses the file with a single
    /// <see cref="InvalidDataException"/> listing every error when
    /// <see cref="SystemValidationReport.HasErrors"/> — Phase 11, ratified
    /// decision 1. Warnings never block loading; if any are present, the
    /// exception's message (error case only) gets a one-line trailer
    /// pointing at <see cref="Validate"/> for the full report.</summary>
    public static StarSystem LoadFromJson(string json)
    {
        SystemValidationReport report = StarSystemValidator.Validate(json);
        if (report.HasErrors)
        {
            int warnings = report.Warnings.Count();
            string message = string.Join("\n", report.Errors.Select(SystemValidationReport.Format));
            if (warnings > 0)
                message += $"\n…and {warnings} warning(s); call StarSystem.Validate for the full report.";
            throw new InvalidDataException(message);
        }

        // Belt-and-braces: the validator above mirrors every constructor
        // check, so this should never throw on a validator-clean file. Kept
        // as a second line of defense rather than trusted blindly.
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

    /// <summary>Validates a system definition without building it. Never
    /// throws on content: even malformed JSON becomes a single
    /// "json-syntax" error carrying the parser's line and byte position.
    /// <see cref="LoadFromJson"/> runs exactly this pass first and refuses
    /// the file when <see cref="SystemValidationReport.HasErrors"/>.</summary>
    public static SystemValidationReport Validate(string json) =>
        StarSystemValidator.Validate(json);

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

        BodyRotation? rotation = dto.Rotation is { } r
            ? new BodyRotation(
                r.Period, r.EpochAngle,
                r.Axis is { Length: 3 } axis
                    ? new Engine.Core.Vec3d(axis[0], axis[1], axis[2])
                    : Engine.Core.Vec3d.UnitY,
                r.Epoch)
            : null;

        AtmosphereModel? atmosphere = dto.Atmosphere is { } atm
            ? new AtmosphereModel(
                atm.SeaLevelDensity, atm.ScaleHeight, atm.TopAltitude,
                atm.Composition ?? "")
            : null;

        TerrainModel? terrain = dto.Terrain is { } ter
            ? new TerrainModel(ter.Seed, ter.Amplitude, ter.FeatureScale, ter.Octaves)
            : null;

        var body = new CelestialBody(
            dto.Name, dto.Mu, dto.Radius, parent, orbit, rotation, atmosphere,
            terrain, dto.SeaLevel, dto.PhysicsAltitude);
        if (!byName.TryAdd(dto.Name, body))
            throw new InvalidDataException($"Duplicate body name '{dto.Name}'.");

        foreach (BodyDto child in dto.Children ?? [])
            Build(child, body, byName);
        return body;
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal sealed record BodyDto(
        string? Name,
        double Mu,
        double Radius,
        OrbitDto? Orbit,
        RotationDto? Rotation,
        AtmosphereDto? Atmosphere,
        TerrainDto? Terrain,
        double? SeaLevel,
        double? PhysicsAltitude,
        BodyDto[]? Children);

    internal sealed record TerrainDto(
        int Seed,
        double Amplitude,
        double FeatureScale,
        int Octaves);

    internal sealed record RotationDto(
        double Period,
        double EpochAngle,
        double[]? Axis,
        double Epoch);

    internal sealed record AtmosphereDto(
        double SeaLevelDensity,
        double ScaleHeight,
        double TopAltitude,
        string? Composition);

    internal sealed record OrbitDto(
        double A,
        double E,
        double I,
        double Raan,
        [property: JsonPropertyName("argPe")] double ArgPe,
        double MeanAnomalyAtEpoch,
        double Epoch);
}
