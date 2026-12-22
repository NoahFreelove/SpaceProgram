using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Engine.Sim;

/// <summary>Aggregating validator for system-definition JSON (Phase 11,
/// design record §3–§5). Walks the DTO tree BEFORE any CelestialBody is
/// constructed so every issue in the file is reported in one pass; the
/// constructor checks remain as belt-and-braces for direct construction.
/// Rule ids are API and stable.</summary>
internal static class StarSystemValidator
{
    /// Everything a child's graph rules need from its parent. A null field
    /// means "not computable — its own rule already fired", and every rule
    /// consuming it is suppressed (cascade suppression, design record §5).
    private readonly record struct ParentContext(
        double? Mu, double? Radius, double? SoiRadius, double? AtmosphereTop);

    /// A body's summary for its parent's sibling-overlap check: null when
    /// not computable (own SOI unknown, or orbit not closed/domain-valid).
    private readonly record struct SiblingSummary(
        string Name, double Periapsis, double Apoapsis, double OwnSoi);

    public static SystemValidationReport Validate(string json)
    {
        var issues = new List<ValidationIssue>();
        StarSystem.BodyDto? root;
        try
        {
            root = JsonSerializer.Deserialize<StarSystem.BodyDto>(json, StarSystem.JsonOptions);
        }
        catch (JsonException e)
        {
            return new SystemValidationReport(
                [new(ValidationSeverity.Error, "", "json-syntax", e.Message)]);
        }
        if (root is null)
            return new SystemValidationReport(
                [new(ValidationSeverity.Error, "", "json-syntax", "Empty system definition.")]);

        if (root.Orbit is not null)
            issues.Add(new(ValidationSeverity.Error, DisplayName(root), "root-has-orbit",
                "the root body must not have an orbit; it is the fixed origin of the hierarchy"));

        // Every body is propagated on every tick, and siblings are compared with each other.
        if (Count(root) > StarSystem.MaxBodies)
        {
            issues.Add(new(ValidationSeverity.Error, DisplayName(root), "body-limit",
                $"a system may have at most {StarSystem.MaxBodies} bodies"));
            return new SystemValidationReport(issues);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        // The root has no parent, so nothing about "the parent" is
        // computable for it — every field starts null (cascade suppression
        // applies to the root's own, structurally-invalid orbit too, if it
        // has one; root-has-orbit above already flags that).
        WalkBody(root, parentPath: null, parentName: null, isRoot: true, seen, issues, default);
        return new SystemValidationReport(issues);
    }

    private static int Count(StarSystem.BodyDto body)
    {
        int count = 1;
        foreach (var child in body.Children ?? []) if (child is not null) count += Count(child);
        return count;
    }

    private static string DisplayName(StarSystem.BodyDto dto) =>
        string.IsNullOrWhiteSpace(dto.Name) ? "(unnamed)" : dto.Name;

    /// Walks one body and its subtree, appending every issue found. Returns
    /// this body's (periapsis, apoapsis, ownSoi) summary for its PARENT's
    /// sibling-overlap check — null when not computable (root, or an orbit
    /// that isn't closed and domain-valid).
    private static SiblingSummary? WalkBody(StarSystem.BodyDto dto, string? parentPath,
        string? parentName, bool isRoot, HashSet<string> seen, List<ValidationIssue> issues,
        ParentContext ctx)
    {
        string path = parentPath is null ? DisplayName(dto) : $"{parentPath}/{DisplayName(dto)}";

        if (string.IsNullOrWhiteSpace(dto.Name))
            issues.Add(new(ValidationSeverity.Error, path, "name-missing",
                "body has no name; every body needs a unique one"));
        else if (!seen.Add(dto.Name))
            issues.Add(new(ValidationSeverity.Error, path, "name-duplicate",
                $"the name '{dto.Name}' is already used by another body; names must be unique"));

        if (!isRoot && dto.Orbit is null)
            issues.Add(new(ValidationSeverity.Error, path, "child-missing-orbit",
                "non-root body has no orbit; every child orbits its parent"));

        // Rule order below = §5 table order: mu, radius, (orbit — Task 5),
        // atmosphere, rotation, terrain, sea-level, physics-altitude. Each
        // predicate mirrors its constructor check exactly (same bounds,
        // same strictness) so a body that fails validation would also fail
        // to construct, and vice versa.
        bool muValid = double.IsFinite(dto.Mu) && dto.Mu > 0.0;
        if (!muValid)
            issues.Add(new(ValidationSeverity.Error, path, "mu-invalid",
                $"mu {dto.Mu} must be finite and > 0 (JSON '1e400' parses to Infinity)"));
        bool radiusValid = double.IsFinite(dto.Radius) && dto.Radius > 0.0;
        if (!radiusValid)
            issues.Add(new(ValidationSeverity.Error, path, "radius-invalid",
                $"radius {dto.Radius} m must be finite and > 0"));

        // Orbit domain + graph containment. Mirrors OrbitalElements.Validate
        // (OrbitalElements.cs:76-100) — same bounds, same parabolic band; μ
        // here is the PARENT's, already checked by the parent's own
        // mu-invalid rule, so it is not re-validated here. Gated on !isRoot:
        // the root's orbit (if any) is already reported once, in full, by
        // root-has-orbit above — running these rules on it too would derive
        // extra noise from that single mistake (cascade suppression, design
        // record §5: one mistake produces one report line).
        bool orbitDomainValid = false, orbitClosed = false;
        double? periapsis = null, apoapsis = null;
        if (!isRoot && dto.Orbit is { } o)
        {
            if (!double.IsFinite(o.A) || !double.IsFinite(o.E) || !double.IsFinite(o.I) ||
                !double.IsFinite(o.Raan) || !double.IsFinite(o.ArgPe) ||
                !double.IsFinite(o.MeanAnomalyAtEpoch) || !double.IsFinite(o.Epoch))
                issues.Add(new(ValidationSeverity.Error, path, "orbit-domain",
                    "orbit contains non-finite values"));
            else if (o.E < 0.0)
                issues.Add(new(ValidationSeverity.Error, path, "orbit-domain",
                    $"eccentricity {o.E} must be ≥ 0"));
            else if (Math.Abs(o.E - 1.0) < 1e-9)
                issues.Add(new(ValidationSeverity.Error, path, "orbit-domain",
                    $"eccentricity {o.E} is in the unsupported parabolic band |e − 1| < 1e-9 (PRECISION.md §11)"));
            else if (o.E < 1.0 && o.A <= 0.0)
                issues.Add(new(ValidationSeverity.Error, path, "orbit-domain",
                    $"elliptic orbit (e = {o.E}) requires a > 0, got {o.A} m"));
            else if (o.E > 1.0 && o.A >= 0.0)
                issues.Add(new(ValidationSeverity.Error, path, "orbit-domain",
                    $"hyperbolic orbit (e = {o.E}) requires a < 0, got {o.A} m"));
            else
            {
                orbitDomainValid = true;
                orbitClosed = o.E < 1.0;
                periapsis = o.A * (1.0 - o.E);
                if (orbitClosed) apoapsis = o.A * (1.0 + o.E);
                if (!orbitClosed)
                    issues.Add(new(ValidationSeverity.Error, path, "body-orbit-open",
                        $"eccentricity {o.E} is an open (hyperbolic) orbit; bodies are permanent " +
                        "members of the hierarchy and must be on closed orbits (e < 1)"));
                if (orbitClosed && ctx.Radius is { } pr && periapsis <= pr)
                    issues.Add(new(ValidationSeverity.Error, path, "periapsis-below-surface",
                        $"periapsis {periapsis} m is at or below {parentName}'s surface (radius {pr} m)"));
                if (orbitClosed && ctx.SoiRadius is { } psoi && apoapsis > psoi)
                    issues.Add(new(ValidationSeverity.Error, path, "child-outside-soi",
                        $"apoapsis {apoapsis} m exceeds the parent's SOI {psoi} m; a moon must " +
                        "orbit inside its parent's sphere of influence"));
                // ">" (not ">=") keeps this from stacking on periapsis-below-surface
                // above, which already reported the worse fact for a periapsis at or
                // under the surface.
                if (orbitClosed && ctx.Radius is { } atmPr && ctx.AtmosphereTop is { } atmTop &&
                    periapsis > atmPr && periapsis <= atmPr + atmTop)
                    issues.Add(new(ValidationSeverity.Warning, path, "periapsis-in-atmosphere",
                        $"periapsis {periapsis} m dips into the parent's atmosphere (surface {atmPr} m + " +
                        $"top {atmTop} m); bodies on rails ignore drag, but this is rarely intended"));
            }
        }

        // Own SOI, used both for the physics-altitude SOI clause below and
        // for the context handed down to this body's own children.
        double? ownSoi = isRoot
            ? double.PositiveInfinity
            : muValid && ctx.Mu is { } parentMu && orbitDomainValid && orbitClosed
                ? CelestialBody.SoiRadiusFor(dto.Orbit!.A, dto.Orbit.E, dto.Mu, parentMu, ctx.SoiRadius is double.PositiveInfinity)
                : null;

        // !IsPositiveInfinity keeps this from ever firing against the root's
        // own children, whose ctx.SoiRadius is the root's +∞ "SOI".
        if (ownSoi is { } s && ctx.SoiRadius is { } psoiForOwn &&
            !double.IsPositiveInfinity(psoiForOwn) && apoapsis + s > psoiForOwn)
            issues.Add(new(ValidationSeverity.Warning, path, "soi-exceeds-parent",
                $"apoapsis {apoapsis} m plus this body's own sphere of influence {s} m reaches " +
                $"{apoapsis + s} m, beyond the parent's sphere of influence {psoiForOwn} m; vessels " +
                "near the boundary could get an ambiguous handoff"));

        // Phase 12 (design record §3/§5): two authoring forms behind one
        // model. Task 4's four-rule structure: atmosphere-form-conflict
        // (both forms present) short-circuits everything else for this
        // body — mixing forms is a single, unambiguous mistake, not a
        // license to also run physical-form checks against half-legacy
        // data. The physical form runs species-invalid, species-sum, and
        // atmosphere-physical-invalid in that order (document-order
        // discipline, §5); only when all three are clean AND mu/radius are
        // themselves valid does it resolve masses and derive (ρ₀, H),
        // flowing them through the SAME bounds check the legacy form uses
        // (cascade suppression: a bad mu, a bad species list, or an out-of-
        // band sum all suppress the derived flow-through, exactly like an
        // invalid radius already suppresses sea-level-invalid above). The
        // legacy branch is untouched: byte-for-byte the pre-Phase-12 check.
        double? atmosphereTop = null;
        if (dto.Atmosphere is { } atm)
        {
            if (atm.HasPhysicalFields && atm.HasLegacyFields)
            {
                issues.Add(new(ValidationSeverity.Error, path, "atmosphere-form-conflict",
                    "atmosphere mixes the legacy form (seaLevelDensity/scaleHeight/composition) " +
                    "with the physical form (surfacePressure/temperature/species); pick one"));
            }
            else if (atm.HasPhysicalFields)
            {
                // 1. species-invalid: one issue PER DISTINCT PROBLEM (not one
                // aggregated message for the whole body) — a fixture with two
                // independently-broken species reports two issues, mirroring
                // how the body-level rules above report one line per mistake.
                bool anySpeciesError = false;
                if (atm.Species is not { Length: > 0 })
                {
                    issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                        "physical-form atmosphere needs a species list"));
                    anySpeciesError = true;
                }
                else
                {
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    foreach (StarSystem.SpeciesDto? sp in atm.Species)
                    {
                        // A JSON `null` array element deserializes to a null
                        // SpeciesDto — the same defect class as body-null
                        // (Phase 11) one level down: System.Text.Json does not
                        // enforce the non-nullable element annotation. It is a
                        // report line under the EXISTING species-invalid rule,
                        // never a dereference (Phase 12 final-review finding 1).
                        if (sp is null)
                        {
                            issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                "species[] contains a JSON null instead of a species object"));
                            anySpeciesError = true;
                            continue;
                        }

                        // IsNullOrWhiteSpace, not IsNullOrEmpty: the house
                        // rule for every other name in this walk (name-missing
                        // at :69, DisplayName at :57, CelestialBody's own
                        // constructor). A name that renders as nothing is not
                        // a name — before this it reached AtmosphereSpecies
                        // .Name and the derived Composition tag clean
                        // (adversarial review wf_42fa8434, C8).
                        if (string.IsNullOrWhiteSpace(sp.Name))
                        {
                            issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                "a species has no name; every species in the list needs one"));
                            anySpeciesError = true;
                        }
                        else if (!names.Add(sp.Name))
                        {
                            issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                $"species name '{sp.Name}' is already used by another species " +
                                "in this atmosphere; names must be unique"));
                            anySpeciesError = true;
                        }

                        // Missing (null) reads as "the field is missing", not
                        // as the JSON-default 0.0 — the same missing-vs-invalid
                        // distinction atmosphere-physical-invalid already makes
                        // for surfacePressure/temperature (finding 2). An
                        // EXPLICIT 0.0 still reports the value error below.
                        if (sp.MolarFraction is not { } molarFraction)
                        {
                            issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                $"species '{sp.Name ?? "(unnamed)"}' molarFraction is missing"));
                            anySpeciesError = true;
                        }
                        else if (!double.IsFinite(molarFraction) || molarFraction <= 0.0 ||
                                 molarFraction > 1.0)
                        {
                            issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                $"species '{sp.Name ?? "(unnamed)"}' molar fraction {molarFraction} " +
                                "must be finite, > 0, and <= 1"));
                            anySpeciesError = true;
                        }

                        if (sp.MolarMass is { } mm)
                        {
                            if (!double.IsFinite(mm) || mm <= 0.0)
                            {
                                issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                    $"species '{sp.Name ?? "(unnamed)"}' molarMass {mm} kg/mol " +
                                    "must be finite and > 0"));
                                anySpeciesError = true;
                            }
                        }
                        else if (!string.IsNullOrEmpty(sp.Name) &&
                                 !AtmosphereDerivation.PresetMolarMasses.ContainsKey(sp.Name))
                        {
                            issues.Add(new(ValidationSeverity.Error, path, "species-invalid",
                                $"no molarMass and '{sp.Name}' is not a preset; presets: " +
                                string.Join(", ", AtmosphereDerivation.PresetMolarMasses.Keys
                                    .Order(StringComparer.Ordinal))));
                            anySpeciesError = true;
                        }
                    }
                }

                // 2. species-sum: only meaningful once every fraction was
                // individually valid — summed sequentially in document order
                // (matches AtmosphereDerivation.MeanMolarMass's op order).
                bool speciesOk = !anySpeciesError;
                if (speciesOk)
                {
                    double sum = 0.0;
                    // speciesOk guarantees no null elements and no missing
                    // fractions reached this point (both set anySpeciesError).
                    foreach (StarSystem.SpeciesDto sp in atm.Species!) sum += sp.MolarFraction!.Value;
                    if (Math.Abs(sum - 1.0) > 1e-9)
                    {
                        issues.Add(new(ValidationSeverity.Error, path, "species-sum",
                            $"molar fractions sum to {sum}, off by more than the 1e-9 band; " +
                            "fractions are used as-given, never renormalized (PRECISION §42)"));
                        speciesOk = false;
                    }
                }

                // 3. atmosphere-physical-invalid: missing (null) reads as
                // "the field is missing", not as the JSON-default 0.0 the
                // legacy form's nullable scalars fall back to — a physical
                // atmosphere with only topAltitude + species must not reach
                // Build and dereference a null Value (adversarial finding,
                // Task 3 review).
                var physIssues = new List<string>();
                if (atm.SurfacePressure is not { } surfacePressure)
                    physIssues.Add("surfacePressure is missing");
                else if (!double.IsFinite(surfacePressure) || surfacePressure <= 0.0)
                    physIssues.Add($"surfacePressure {surfacePressure} Pa must be finite and > 0");
                if (atm.Temperature is not { } temperature)
                    physIssues.Add("temperature is missing");
                else if (!double.IsFinite(temperature) || temperature <= 0.0)
                    physIssues.Add($"temperature {temperature} K must be finite and > 0");
                if (physIssues.Count > 0)
                    issues.Add(new(ValidationSeverity.Error, path, "atmosphere-physical-invalid",
                        string.Join("; ", physIssues)));

                // 4. Derived flow-through: only when 1–3 produced nothing AND
                // mu/radius are themselves valid (surface gravity needs both).
                // Resolves masses (preset fallback already proven to exist by
                // species-invalid above), derives (ρ₀, H) via the SAME
                // AtmosphereDerivation the loader calls, then runs them
                // through the existing atmosphere-invalid bounds check —
                // one bounds rule for both authoring forms.
                if (speciesOk && physIssues.Count == 0 && muValid && radiusValid)
                {
                    var resolved = new List<AtmosphereSpecies>();
                    foreach (StarSystem.SpeciesDto sp in atm.Species!)
                    {
                        double molarMass = sp.MolarMass ??
                            AtmosphereDerivation.PresetMolarMasses[sp.Name!];
                        resolved.Add(new AtmosphereSpecies(sp.Name!, sp.MolarFraction!.Value, molarMass));
                    }
                    double meanMolarMass = AtmosphereDerivation.MeanMolarMass(resolved);
                    (double rho0, double h) = AtmosphereDerivation.DeriveExponentialProfile(
                        atm.SurfacePressure!.Value, atm.Temperature!.Value, meanMolarMass,
                        dto.Mu, dto.Radius);
                    double topAltitude = atm.TopAltitude ?? 0.0;
                    if (!double.IsFinite(rho0) || rho0 <= 0.0 ||
                        !double.IsFinite(h) || h <= 0.0 ||
                        !double.IsFinite(topAltitude) || topAltitude <= 0.0)
                        issues.Add(new(ValidationSeverity.Error, path, "atmosphere-invalid",
                            $"atmosphere (derived: seaLevelDensity {rho0} kg/m³, derived: " +
                            $"scaleHeight {h} m, topAltitude {topAltitude} m) — every field must " +
                            "be finite and > 0"));
                    else atmosphereTop = topAltitude;
                }
            }
            else
            {
                double topAltitude = atm.TopAltitude ?? 0.0;
                double seaLevelDensity = atm.SeaLevelDensity ?? 0.0;
                double scaleHeight = atm.ScaleHeight ?? 0.0;
                if (!double.IsFinite(seaLevelDensity) || seaLevelDensity <= 0.0 ||
                    !double.IsFinite(scaleHeight) || scaleHeight <= 0.0 ||
                    !double.IsFinite(topAltitude) || topAltitude <= 0.0)
                    issues.Add(new(ValidationSeverity.Error, path, "atmosphere-invalid",
                        $"atmosphere (seaLevelDensity {seaLevelDensity} kg/m³, scaleHeight " +
                        $"{scaleHeight} m, topAltitude {topAltitude} m) — every field must be finite and > 0"));
                else atmosphereTop = topAltitude;
            }
        }

        if (dto.Rotation is { } rot)
        {
            if (rot.Period == 0.0 || !double.IsFinite(rot.Period) ||
                !double.IsFinite(rot.EpochAngle) || !double.IsFinite(rot.Epoch))
                issues.Add(new(ValidationSeverity.Error, path, "rotation-invalid",
                    $"rotation period {rot.Period} s must be finite and nonzero, angle/epoch finite"));
            if (rot.Axis is { Length: 3 } ax)
            {
                double len = Math.Sqrt(ax[0] * ax[0] + ax[1] * ax[1] + ax[2] * ax[2]);
                if (!double.IsFinite(len) || Math.Abs(len - 1.0) > 1e-9)
                    issues.Add(new(ValidationSeverity.Error, path, "rotation-invalid",
                        $"rotation axis [{ax[0]}, {ax[1]}, {ax[2]}] has length {len}; normalize it " +
                        "to unit length, or omit it for the +Y default"));
            }
            else if (rot.Axis is not null)
                issues.Add(new(ValidationSeverity.Error, path, "rotation-invalid",
                    $"rotation axis has {rot.Axis.Length} components; it needs exactly 3 (or omit for +Y)"));
        }

        if (dto.Terrain is { Shape: { } shape } shaped && (shaped.ToModel(dto.Radius).Shape ?? shape).Problems(shaped.Amplitude) is { Count: > 0 } problems)
            foreach (string problem in problems)
                issues.Add(new(ValidationSeverity.Error, path, "terrain-invalid", "terrain shape: " + problem));
        if (dto.Terrain?.ToModel(dto.Radius) is { } model)
        {
            var ter = StarSystem.TerrainDto.From(model);
            bool amplitudeValid = double.IsFinite(ter.Amplitude) && ter.Amplitude > 0.0;
            bool featureScaleValid = double.IsFinite(ter.FeatureScale) && ter.FeatureScale > 0.0
                && ter.FeatureScale <= Math.PI;
            bool octavesValid = ter.Octaves is >= 1 and <= 12;
            if (!amplitudeValid)
                issues.Add(new(ValidationSeverity.Error, path, "terrain-invalid",
                    $"terrain amplitude {ter.Amplitude} m must be finite and > 0"));
            else if (!featureScaleValid)
                issues.Add(new(ValidationSeverity.Error, path, "terrain-invalid",
                    $"terrain feature scale {ter.FeatureScale} rad must be finite and in (0, π]"));
            else if (!octavesValid)
                issues.Add(new(ValidationSeverity.Error, path, "terrain-invalid",
                    $"terrain octaves {ter.Octaves} must be in [1, 12]"));
            // Lattice coordinates reach 2^(Octaves-1)/FeatureScale; must stay
            // below int32 saturation (mirrors TerrainModel.cs:52).
            else if (Math.Pow(2.0, ter.Octaves - 1) / ter.FeatureScale >= 16_777_216.0)
                issues.Add(new(ValidationSeverity.Error, path, "terrain-invalid",
                    $"terrain feature scale {ter.FeatureScale} is too small for {ter.Octaves} octaves " +
                    "(finest lattice coordinate must stay below 2^24)"));
            else if (atmosphereTop is { } terrainTop && ter.Amplitude >= terrainTop)
                issues.Add(new(ValidationSeverity.Error, path, "terrain-invalid",
                    $"terrain amplitude {ter.Amplitude} m must stay below the atmosphere top {terrainTop} m"));
            // Where there is air the check above is the stricter one.
            else if (atmosphereTop is null && radiusValid &&
                     ter.Amplitude >= (dto.PhysicsAltitude ?? CelestialBody.DefaultPhysicsAltitudeFraction * dto.Radius))
                issues.Add(new(ValidationSeverity.Warning, path, "terrain-above-physics-altitude",
                    $"terrain amplitude {ter.Amplitude} m reaches the physics altitude; vessels on rails could pass " +
                    "through mountains and no crater can form here. Raise physicsAltitude"));
        }

        if (dto.SeaLevel is { } sea)
        {
            bool seaLevelValid = double.IsFinite(sea)
                && (!radiusValid || sea > -dto.Radius)
                && (atmosphereTop is not { } seaAtmTop || sea < seaAtmTop);
            if (!seaLevelValid)
                issues.Add(new(ValidationSeverity.Error, path, "sea-level-invalid",
                    $"sea level {sea} m must be finite" +
                    (radiusValid ? $", greater than -radius ({-dto.Radius} m)" : "") +
                    (atmosphereTop is { } seaTop ? $", and below the atmosphere top ({seaTop} m)" : "")));
        }

        // All three physics-altitude clauses live here, in §5 table order
        // (last) and mutually exclusive: one bad field yields one report line,
        // and the clause that fires is the one CelestialBody's constructor
        // would throw for — it checks the atmosphere top before the SOI too.
        if (dto.PhysicsAltitude is { } pa)
        {
            if (!double.IsFinite(pa) || pa <= 0.0)
                issues.Add(new(ValidationSeverity.Error, path, "physics-altitude-invalid",
                    $"physics altitude {pa} m must be finite and > 0"));
            else if (atmosphereTop is { } paTop && pa < paTop)
                issues.Add(new(ValidationSeverity.Error, path, "physics-altitude-invalid",
                    $"physics altitude {pa} m is below the atmosphere top {paTop} m, which already " +
                    "forces physics; a lower physics altitude could never take effect"));
            else if (radiusValid && ownSoi is { } soi &&
                     dto.Radius + pa * CelestialBody.PhysicsExitMargin >= soi)
                issues.Add(new(ValidationSeverity.Error, path, "physics-altitude-invalid",
                    $"physics altitude {pa} m keeps vessels integrated out to " +
                    $"{dto.Radius + pa * CelestialBody.PhysicsExitMargin} m, at or beyond the body's " +
                    $"sphere of influence ({soi} m) — nothing could ever return to rails"));
        }

        var childCtx = new ParentContext(
            muValid ? dto.Mu : null, radiusValid ? dto.Radius : null, ownSoi, atmosphereTop);

        // sibling-soi-overlap: pairwise over this body's children, in document
        // order, among those with a computable summary. Deliberately radial-only
        // (ignores phasing/inclination — conservative, the right bias for a lint).
        // The warning is attached to the LATER sibling of each intersecting pair,
        // right after that sibling's own subtree walk completes, so it lands
        // grouped with that body's other issues.
        var priorSiblings = new List<SiblingSummary>();
        foreach (StarSystem.BodyDto? child in dto.Children ?? [])
        {
            // A JSON `null` array element deserializes to a null DTO —
            // System.Text.Json does not enforce the non-nullable element
            // annotation. It is a report line, never a dereference: Validate
            // never throws (adversarial review wf_84063d2e; §5 amendment).
            if (child is null)
            {
                issues.Add(new(ValidationSeverity.Error, $"{path}/(null)", "body-null",
                    "children[] contains a JSON null instead of a body object"));
                continue;
            }

            SiblingSummary? summary = WalkBody(
                child, path, DisplayName(dto), isRoot: false, seen, issues, childCtx);
            if (summary is { } cur)
            {
                double curStart = cur.Periapsis - cur.OwnSoi;
                double curEnd = cur.Apoapsis + cur.OwnSoi;
                foreach (SiblingSummary prev in priorSiblings)
                {
                    double prevStart = prev.Periapsis - prev.OwnSoi;
                    double prevEnd = prev.Apoapsis + prev.OwnSoi;
                    if (Math.Max(prevStart, curStart) <= Math.Min(prevEnd, curEnd))
                        issues.Add(new(ValidationSeverity.Warning, $"{path}/{cur.Name}", "sibling-soi-overlap",
                            $"{cur.Name}'s influence annulus [{curStart} m, {curEnd} m] overlaps " +
                            $"{prev.Name}'s [{prevStart} m, {prevEnd} m]; patched conics cannot represent " +
                            "two overlapping spheres of influence"));
                }
                priorSiblings.Add(cur);
            }
        }

        return periapsis is { } peri && apoapsis is { } apo && ownSoi is { } ownSoiForSummary
            ? new SiblingSummary(DisplayName(dto), peri, apo, ownSoiForSummary)
            : null;
    }
}
