using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;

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
///   "terrain": { "seed":, "amplitude":, "featureScale":, "octaves":,
///                "shape": { ... optional geology, see TerrainShape ... } },
///   "seaLevel": ...,
///   "children": [ { "name": "...", "mu": ..., "radius": ...,
///                   "orbit": { "a":, "e":, "i":, "raan":, "argPe":,
///                              "meanAnomalyAtEpoch":, "epoch": },
///                   "children": [...] } ] }
/// { "name": "...", "barycentre": { ...as orbit... }, "children": [ first, second, ... ] }
/// </code>
/// `luminosity` (the Sun being 1) makes a body a sun; a root that does not give
/// one has 1. A `barycentre` is a point instead of a body: its first two
/// children go round each other on the orbit given there and have none of their own.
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
        var suns = new List<CelestialBody>();
        void Visit(CelestialBody body)
        {
            if (body.Luminosity > 0) suns.Add(body);
            HasPairs |= body.IsBarycentre;
            foreach (CelestialBody child in body.Children) Visit(child);
        }
        Visit(root);
        Suns = suns;
    }

    /// <summary>The central star, or the point that several go round; the origin of absolute coordinates.</summary>
    public CelestialBody Root { get; }

    /// <summary>Everything that shines, from the root downwards. Events neither light nor put out a star.</summary>
    public IReadOnlyList<CelestialBody> Suns { get; }

    /// <summary>The sun that is brightest at a place, given in metres from the root. The root where there is only one.</summary>
    public CelestialBody SunOver(in Vec3d place, double timeSeconds)
    {
        if (Suns.Count < 2) return Suns.Count == 1 ? Suns[0] : Root;
        CelestialBody best = Suns[0]; double most = -1;
        foreach (var sun in Suns)
        {
            double flux = sun.Luminosity / Math.Max(1.0, (sun.AbsolutePosition(timeSeconds) - place).LengthSquared);
            if (flux > most) (best, most) = (sun, flux);
        }
        return best;
    }

    /// <summary>True when some of its bodies go round each other (<see cref="CelestialBody.Pair"/>).</summary>
    public bool HasPairs { get; private set; }

    /// <summary>All bodies, including the root.</summary>
    /// <remarks>A LIVE view over <c>_byName.Values</c> — its enumeration
    /// order is Dictionary insertion/bucket order, NOT any tree or otherwise
    /// deterministic order, and it can change across .NET versions or after
    /// <see cref="AddBodyInternal"/>/<see cref="RemoveBodyInternal"/> churn.
    /// This must never feed sim state: the Phase 13b transaction snapshots
    /// the hierarchy by a deterministic pre-order tree walk, never by
    /// iterating <see cref="Bodies"/> or <c>_byName</c> directly.</remarks>
    public IReadOnlyCollection<CelestialBody> Bodies => _byName.Values;

    /// <summary>Lookup by unique name; throws on unknown names.</summary>
    public CelestialBody this[string name] =>
        _byName.TryGetValue(name, out CelestialBody? body)
            ? body
            : throw new KeyNotFoundException($"No body named '{name}'.");

    /// <summary>An independent copy of every body as it stands now, for looking ahead on
    /// another thread while this system flies on. Nothing in it refers back here, and
    /// changing either leaves the other alone. A body inside an n-body window is copied
    /// on its stored orbit, which is not where the window is taking it, so do not plan
    /// from a copy made during one (PRECISION.md §76).</summary>
    public StarSystem Copy()
    {
        var byName = new Dictionary<string, CelestialBody>(StringComparer.Ordinal);
        CelestialBody Clone(CelestialBody source, CelestialBody? parent)
        {
            var body = new CelestialBody(source, parent);
            byName.Add(body.Name, body);
            foreach (CelestialBody child in source.Children)
                Clone(child, body);
            return body;
        }
        return new StarSystem(Clone(Root, null), byName);
    }

    // ---- chokepoint-only mutators (Phase 13b, B10) -----------------------
    //
    // Mirrors CelestialBody's mutator group (CelestialBody.cs, "chokepoint-
    // only mutators (Phase 13b, B10)"): DUMB registry surgery only, no
    // hierarchy wiring of its own — the transaction (BodyTransaction.Commit,
    // Task 6) is responsible for CelestialBody.SetParentInternal /
    // DetachChildInternal around these calls. Internal so no game code can
    // bypass the chokepoint; from outside this assembly the registry is
    // read-only (via Bodies / the indexer). NOTHING calls these yet.

    /// <summary>
    /// Registers <paramref name="body"/> under its <see cref="CelestialBody.Name"/>.
    /// Throws if that name is already taken — a silent overwrite would leave
    /// the previous body reachable by reference (e.g. a vessel's
    /// <c>Parent</c>) while unreachable by name through this indexer, a
    /// strictly worse failure than a loud, actionable throw.
    /// </summary>
    /// <remarks>See the <see cref="Bodies"/> ordering warning: this changes
    /// dictionary enumeration order, which must never be relied upon.</remarks>
    /// <exception cref="ArgumentException">A body named <c>body.Name</c> is
    /// already registered.</exception>
    internal void AddBodyInternal(CelestialBody body)
    {
        if (!_byName.TryAdd(body.Name, body))
            throw new ArgumentException(
                $"A body named '{body.Name}' is already registered in this system.",
                nameof(body));
    }

    /// <summary>
    /// Unregisters <paramref name="body"/> by name. The caller guarantees
    /// <paramref name="body"/> has no children left (via
    /// <see cref="CelestialBody.DetachChildInternal"/> on the affected
    /// parent, or by having reparented them elsewhere first) — a body
    /// removed from the registry while still linked from a parent's
    /// <see cref="CelestialBody.Children"/> would be reachable from the tree
    /// but not by name, an inconsistent hierarchy. This check is a
    /// chokepoint-discipline BACKSTOP, not validation this method performs
    /// on the caller's behalf.
    /// </summary>
    /// <remarks>See the <see cref="Bodies"/> ordering warning: this changes
    /// dictionary enumeration order, which must never be relied upon.</remarks>
    /// <exception cref="InvalidOperationException"><paramref name="body"/>
    /// still has children attached.</exception>
    internal void RemoveBodyInternal(CelestialBody body)
    {
        if (body.Children.Count > 0)
            throw new InvalidOperationException(
                $"Cannot remove '{body.Name}': it still has {body.Children.Count} " +
                "child bodies attached — detach or reparent them first.");
        _byName.Remove(body.Name);
    }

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
        CelestialBody rootBody = Build(root.WithPair(), parent: null, byName);
        return new StarSystem(rootBody, byName);
    }

    /// <summary>Most bodies in one system, those that events add included.</summary>
    public const int MaxBodies = 500;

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
        BodyDto dto, CelestialBody? parent, Dictionary<string, CelestialBody> byName, Other? other = null)
    {
        if (dto.Name is null)
            throw new InvalidDataException("Body without a name.");
        // The first two below a barycentre have no orbit of their own in the file (PRECISION.md §86).
        double? pairSoi = null;
        OrbitalElements? orbit = null;
        if (parent?.Pair is { } around && other is { } o2)
        {
            orbit = PairOrbit.Member(around, dto.Mu, o2.Mu, o2.IsFirst);
            pairSoi = PairOrbit.SphereOfInfluence(around, dto.Mu, o2.Mu);
        }
        else if (parent is not null && dto.Orbit is null)
            throw new InvalidDataException($"Child body '{dto.Name}' has no orbit.");
        else if (dto.Orbit is { } o && parent is not null)
            orbit = o.ToElements(parent.GravitationalParameter);

        BodyRotation? rotation = dto.Rotation is { } r
            ? new BodyRotation(
                r.Period, r.EpochAngle,
                r.Axis is { Length: 3 } axis
                    ? new Engine.Core.Vec3d(axis[0], axis[1], axis[2])
                    : Engine.Core.Vec3d.UnitY,
                r.Epoch)
            : null;

        (AtmosphereModel? atmosphere, IReadOnlyList<AtmosphereSpecies>? atmosphereSpecies) =
            BuildAtmosphere(dto);

        TerrainModel? terrain = dto.Terrain?.ToModel(dto.Radius);

        var body = new CelestialBody(
            dto.Name, dto.Mu, dto.Radius, parent, orbit, rotation, atmosphere,
            terrain, dto.SeaLevel, dto.PhysicsAltitude, atmosphereSpecies,
            dto.Luminosity ?? (parent is null && dto.Barycentre is null ? 1 : 0), dto.Barycentre?.ToElements(dto.Mu), pairSoi);
        if (!byName.TryAdd(dto.Name, body))
            throw new InvalidDataException($"Duplicate body name '{dto.Name}'.");

        BodyDto[] children = [.. (dto.Children ?? []).Select(c => c.WithPair())];
        for (int i = 0; i < children.Length; i++)
            Build(children[i], body, byName, dto.Barycentre is not null && i < 2 ? new Other(children[1 - i].Mu, i == 1) : null);
        return body;
    }

    /// <summary>What one of a pair needs to know about the other.</summary>
    private readonly record struct Other(double Mu, bool IsFirst);

    /// <summary>Builds the resolved <see cref="AtmosphereModel"/> (and, for
    /// the physical form, the authored <see cref="AtmosphereSpecies"/> list)
    /// from a body's DTO (Phase 12, design record §3/§4). Two authoring
    /// forms behind one unchanged model: legacy scalars are trusted
    /// verbatim; the physical form (surfacePressure/temperature/species) is
    /// derived via <see cref="AtmosphereDerivation"/> — the same
    /// implementation the validator uses, so results are bit-identical
    /// wherever consumed. Assumes a validated tree (<see cref="LoadFromJson"/>
    /// always validates first); the both-forms check below is belt-and-braces
    /// only — the validator's "atmosphere-form-conflict" rule is the real
    /// front line.</summary>
    private static (AtmosphereModel?, IReadOnlyList<AtmosphereSpecies>?) BuildAtmosphere(BodyDto dto)
    {
        if (dto.Atmosphere is not { } atm)
            return (null, null);

        if (atm.HasPhysicalFields && atm.HasLegacyFields)
            throw new InvalidDataException(
                $"Body '{dto.Name}' mixes the legacy atmosphere form (seaLevelDensity/" +
                "scaleHeight/composition) with the physical form (surfacePressure/" +
                "temperature/species); pick one.");

        double topAltitude = atm.TopAltitude ?? 0.0;

        if (!atm.HasPhysicalFields)
        {
            var legacy = new AtmosphereModel(
                atm.SeaLevelDensity!.Value, atm.ScaleHeight!.Value, topAltitude,
                atm.Composition ?? "");
            return (legacy, null);
        }

        var resolved = new List<AtmosphereSpecies>();
        foreach (SpeciesDto? s in atm.Species ?? [])
        {
            // Belt-and-braces (house style, matches ResolvePresetMolarMass
            // below): the validator's species-invalid rule is the real
            // front line against a JSON `null` array element — this throw
            // is unreachable behind a validated tree (Phase 12 final-review
            // finding 1c).
            if (s is null)
                throw new InvalidDataException(
                    $"Body '{dto.Name}' has a species[] entry that is a JSON null instead of " +
                    "a species object.");
            double molarMass = s.MolarMass ?? ResolvePresetMolarMass(dto.Name, s.Name);
            resolved.Add(new AtmosphereSpecies(s.Name!, s.MolarFraction!.Value, molarMass));
        }
        double meanMolarMass = AtmosphereDerivation.MeanMolarMass(resolved);
        (double rho0, double h) = AtmosphereDerivation.DeriveExponentialProfile(
            atm.SurfacePressure!.Value, atm.Temperature!.Value, meanMolarMass, dto.Mu, dto.Radius);
        // Composition tag = species names joined "/" ordered fraction-
        // descending, ties by document order (OrderByDescending is a
        // documented-stable LINQ sort). The AUTHORED list handed to the body
        // keeps document order — only the display tag is reordered.
        string composition = string.Join("/",
            resolved.OrderByDescending(s => s.MolarFraction).Select(s => s.Name));
        var physical = new AtmosphereModel(rho0, h, topAltitude, composition);
        return (physical, resolved);
    }

    /// <summary>Resolves one species' molar mass: an explicit value always
    /// wins (checked by the caller before this is reached); otherwise the
    /// preset table by exact name. Task 4's validator front-runs this with a
    /// proper "species-invalid" report; this throw is the belt-and-braces
    /// fallback for a tree that reaches Build unvalidated.</summary>
    private static double ResolvePresetMolarMass(string? bodyName, string? speciesName) =>
        speciesName is not null &&
        AtmosphereDerivation.PresetMolarMasses.TryGetValue(speciesName, out double preset)
            ? preset
            : throw new InvalidDataException(
                $"Body '{bodyName}' has a species '{speciesName ?? "(unnamed)"}' with no " +
                "molarMass, and it is not a recognized preset.");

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
        BodyDto[]? Children,
        double? Luminosity = null,
        OrbitDto? Barycentre = null)
    {
        /// <summary>A barycentre with the mass of its pair and a radius filled in; anything else as it is.</summary>
        internal BodyDto WithPair() => Barycentre is null ? this
            : this with { Mu = Together, Radius = PairOrbit.PointRadius };

        /// <summary>Its mass, or that of the pair below it. The depth is that of the file, which the parser limits.</summary>
        internal double Together => Barycentre is null || Children is not { Length: >= 2 } || Children[0] is null || Children[1] is null
            ? Mu : Children[0].Together + Children[1].Together;
    }

    /// <summary><see cref="Shape"/> replaces the plain fractal, so featureScale and octaves may be
    /// omitted with it; its lengths refer to the body's own radius unless the file says otherwise.</summary>
    internal sealed record TerrainDto(
        int Seed,
        double Amplitude,
        double FeatureScale,
        int Octaves,
        TerrainShape? Shape = null)
    {
        internal TerrainModel ToModel(double radius) => new(Seed, Amplitude,
            Shape is not null && FeatureScale == 0 ? 1 : FeatureScale, Shape is not null && Octaves == 0 ? 1 : Octaves)
        { Shape = Shape is { ReferenceRadius: 0 } ? Shape with { ReferenceRadius = radius } : Shape };
        internal static TerrainDto From(in TerrainModel t) => new(t.Seed, t.AmplitudeMeters, t.FeatureScale, t.Octaves, t.Shape);
    }

    internal sealed record RotationDto(
        double Period,
        double EpochAngle,
        double[]? Axis,
        double Epoch);

    /// <summary>Atmosphere DTO supporting two authoring forms (Phase 12,
    /// design record §3): the legacy scalar profile (seaLevelDensity/
    /// scaleHeight/composition) and the physical form (surfacePressure/
    /// temperature/species), from which the profile is derived via
    /// <see cref="AtmosphereDerivation"/>. All scalar fields are nullable so
    /// either form (or neither) can be present; <see cref="TopAltitude"/> is
    /// required in BOTH forms — a missing value reads as the JSON default
    /// 0.0, which fails the atmosphere-invalid "> 0" check exactly as
    /// before nullability was introduced (behavior unchanged for the legacy
    /// path).</summary>
    internal sealed record AtmosphereDto(
        double? SeaLevelDensity,
        double? ScaleHeight,
        double? TopAltitude,
        string? Composition,
        double? SurfacePressure,
        double? Temperature,
        SpeciesDto[]? Species)
    {
        /// <summary>True when any physical-form field is present. Reused
        /// verbatim by <see cref="StarSystemValidator"/> (Task 4).</summary>
        internal bool HasPhysicalFields =>
            SurfacePressure is not null || Temperature is not null || Species is not null;

        /// <summary>True when any legacy-form field is present. Reused
        /// verbatim by <see cref="StarSystemValidator"/> (Task 4).</summary>
        internal bool HasLegacyFields =>
            SeaLevelDensity is not null || ScaleHeight is not null || Composition is not null;
    }

    /// <summary>One authored atmospheric constituent (Phase 12, design
    /// record §4/§6). <see cref="MolarMass"/> is optional: an explicit value
    /// always wins over the preset table; omitted, the name must match a
    /// preset exactly (case-sensitive). <see cref="MolarFraction"/> is also
    /// optional — a missing value reads as "missing" (species-invalid), not
    /// as the JSON default 0.0 (Phase 12 final-review finding 2).</summary>
    internal sealed record SpeciesDto(string? Name, double? MolarFraction, double? MolarMass);

    internal sealed record OrbitDto(
        double A,
        double E,
        double I,
        double Raan,
        [property: JsonPropertyName("argPe")] double ArgPe,
        double MeanAnomalyAtEpoch,
        double Epoch)
    {
        internal OrbitalElements ToElements(double mu) => new(A, E, I, Raan, ArgPe, MeanAnomalyAtEpoch, Epoch, mu);
    }
}
