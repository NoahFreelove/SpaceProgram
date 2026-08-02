# Phase 11 — System Authoring Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Aggregating, actionable validation of hand-written system JSON (always-on in `LoadFromJson`, plus a `StarSystem.Validate` report API), a local-context orbit-visibility helper and per-body display fields in Demo.Common, and Demo.Phase11 — an authoring sandbox demo.

**Architecture:** Validation runs over the internal DTO tree *before* any `CelestialBody` is constructed, so every issue in the file is reported at once; constructor checks stay as belt-and-braces. The Laplace SOI formula is extracted to one internal static used by both the constructor and the validator (bit-identical by construction). Display fields and orbit-context selection are demo-side (file-linked into Demo projects and the Sim test project), keeping Engine.Sim headless and free of render concerns.

**Tech Stack:** C# 13 on net10.0, System.Text.Json, xUnit. No new packages.

**Authority:** `docs/PROPOSAL-PHASE-11-SYSTEM-AUTHORING.md` (ratified in full, Noah, 2026-08-02). Section references (§) below point there. CLAUDE.md overrides everything.

## Global Constraints

- `Engine.Sim` must not contain the token `float` (CLAUDE.md Invariant 1). Test and demo projects may use `System.Numerics.Vector3`.
- No new NuGet dependencies.
- All rule comparisons are exact double comparisons — no epsilon slop (ratified decision 10).
- Rule ids are API: stable kebab-case strings, matched by tests (§4).
- Issue order = document order: pre-order body traversal; within a body, the rule order of §5's tables; `sibling-soi-overlap` attaches to the *later* sibling.
- Existing public signatures unchanged; Engine.Sim additions are exactly: `ValidationSeverity`, `ValidationIssue`, `SystemValidationReport`, `StarSystem.Validate` (§9).
- All existing tests stay green (508 at start: Core 82, Platform 80, Rendering 118, Sim 228+2 skipped) — except the deliberate, ratified `LoadFromJson` behavior change in Task 7, where affected loader tests are updated red-first.
- Commits: conventional messages, and every commit ends with the two trailer lines used throughout this repo:
  `Co-Authored-By: Claude Fable 5 <noreply@anthropic.com>` and
  `Claude-Session: https://claude.ai/code/session_01SBFCgzM42HZid4rK6arJLc`.
- After this plan completes, the standing round rhythm continues OUTSIDE it: ONE adversarial review (ratified shape: 3 opus finders + sonnet refuters, worktree-isolated), fixes red-first with mutation verification, measured evidence artifact, REVIEW-QUEUE entry, Noah's UAT.

**Known deviation to surface in the queue entry:** §8 says `system-broken.json` trips *every* error rule; `json-syntax` cannot co-exist with content rules in one parseable file. The broken file covers every content rule; `json-syntax` is exercised by test pin and, in UAT, by hand-breaking the JSON and pressing R (the demo is an authoring loop — that *is* the feature).

---

### Task 1: Extract `LaplaceSoiRadius`

**Files:**
- Modify: `src/Engine.Sim/CelestialBody.cs` (SOI assignment at ~lines 85–88)
- Test: existing `tests/Engine.Sim.Tests/ModeControllerTests.cs` (`SoiRadius_MatchesLaplaceFormula`, golden value)

**Interfaces:**
- Produces: `internal static double CelestialBody.LaplaceSoiRadius(double semiMajorAxis, double mu, double parentMu)` — used by the validator (Task 5) and the constructor.

- [ ] **Step 1: Extract the static.** In `CelestialBody`, add:

```csharp
/// <summary>Laplace sphere-of-influence radius a·(μ/μ_parent)^(2/5),
/// meters. The single implementation (design record §3); the
/// constructor and StarSystemValidator both call it, so the numbers
/// are bit-identical by construction.</summary>
internal static double LaplaceSoiRadius(double semiMajorAxis, double mu, double parentMu) =>
    semiMajorAxis * Math.Pow(mu / parentMu, 0.4);
```

and change the constructor assignment to:

```csharp
SoiRadius = parent is null
    ? double.PositiveInfinity
    : LaplaceSoiRadius(orbit!.Value.SemiMajorAxis,
                       gravitationalParameter, parent.GravitationalParameter);
```

Same operations, same order — bit-identical results.

- [ ] **Step 2: Verify.** Run: `dotnet test tests/Engine.Sim.Tests --filter SoiRadius_MatchesLaplaceFormula`. Expected: PASS (golden value unchanged). Then full `dotnet test`: 508 green.

- [ ] **Step 3: Commit** — `refactor(sim): extract LaplaceSoiRadius; single SOI implementation for Phase 11 validator` (+ trailers).

---

### Task 2: Report types

**Files:**
- Create: `src/Engine.Sim/SystemValidation.cs`
- Test: create `tests/Engine.Sim.Tests/SystemValidationTests.cs`

**Interfaces:**
- Produces (public, §4 of the design record verbatim — copy the XML docs from there):
  - `enum ValidationSeverity { Warning, Error }`
  - `readonly record struct ValidationIssue(ValidationSeverity Severity, string BodyPath, string Rule, string Message)`
  - `sealed class SystemValidationReport` — `internal SystemValidationReport(IEnumerable<ValidationIssue> issues)`, `IReadOnlyList<ValidationIssue> Issues`, `bool HasErrors`, `IEnumerable<ValidationIssue> Errors`, `IEnumerable<ValidationIssue> Warnings`, `override string ToString()`, and `internal static string Format(ValidationIssue issue)`.

- [ ] **Step 1: Write failing tests** in `SystemValidationTests.cs`:

```csharp
using System.Linq;
using Engine.Sim;
using Xunit;

public sealed class SystemValidationTests
{
    private static readonly ValidationIssue Err = new(
        ValidationSeverity.Error, "Root/P", "mu-invalid", "mu -5 must be finite and > 0");
    private static readonly ValidationIssue Warn = new(
        ValidationSeverity.Warning, "Root/P/M", "periapsis-in-atmosphere", "periapsis skims the air");

    [Fact]
    public void Report_SplitsSeveritiesAndPreservesDocumentOrder()
    {
        var r = new SystemValidationReport([Err, Warn]);
        Assert.True(r.HasErrors);
        Assert.Equal(["mu-invalid"], r.Errors.Select(i => i.Rule));
        Assert.Equal(["periapsis-in-atmosphere"], r.Warnings.Select(i => i.Rule));
        Assert.Equal(2, r.Issues.Count);
    }

    [Fact]
    public void Report_FormatsOneLinePerIssue_AndValidWhenEmpty()
    {
        var r = new SystemValidationReport([Err, Warn]);
        Assert.Equal(
            "ERROR Root/P — mu -5 must be finite and > 0 [mu-invalid]\n" +
            "WARNING Root/P/M — periapsis skims the air [periapsis-in-atmosphere]",
            r.ToString());
        Assert.Equal("system definition valid.", new SystemValidationReport([]).ToString());
        Assert.False(new SystemValidationReport([]).HasErrors);
    }

    [Fact]
    public void Report_FileLevelIssueFormatsWithFileMarker()
    {
        var issue = new ValidationIssue(ValidationSeverity.Error, "", "json-syntax", "bad token");
        Assert.Equal("ERROR (file) — bad token [json-syntax]",
            new SystemValidationReport([issue]).ToString());
    }
}
```

- [ ] **Step 2: Run to verify failure.** `dotnet test tests/Engine.Sim.Tests --filter SystemValidationTests` — FAIL: types missing.

- [ ] **Step 3: Implement** `src/Engine.Sim/SystemValidation.cs` (XML docs copied from design record §4):

```csharp
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Sim;

public enum ValidationSeverity { Warning, Error }

public readonly record struct ValidationIssue(
    ValidationSeverity Severity, string BodyPath, string Rule, string Message);

public sealed class SystemValidationReport
{
    private readonly ValidationIssue[] _issues;

    internal SystemValidationReport(IEnumerable<ValidationIssue> issues)
        => _issues = issues.ToArray();

    public IReadOnlyList<ValidationIssue> Issues => _issues;
    public bool HasErrors => _issues.Any(i => i.Severity == ValidationSeverity.Error);
    public IEnumerable<ValidationIssue> Errors =>
        _issues.Where(i => i.Severity == ValidationSeverity.Error);
    public IEnumerable<ValidationIssue> Warnings =>
        _issues.Where(i => i.Severity == ValidationSeverity.Warning);

    public override string ToString() =>
        _issues.Length == 0
            ? "system definition valid."
            : string.Join("\n", _issues.Select(Format));

    internal static string Format(ValidationIssue i) =>
        $"{(i.Severity == ValidationSeverity.Error ? "ERROR" : "WARNING")} " +
        $"{(i.BodyPath.Length == 0 ? "(file)" : i.BodyPath)} — {i.Message} [{i.Rule}]";
}
```

`"\n"` (not `Environment.NewLine`): report text is deterministic across platforms.

- [ ] **Step 4: Run tests** — the three above PASS; full suite green.
- [ ] **Step 5: Commit** — `feat(sim): ValidationSeverity, ValidationIssue, SystemValidationReport (Phase 11 §4)` (+ trailers).

---

### Task 3: Validator skeleton — DTO exposure, `json-syntax`, structural rules, `StarSystem.Validate`

**Files:**
- Modify: `src/Engine.Sim/StarSystem.cs` (DTO/JsonOptions visibility; add `Validate`)
- Create: `src/Engine.Sim/StarSystemValidator.cs`
- Test: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (extend)

**Interfaces:**
- Consumes: report types (Task 2).
- Produces:
  - `internal static class StarSystemValidator` with `public static SystemValidationReport Validate(string json)`.
  - `public static SystemValidationReport StarSystem.Validate(string json)` → delegates to the validator (XML doc from design record §4).
  - `StarSystem`'s nested `BodyDto`/`OrbitDto`/`RotationDto`/`AtmosphereDto`/`TerrainDto` records and `JsonOptions` change `private` → `internal` (no other edits to them).
  - Test helpers used by Tasks 4–7 (define here, in `SystemValidationTests`):

```csharp
private static SystemValidationReport V(string json) => StarSystem.Validate(json);

/// Asserts exactly one ERROR with this rule id exists (warnings may coexist),
/// and returns it.
private static ValidationIssue SingleError(SystemValidationReport r, string rule)
{
    ValidationIssue[] hits = r.Errors.Where(i => i.Rule == rule).ToArray();
    Assert.Single(hits);
    return hits[0];
}

private static ValidationIssue SingleWarning(SystemValidationReport r, string rule)
{
    ValidationIssue[] hits = r.Warnings.Where(i => i.Rule == rule).ToArray();
    Assert.Single(hits);
    return hits[0];
}

/// Minimal valid root wrapping the given children JSON (root: mu 1e20, radius 5e8).
private static string Sys(string childrenJson) => $$"""
    { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [ {{childrenJson}} ] }
    """;

/// A fully valid child ("P": mu 1e12, radius 1e6, a 1e10, e 0.1 → SOI ≈ 6.31e6 m).
private const string ValidChild = """
    { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
      "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } }
    """;
```

- [ ] **Step 1: Write failing tests** (append to `SystemValidationTests`):

```csharp
[Fact]
public void Validate_JsonSyntaxError_IsOneFileLevelIssue_NeverThrows()
{
    SystemValidationReport r = V("{ \"name\": \"Root\", ");
    ValidationIssue i = Assert.Single(r.Issues);
    Assert.Equal(("json-syntax", "", ValidationSeverity.Error), (i.Rule, i.BodyPath, i.Severity));
}

[Fact]
public void Validate_EmptyDocument_IsJsonSyntax()
{
    Assert.Equal("json-syntax", Assert.Single(V("null").Issues).Rule);
}

[Fact]
public void Validate_CleanMinimalSystem_HasNoIssues()
{
    Assert.Empty(V(Sys(ValidChild)).Issues);
}

[Fact]
public void Validate_RootWithOrbit_ChildWithoutOrbit_MissingAndDuplicateNames()
{
    SystemValidationReport r = V("""
        { "name": "Root", "mu": 1.0e20, "radius": 5.0e8,
          "orbit": { "a": 1, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "NoOrbit", "mu": 1.0e12, "radius": 1.0e6 },
            { "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 2.0e10, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "NoOrbit", "mu": 1.0e12, "radius": 1.0e6,
              "orbit": { "a": 3.0e10, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """);
    Assert.Equal("root-has-orbit", SingleError(r, "root-has-orbit").Rule);
    Assert.Equal("Root/NoOrbit", SingleError(r, "child-missing-orbit").BodyPath);
    Assert.Equal("Root/(unnamed)", SingleError(r, "name-missing").BodyPath);
    Assert.Contains("NoOrbit", SingleError(r, "name-duplicate").Message);
    Assert.Equal(4, r.Issues.Count);   // aggregation: all four, one pass
}
```

- [ ] **Step 2: Run** — FAIL (`StarSystem.Validate` missing).
- [ ] **Step 3: Implement.** (1) In `StarSystem.cs`: change the five nested DTO records and `JsonOptions` from `private` to `internal`; add:

```csharp
/// <summary>Validates a system definition without building it. Never
/// throws on content: even malformed JSON becomes a single
/// "json-syntax" error carrying the parser's line and byte position.
/// <see cref="LoadFromJson"/> runs exactly this pass first and refuses
/// the file when <see cref="SystemValidationReport.HasErrors"/>.</summary>
public static SystemValidationReport Validate(string json) =>
    StarSystemValidator.Validate(json);
```

(2) Create `StarSystemValidator.cs`:

```csharp
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Engine.Sim;

/// <summary>Aggregating validator for system-definition JSON (Phase 11,
/// design record §3–§5). Walks the DTO tree BEFORE any CelestialBody is
/// constructed so every issue in the file is reported in one pass; the
/// constructor checks remain as belt-and-braces for direct construction.
/// Rule ids are API and stable.</summary>
internal static class StarSystemValidator
{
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

        var seen = new HashSet<string>(StringComparer.Ordinal);
        WalkBody(root, parentPath: null, isRoot: true, seen, issues);
        return new SystemValidationReport(issues);
    }

    private static string DisplayName(StarSystem.BodyDto dto) =>
        string.IsNullOrWhiteSpace(dto.Name) ? "(unnamed)" : dto.Name;

    private static void WalkBody(StarSystem.BodyDto dto, string? parentPath,
        bool isRoot, HashSet<string> seen, List<ValidationIssue> issues)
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

        foreach (StarSystem.BodyDto child in dto.Children ?? [])
            WalkBody(child, path, isRoot: false, seen, issues);
    }
}
```

(Root-has-orbit is emitted before the walk so it precedes the root's other issues only when §5's table order says so — it is the only root-specific rule, so emitting it first matches document order.)

- [ ] **Step 4: Run tests** — all PASS; full suite green.
- [ ] **Step 5: Commit** — `feat(sim): StarSystem.Validate skeleton — json-syntax + structural rules, aggregated (Phase 11)` (+ trailers).

---

### Task 4: Scalar rules

**Files:**
- Modify: `src/Engine.Sim/StarSystemValidator.cs`
- Test: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (extend)

**Interfaces:**
- Consumes: Task 3 helpers. Mirrors — read before writing: `CelestialBody` ctor checks (`CelestialBody.cs:30-58,96-105`), `AtmosphereModel.cs:38-43`, `BodyRotation.cs:59-64`, `TerrainModel.cs:38-53`.
- Produces: rules `mu-invalid`, `radius-invalid`, `atmosphere-invalid`, `rotation-invalid`, `terrain-invalid`, `sea-level-invalid`, `physics-altitude-invalid` (clauses 1–2; the SOI clause lands in Task 5).

- [ ] **Step 1: Write failing tests** — one `[Fact]` per rule; each asserts rule id, path, and that the message carries the offending value. All follow this exact shape (repeat for each rule with the JSON noted below):

```csharp
[Fact]
public void Validate_NegativeMu_IsMuInvalid()
{
    ValidationIssue i = SingleError(V(Sys("""
        { "name": "P", "mu": -5.0, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """)), "mu-invalid");
    Assert.Equal("Root/P", i.BodyPath);
    Assert.Contains("-5", i.Message);
}
```

The other JSON payloads (each replacing `ValidChild`'s corresponding fields, all else valid):
- `radius-invalid`: `"radius": 0.0`.
- `mu-invalid` non-finite: `"mu": 1e400` (parses to Infinity — message must say so, mirroring the ctor's hint).
- `atmosphere-invalid`: add `"atmosphere": { "seaLevelDensity": -1.2, "scaleHeight": 8500, "topAltitude": 140000 }`.
- `rotation-invalid` (two facts): `"rotation": { "period": 0, "epochAngle": 0, "epoch": 0 }` → period; `"rotation": { "period": 86400, "epochAngle": 0, "axis": [0, 0, 2], "epoch": 0 }` → non-unit axis, message contains "normalize" and "omit".
- `terrain-invalid`: `"terrain": { "seed": 7, "amplitude": -2000, "featureScale": 0.05, "octaves": 6 }`.
- `sea-level-invalid`: `"seaLevel": -2.0e6` (≤ −radius for radius 1e6).
- `physics-altitude-invalid`: `"physicsAltitude": -100`; and (with `"atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8500, "topAltitude": 140000 }`) `"physicsAltitude": 100000` → below the atmosphere top, message mirrors the ctor's "could never take effect".

- [ ] **Step 2: Run** — new facts FAIL.
- [ ] **Step 3: Implement** in `WalkBody`, after the structural checks, in this rule order (= §5 table order): mu, radius, orbit-rules-placeholder (Task 5), atmosphere, rotation, terrain, sea-level, physics-altitude. Predicates mirror the constructors exactly (same bounds, same strictness):

```csharp
bool muValid = double.IsFinite(dto.Mu) && dto.Mu > 0.0;
if (!muValid)
    issues.Add(new(ValidationSeverity.Error, path, "mu-invalid",
        $"mu {dto.Mu} must be finite and > 0 (JSON '1e400' parses to Infinity)"));
bool radiusValid = double.IsFinite(dto.Radius) && dto.Radius > 0.0;
if (!radiusValid)
    issues.Add(new(ValidationSeverity.Error, path, "radius-invalid",
        $"radius {dto.Radius} m must be finite and > 0"));

double? atmosphereTop = null;
if (dto.Atmosphere is { } atm)
{
    if (!double.IsFinite(atm.SeaLevelDensity) || atm.SeaLevelDensity <= 0.0 ||
        !double.IsFinite(atm.ScaleHeight) || atm.ScaleHeight <= 0.0 ||
        !double.IsFinite(atm.TopAltitude) || atm.TopAltitude <= 0.0)
        issues.Add(new(ValidationSeverity.Error, path, "atmosphere-invalid",
            $"atmosphere (seaLevelDensity {atm.SeaLevelDensity} kg/m³, scaleHeight " +
            $"{atm.ScaleHeight} m, topAltitude {atm.TopAltitude} m) — every field must be finite and > 0"));
    else atmosphereTop = atm.TopAltitude;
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
```

Terrain (mirror `TerrainModel.cs:38-53` including the 2^24 frequency guard and the amplitude-vs-atmosphere cross-check from `CelestialBody.cs:34-37`), sea level (`CelestialBody.cs:38-45`: non-finite, ≤ −radius when radius is valid, ≥ atmosphereTop when present), physics altitude clauses 1–2 (`CelestialBody.cs:46-48,96-101`: non-finite or ≤ 0; `< atmosphereTop` "could never take effect"). Track `muValid`/`radiusValid`/`atmosphereTop` in locals — Task 5's graph rules and suppression need them.

- [ ] **Step 4: Run tests** — PASS; full suite green.
- [ ] **Step 5: Commit** — `feat(sim): scalar validation rules mirroring constructor checks (Phase 11 §5)` (+ trailers).

---

### Task 5: Orbit and graph error rules + cascade suppression

**Files:**
- Modify: `src/Engine.Sim/StarSystemValidator.cs`
- Test: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (extend)

**Interfaces:**
- Consumes: `CelestialBody.LaplaceSoiRadius` (Task 1), `CelestialBody.PhysicsExitMargin` (public const, 1.1), locals from Task 4. Mirror of `OrbitalElements.Validate` (`OrbitalElements.cs:76-100`) — same bounds including the 1e-9 parabolic band.
- Produces: rules `orbit-domain`, `body-orbit-open`, `periapsis-below-surface`, `child-outside-soi`, the SOI clause of `physics-altitude-invalid`; a `ParentContext` carried down the walk:

```csharp
/// Everything a child's graph rules need from its parent. A null field
/// means "not computable — its own rule already fired", and every rule
/// consuming it is suppressed (cascade suppression, design record §5).
private readonly record struct ParentContext(
    double? Mu, double? Radius, double? SoiRadius, double? AtmosphereTop);
```

Root context: `new(mu, radius, double.PositiveInfinity, atmosphereTop)` (fields null when the root's own rule fired). A child's own context for ITS children: SOI = `LaplaceSoiRadius(a, mu, parentMu)` only when its orbit is domain-valid AND closed AND its mu and its parent's mu are valid; else null.

- [ ] **Step 1: Write failing tests:**

```csharp
[Fact]
public void Validate_EllipticWithNegativeA_IsOrbitDomain()
{
    ValidationIssue i = SingleError(V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": -1.0e10, "e": 0.5, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """)), "orbit-domain");
    Assert.Contains("-1", i.Message);
}

[Fact]
public void Validate_ParabolicBand_IsOrbitDomain()   // |e-1| < 1e-9, reused band
{
    SingleError(V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 1.0000000001, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """)), "orbit-domain");
}

[Fact]
public void Validate_HyperbolicBody_IsBodyOrbitOpen_AndNoDerivedSoiVerdict()
{
    SystemValidationReport r = V(Sys("""
        { "name": "Comet", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": -1.0e10, "e": 1.5, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """));
    SingleError(r, "body-orbit-open");
    Assert.DoesNotContain(r.Issues, i => i.Rule == "child-outside-soi");  // suppressed: apo is meaningless
}

[Fact]
public void Validate_PeriapsisAtParentRadius_IsError_Inclusive()
{
    // Root radius 5e8; a 5.5e8, e 0.1 → periapsis 4.95e8 < 5e8.
    ValidationIssue i = SingleError(V(Sys("""
        { "name": "Grazer", "mu": 1.0e12, "radius": 1.0e5,
          "orbit": { "a": 5.5e8, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """)), "periapsis-below-surface");
    Assert.Contains("Root", i.Message);
}

[Fact]
public void Validate_MoonApoapsisBeyondParentSoi_IsChildOutsideSoi()
{
    // P: a 1e10, mu 1e12 under Root mu 1e20 → SOI = 1e10·(1e-8)^0.4 ≈ 6.31e6 m.
    // Moon apo 8.8e6 > SOI → error (plus the soi-exceeds-parent warning, by design).
    SystemValidationReport r = V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "Runaway", "mu": 1.0e6, "radius": 1.0e3,
              "orbit": { "a": 8.0e6, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """));
    ValidationIssue i = SingleError(r, "child-outside-soi");
    Assert.Equal("Root/P/Runaway", i.BodyPath);
    Assert.Contains("sphere of influence", i.Message);
}

[Fact]
public void Validate_BadParentMu_SuppressesSoiRulesInSubtree()
{
    SystemValidationReport r = V(Sys("""
        { "name": "P", "mu": -1.0, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
              "orbit": { "a": 8.0e6, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """));
    SingleError(r, "mu-invalid");
    Assert.DoesNotContain(r.Issues, i => i.Rule is "child-outside-soi" or "soi-exceeds-parent");
}

[Fact]
public void Validate_PhysicsAltitudeReachingSoi_IsError()
{
    // P SOI ≈ 6.31e6 m; exit radius 1e6 + 1e7·1.1 = 1.2e7 ≥ SOI → stuck in physics forever.
    ValidationIssue i = SingleError(V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6, "physicsAltitude": 1.0e7,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """)), "physics-altitude-invalid");
    Assert.Contains("sphere of influence", i.Message);
}
```

- [ ] **Step 2: Run** — FAIL.
- [ ] **Step 3: Implement.** Orbit block (runs where Task 4 left the placeholder), given `ParentContext ctx`:

```csharp
bool orbitDomainValid = false, orbitClosed = false;
double? periapsis = null, apoapsis = null;
if (dto.Orbit is { } o)
{
    // Mirror of OrbitalElements.Validate (same bounds; μ is the parent's and
    // is checked by the parent's own mu-invalid rule).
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
                $"periapsis {periapsis} m is at or below the parent's surface (radius {pr} m)"));
        if (orbitClosed && ctx.SoiRadius is { } psoi && apoapsis > psoi)
            issues.Add(new(ValidationSeverity.Error, path, "child-outside-soi",
                $"apoapsis {apoapsis} m exceeds the parent's SOI {psoi} m; a moon must " +
                "orbit inside its parent's sphere of influence"));
    }
}
```

Own SOI for the recursion and the physics-altitude SOI clause:

```csharp
double? ownSoi = isRoot
    ? double.PositiveInfinity
    : muValid && ctx.Mu is { } parentMu && orbitDomainValid && orbitClosed
        ? CelestialBody.LaplaceSoiRadius(dto.Orbit!.A, dto.Mu, parentMu)
        : null;

if (dto.PhysicsAltitude is { } pa && double.IsFinite(pa) && pa > 0.0 &&
    radiusValid && ownSoi is { } soi &&
    dto.Radius + pa * CelestialBody.PhysicsExitMargin >= soi)
    issues.Add(new(ValidationSeverity.Error, path, "physics-altitude-invalid",
        $"physics altitude {pa} m keeps vessels integrated out to " +
        $"{dto.Radius + pa * CelestialBody.PhysicsExitMargin} m, at or beyond the body's " +
        $"sphere of influence ({soi} m) — nothing could ever return to rails"));

var childCtx = new ParentContext(
    muValid ? dto.Mu : null, radiusValid ? dto.Radius : null, ownSoi, atmosphereTop);
foreach (StarSystem.BodyDto child in dto.Children ?? [])
    WalkBody(child, path, isRoot: false, seen, issues, childCtx);
```

(Adjust `WalkBody`'s signature to carry `ParentContext ctx`; the Task 3 root call passes a context built from the root's own validity.)

- [ ] **Step 4: Run tests** — PASS (the `child-outside-soi` fact will show the co-occurring warning only after Task 6 — `SingleError` ignores warnings, so it passes now and stays green). Full suite green.
- [ ] **Step 5: Commit** — `feat(sim): orbit-domain and graph rules with cascade suppression (Phase 11 §5)` (+ trailers).

---

### Task 6: Warning rules

**Files:**
- Modify: `src/Engine.Sim/StarSystemValidator.cs`
- Test: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (extend)

**Interfaces:**
- Consumes: `periapsis`/`apoapsis`/`ownSoi`/`ctx` from Task 5.
- Produces: `periapsis-in-atmosphere`, `soi-exceeds-parent`, `sibling-soi-overlap`.

- [ ] **Step 1: Write failing tests:**

```csharp
[Fact]
public void Validate_PeriapsisInsideParentAtmosphere_IsWarningOnly()
{
    // P radius 1e6 + top 1e5 = 1.1e6; moon circular at 1.08e6 — above the surface, in the air.
    SystemValidationReport r = V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8000, "topAltitude": 100000 },
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "Skimmer", "mu": 1.0e6, "radius": 1.0e3,
              "orbit": { "a": 1.08e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """));
    Assert.False(r.HasErrors);
    Assert.Equal("Root/P/Skimmer", SingleWarning(r, "periapsis-in-atmosphere").BodyPath);
}

[Fact]
public void Validate_ChildSoiPokingPastParents_IsWarningOnly()
{
    // Moon mu 1e10 under P mu 1e12: ratio^0.4 ≈ 0.158. a 5.5e6 → apo 5.5e6 < P SOI 6.31e6,
    // but apo + moon SOI ≈ 5.5e6 + 8.7e5 = 6.37e6 > 6.31e6.
    SystemValidationReport r = V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "Edge", "mu": 1.0e10, "radius": 1.0e4,
              "orbit": { "a": 5.5e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """));
    Assert.False(r.HasErrors);
    SingleWarning(r, "soi-exceeds-parent");
}

[Fact]
public void Validate_SiblingSoiAnnuliOverlap_WarnsOnLaterSibling()
{
    // Two moons of P at a 3.0e6 / 3.1e6, mu 1e8 → SOI ≈ 7.5e4 each; annuli intersect.
    SystemValidationReport r = V(Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "Inner", "mu": 1.0e8, "radius": 1.0e4,
              "orbit": { "a": 3.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } },
            { "name": "Outer", "mu": 1.0e8, "radius": 1.0e4,
              "orbit": { "a": 3.1e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """));
    Assert.False(r.HasErrors);
    ValidationIssue w = SingleWarning(r, "sibling-soi-overlap");
    Assert.Equal("Root/P/Outer", w.BodyPath);
    Assert.Contains("Inner", w.Message);
}
```

- [ ] **Step 2: Run** — FAIL.
- [ ] **Step 3: Implement.** In the Task 5 orbit block (closed, domain-valid orbits only): `periapsis-in-atmosphere` when `ctx.Radius is { } pr && ctx.AtmosphereTop is { } top && periapsis > pr && periapsis <= pr + top` (the `> pr` guard keeps it from stacking on `periapsis-below-surface`, which already reported the worse fact — message: "periapsis {p} m dips into the parent's atmosphere (surface {pr} m + top {top} m); bodies on rails ignore drag, but this is rarely intended"); `soi-exceeds-parent` when `ownSoi is { } s && ctx.SoiRadius is { } psoi && !double.IsPositiveInfinity(psoi) && apoapsis + s > psoi`. For `sibling-soi-overlap`: after walking all children, for children with computable `ownSoi`, closed valid orbits, pairwise in document order — intervals `[peri − soi, apo + soi]` intersect (`maxStart <= minEnd`) → one warning attached to the later sibling, message naming both and both intervals. Collect each child's `(name, peri, apo, soi)` from the recursive call's return value (change `WalkBody` to return that tuple, null when not computable).

- [ ] **Step 4: Run tests** — PASS; also re-run `Validate_MoonApoapsisBeyondParentSoi_IsChildOutsideSoi` (its co-occurring warning is by design and `SingleError` tolerates it). Full suite green.
- [ ] **Step 5: Commit** — `feat(sim): the three authoring warnings (Phase 11 §5)` (+ trailers).

---

### Task 7: `LoadFromJson` integration + corpus, aggregation, agreement, boundary pins

**Files:**
- Modify: `src/Engine.Sim/StarSystem.cs` (`LoadFromJson`)
- Modify: `tests/Engine.Sim.Tests/Engine.Sim.Tests.csproj` (link the two repo system.json files)
- Modify: `tests/Engine.Sim.Tests/StarSystemTests.cs` (ratified behavior change — update loader-error expectations)
- Test: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (extend)

**Interfaces:**
- Consumes: everything above. Produces the final ratified `LoadFromJson` behavior (decisions 1, 7).

- [ ] **Step 1: Link the corpus.** In `Engine.Sim.Tests.csproj`:

```xml
<ItemGroup>
  <Content Include="../../demos/Demo.Phase2/system.json" Link="testdata/helios-phase2.json" CopyToOutputDirectory="PreserveNewest" />
  <Content Include="../../demos/Demo.Phase9b/system.json" Link="testdata/helios-phase9b.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

- [ ] **Step 2: Write failing tests:**

```csharp
[Theory]
[InlineData("helios-phase2.json")]
[InlineData("helios-phase9b.json")]
public void Validate_ExistingRepoSystems_AreCleanWithZeroWarnings(string file)   // pin (c)
{
    string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", file));
    SystemValidationReport r = StarSystem.Validate(json);
    Assert.Empty(r.Issues);   // decision 11: if this fails, STOP and surface to Noah.
}

[Fact]
public void LoadFromJson_AggregatesAllErrors_InOneException()   // pins (b), (e)
{
    string json = Sys("""
        { "name": "A", "mu": -1.0, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } },
        { "name": "B", "mu": 1.0e12, "radius": 0.0,
          "orbit": { "a": 2.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } },
        { "name": "C", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": -3.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } },
        { "name": "D", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 4.0e10, "e": 1.5, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } },
        { "name": "D", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 5.5e8, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } }
        """);
    var ex = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(json));
    SystemValidationReport r = StarSystem.Validate(json);
    Assert.True(r.Errors.Count() >= 5);
    foreach (ValidationIssue e in r.Errors)                       // pin (e): every line verbatim
        Assert.Contains(SystemValidationReport.Format(e), ex.Message);
}

[Fact]
public void LoadFromJson_WarningsOnly_LoadsAndHierarchyIsIntact()   // pin (d)
{
    string json = Sys("""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "Edge", "mu": 1.0e10, "radius": 1.0e4,
              "orbit": { "a": 5.5e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """);
    StarSystem sys = StarSystem.LoadFromJson(json);
    Assert.Equal(3, sys.Bodies.Count);
    Assert.Same(sys["P"], sys["Edge"].Parent);
}

[Fact]
public void Validator_SoiThreshold_IsBitIdenticalToCelestialBody()   // pin (f)
{
    StarSystem sys = StarSystem.LoadFromJson(Sys(ValidChild));
    double soi = sys["P"].SoiRadius;
    string MoonAt(double a) => Sys($$"""
        { "name": "P", "mu": 1.0e12, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
              "orbit": { "a": {{a.ToString("R", CultureInfo.InvariantCulture)}}, "e": 0, "i": 0,
                         "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """);
    // apo == SoiRadius exactly: strict comparison → no error (the warning fires instead).
    Assert.DoesNotContain(StarSystem.Validate(MoonAt(soi)).Issues,
        i => i.Rule == "child-outside-soi");
    // One ULP above: the error fires. The validator's threshold IS CelestialBody's number.
    SingleError(StarSystem.Validate(MoonAt(Math.BitIncrement(soi))), "child-outside-soi");
}

[Fact]
public void LoadFromJson_ErrorMessage_PointsAtValidateForWarnings()   // decision 7
{
    string json = Sys("""
        { "name": "P", "mu": -1.0, "radius": 1.0e6,
          "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 },
          "children": [
            { "name": "M", "mu": 1.0e6, "radius": 1.0e3,
              "orbit": { "a": 1.08e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                         "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
        """);
    // Wait — bad P mu suppresses SOI rules; use an atmosphere warning instead. See note below.
    var ex = Assert.Throws<InvalidDataException>(() => StarSystem.LoadFromJson(json));
    Assert.DoesNotContain("WARNING", ex.Message);
}
```

Note on the last fact: with P's `mu` invalid, SOI-dependent warnings are suppressed, so craft the warning via atmosphere instead — give P a valid atmosphere plus the bad `mu`, and moon "M" at `a` 1.08e6 (periapsis-in-atmosphere does not depend on P's mu, only on radius + top). Assert `ex.Message` contains `"1 warning"` and `"StarSystem.Validate"`, and no `WARNING` line.

- [ ] **Step 3: Run** — new facts FAIL (LoadFromJson does not aggregate yet).
- [ ] **Step 4: Implement.** At the top of `LoadFromJson`:

```csharp
SystemValidationReport report = StarSystemValidator.Validate(json);
if (report.HasErrors)
{
    int warnings = report.Warnings.Count();
    string message = string.Join("\n", report.Errors.Select(SystemValidationReport.Format));
    if (warnings > 0)
        message += $"\n…and {warnings} warning(s); call StarSystem.Validate for the full report.";
    throw new InvalidDataException(message);
}
```

Existing deserialize + `Build` below it stays untouched (belt-and-braces).

- [ ] **Step 5: Update the pre-existing loader tests** in `StarSystemTests.cs` — the ratified behavior change. Read each of `Load_RejectsRootWithOrbit`, `Load_RejectsChildWithoutOrbit`, `Load_RejectsDuplicateNames`, `Load_RejectsNonFiniteMuAndRadius`: all still expect an exception from `LoadFromJson`, but non-finite mu/radius now surfaces as `InvalidDataException` (was the constructor's `ArgumentOutOfRangeException`) and messages are the aggregated format. Update expected exception types/message assertions to match; keep the test names and intent. `Load_IgnoresUnknownProperties_DemoSideVisualFields` must pass UNCHANGED — if it does not, stop: the validator wrongly rejects unknown fields.
- [ ] **Step 6: Run the full suite** — everything green. If either corpus file shows ANY issue in `Validate_ExistingRepoSystems_AreCleanWithZeroWarnings`: STOP, do not tune the rule or edit the file — surface the finding to Noah (ratified decision 11).
- [ ] **Step 7: Commit** — `feat(sim): LoadFromJson validates first — aggregated, actionable errors (Phase 11, ratified decision 1)` (+ trailers).

---

### Task 8: `SystemDisplay` in Demo.Common; Phase 2 switches to it

**Files:**
- Create: `demos/Demo.Common/SystemDisplay.cs`
- Delete: `demos/Demo.Phase2/SystemVisuals.cs` (read it first; its `LoadTexturePaths` caller is `Phase2App.cs:89-93`)
- Modify: `demos/Demo.Phase2/Phase2App.cs`, `demos/Demo.Phase2/Demo.Phase2.csproj`
- Modify: `tests/Engine.Sim.Tests/Engine.Sim.Tests.csproj` (file-link the new source)
- Test: create `tests/Engine.Sim.Tests/SystemDisplayTests.cs`

**Interfaces:**
- Produces (namespace `Demo.Common`, both `internal` — they compile into each consuming project):
  - `sealed record BodyDisplay(string? TexturePath, Vector3? Tint)` (`System.Numerics.Vector3`; fine outside `src/Engine.Sim`)
  - `static class SystemDisplay` with `public static IReadOnlyDictionary<string, BodyDisplay> Load(string jsonPath)`

- [ ] **Step 1: Link into the test project** (`Engine.Sim.Tests.csproj`):

```xml
<Compile Include="../../demos/Demo.Common/SystemDisplay.cs" Link="DemoCommon/SystemDisplay.cs" />
```

- [ ] **Step 2: Write failing tests** (`SystemDisplayTests.cs` — write JSON to a temp file per test, delete in `finally`):

```csharp
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Demo.Common;
using Xunit;

public sealed class SystemDisplayTests
{
    private static IReadOnlyDictionary<string, BodyDisplay> Load(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".json");
        try { File.WriteAllText(path, json); return SystemDisplay.Load(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_ReadsTintAndTexture_AbsentFieldsAreNull()   // pin (g)
    {
        var d = Load("""
            { "name": "Root", "mu": 1e20, "radius": 5e8, "tint": [0.8, 0.7, 0.6],
              "children": [ { "name": "P", "mu": 1e12, "radius": 1e6,
                "texture": "textures/p.png",
                "orbit": { "a": 1e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] }
            """);
        Assert.Equal(new Vector3(0.8f, 0.7f, 0.6f), d["Root"].Tint);
        Assert.Null(d["Root"].TexturePath);
        Assert.Equal("textures/p.png", d["P"].TexturePath);
        Assert.Null(d["P"].Tint);
        Assert.False(d.ContainsKey("Nobody"));
    }

    [Fact]
    public void Load_SimInvalidFile_StillYieldsDisplayData()   // pin (g): report panel owns errors
    {
        var d = Load("""
            { "name": "Root", "mu": -5, "radius": 5e8, "tint": [0.1, 0.2, 0.3] }
            """);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), d["Root"].Tint);
    }

    [Fact]
    public void Load_SyntaxBrokenOrMissingFile_YieldsEmpty()
    {
        Assert.Empty(Load("{ \"name\": "));
        Assert.Empty(SystemDisplay.Load(Path.Combine(Path.GetTempPath(), "no-such-file.json")));
    }
}
```

- [ ] **Step 3: Run** — FAIL. **Step 4: Implement** `demos/Demo.Common/SystemDisplay.cs`:

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;

namespace Demo.Common;

/// <summary>Per-body display fields from a system definition (Phase 11
/// design record §7). The sim loader ignores these by design; this is the
/// demo-side reader. Tolerant: syntax-broken or missing files yield an
/// empty map, sim-side-invalid files yield whatever is syntactically
/// present — the validation report panel owns error display.</summary>
internal sealed record BodyDisplay(string? TexturePath, Vector3? Tint);

internal static class SystemDisplay
{
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IReadOnlyDictionary<string, BodyDisplay> Load(string jsonPath)
    {
        var result = new Dictionary<string, BodyDisplay>(StringComparer.Ordinal);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(jsonPath), Options);
            Walk(doc.RootElement, result);
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return result;
    }

    private static void Walk(JsonElement body, Dictionary<string, BodyDisplay> result)
    {
        if (body.ValueKind != JsonValueKind.Object) return;
        string? name = body.TryGetProperty("name", out JsonElement n) &&
            n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        if (name is { Length: > 0 })
        {
            string? texture = body.TryGetProperty("texture", out JsonElement t) &&
                t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            Vector3? tint = body.TryGetProperty("tint", out JsonElement c) &&
                c.ValueKind == JsonValueKind.Array && c.GetArrayLength() == 3
                ? new Vector3((float)c[0].GetDouble(), (float)c[1].GetDouble(),
                              (float)c[2].GetDouble())
                : null;
            if (texture is not null || tint is not null)
                result[name] = new BodyDisplay(texture, tint);   // duplicate names: last wins
        }
        if (body.TryGetProperty("children", out JsonElement kids) &&
            kids.ValueKind == JsonValueKind.Array)
            foreach (JsonElement kid in kids.EnumerateArray()) Walk(kid, result);
    }
}
```

(Property lookups are case-sensitive lowercase, matching every file in the repo; the sim loader is the tolerant one.)

- [ ] **Step 5: Run tests** — PASS.
- [ ] **Step 6: Switch Phase 2.** In `Demo.Phase2.csproj` add `<Compile Include="../Demo.Common/SystemDisplay.cs" Link="SystemDisplay.cs" />`; in `Phase2App.cs:89-93` replace the `SystemVisuals.LoadTexturePaths` loop with:

```csharp
foreach ((string name, BodyDisplay display) in Demo.Common.SystemDisplay.Load(
             Path.Combine(AppContext.BaseDirectory, "system.json")))
{
    if (display.TexturePath is { } texturePath)
    {
        string fullPath = Path.Combine(AppContext.BaseDirectory, texturePath);
        if (File.Exists(fullPath))
            _bodyTextures[name] = _renderer.CreateTexture(TextureLoader.Load(fullPath));
    }
}
```

First READ `SystemVisuals.cs` and `Phase2App.cs:84-93` to confirm how the existing code resolves relative texture paths (keep resolution behavior identical), then delete `SystemVisuals.cs`.

- [ ] **Step 7: Verify.** `dotnet build demos/Demo.Phase2` clean; `dotnet test` all green.
- [ ] **Step 8: Commit** — `feat(demo): shared SystemDisplay parser in Demo.Common; Phase2 consumes it (Phase 11 §7)` (+ trailers).

---

### Task 9: `FlightOrbitContext`

**Files:**
- Create: `demos/Demo.Common/FlightOrbitContext.cs`
- Modify: `tests/Engine.Sim.Tests/Engine.Sim.Tests.csproj` (link it)
- Test: create `tests/Engine.Sim.Tests/FlightOrbitContextTests.cs`

**Interfaces:**
- Consumes: `CelestialBody.Orbit` (nullable), `CelestialBody.Children` (`CelestialBody.cs:207`).
- Produces: `internal static class FlightOrbitContext` (namespace `Demo.Common`) with `public static IReadOnlyList<CelestialBody> BodiesInContext(CelestialBody parent)`.

- [ ] **Step 1: Link** into `Engine.Sim.Tests.csproj` (same pattern as Task 8). **Write failing tests:**

```csharp
using Demo.Common;
using Engine.Sim;
using Xunit;

public sealed class FlightOrbitContextTests
{
    private static readonly StarSystem Sys = StarSystem.LoadFromJson("""
        { "name": "Star", "mu": 1.0e20, "radius": 5.0e8, "children": [
          { "name": "Planet", "mu": 1.0e12, "radius": 1.0e6,
            "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                       "meanAnomalyAtEpoch": 0, "epoch": 0 },
            "children": [
              { "name": "MoonA", "mu": 1.0e6, "radius": 1.0e3,
                "orbit": { "a": 3.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } },
              { "name": "MoonB", "mu": 1.0e6, "radius": 1.0e3,
                "orbit": { "a": 5.0e6, "e": 0, "i": 0, "raan": 0, "argPe": 0,
                           "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } ] }
        """);

    [Fact]
    public void InMoonSoi_ContextIsMoonItself()   // a leaf moon: its own orbit, no children
        => Assert.Equal([Sys["MoonA"]], FlightOrbitContext.BodiesInContext(Sys["MoonA"]));

    [Fact]
    public void InPlanetSoi_ContextIsPlanetPlusItsMoons_DocumentOrder()
        => Assert.Equal([Sys["Planet"], Sys["MoonA"], Sys["MoonB"]],
               FlightOrbitContext.BodiesInContext(Sys["Planet"]));

    [Fact]
    public void AtRoot_ContextIsChildrenOnly_RootHasNoOrbit()
        => Assert.Equal([Sys["Planet"]], FlightOrbitContext.BodiesInContext(Sys["Star"]));
}
```

- [ ] **Step 2: Run** — FAIL. **Step 3: Implement:**

```csharp
using System.Collections.Generic;
using Engine.Sim;

namespace Demo.Common;

/// <summary>Which orbits a flight scene shows: the local-context rule
/// (Phase 11, design record §6, ratified decision 2) — the vessel's
/// current SOI parent when it has an orbit, then that parent's children,
/// document order. The vessel's own conic stays with the caller, which
/// already derives it. Re-call whenever vessel.Parent changes.</summary>
internal static class FlightOrbitContext
{
    public static IReadOnlyList<CelestialBody> BodiesInContext(CelestialBody parent)
    {
        var bodies = new List<CelestialBody>(1 + parent.Children.Count);
        if (parent.Orbit is not null) bodies.Add(parent);
        bodies.AddRange(parent.Children);
        return bodies;
    }
}
```

- [ ] **Step 4: Run tests** — PASS; full suite green.
- [ ] **Step 5: Commit** — `feat(demo): FlightOrbitContext — the local-context visibility rule (Phase 11 §6)` (+ trailers).

---

### Task 10: Demo.Phase11 — the authoring sandbox

**Files:**
- Create: `demos/Demo.Phase11/Demo.Phase11.csproj`, `Program.cs`, `Phase11App.cs`, `system.json`, `system-broken.json`
- Modify: the solution file (`dotnet sln add demos/Demo.Phase11`)

**Interfaces:**
- Consumes: `StarSystem.Validate`/`LoadFromJsonFile`, `SystemValidationReport`, `SystemDisplay.Load`, `FlightOrbitContext.BodiesInContext`, plus the same engine surface Demo.Phase4 uses.
- Crib from (read these first): `demos/Demo.Phase4/Phase4App.cs` — scene setup, fly camera, warp keys, `DrawVesselOrbit` (`:477-515`), `DrawBodies` (`:536-545`), `LabelBodies` (`:620-626`); `demos/Demo.Phase3/Phase3App.cs:99-177` for body-orbit polylines; `Demo.Phase10.csproj` for the csproj shape.

- [ ] **Step 1: Project scaffolding.** Copy `Demo.Phase10.csproj` → `Demo.Phase11.csproj`; adjust to link `../Demo.Common/SystemDisplay.cs` and `../Demo.Common/FlightOrbitContext.cs`, and include both JSON files:

```xml
<ItemGroup>
  <Content Include="system.json" CopyToOutputDirectory="PreserveNewest" />
  <Content Include="system-broken.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Run `dotnet sln add demos/Demo.Phase11`.

- [ ] **Step 2: `system.json`** — copy `demos/Demo.Phase2/system.json` (NOT Content-linked — ratified decision 12: editability is the point), then add a `"tint": [r, g, b]` to every body (pick colors approximating Phase3's `BodyLineColor` values at `Phase3App.cs:225-234` so the system looks familiar), and add the demo vessel's home moon check: the file must keep a moon (Luna) whose parent (Terra) has other children — the context set is visibly non-trivial.

- [ ] **Step 3: `system-broken.json`** — every content error rule at least once, plus one warning. Use this content verbatim (each body isolates one rule; Kaos-prefixed names avoid accidental collisions when Noah edits):

```jsonc
// Deliberately broken (Phase 11 UAT): every content error rule fires at
// least once, plus one warning. json-syntax is the one rule a parseable
// file cannot carry — delete any brace and press R to see it.
{ "name": "Kaos", "mu": 1.0e20, "radius": 5.0e8,
  "orbit": { "a": 1.0, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
             "meanAnomalyAtEpoch": 0, "epoch": 0 },
  "children": [
    { "name": "NoOrbit", "mu": 1.0e12, "radius": 1.0e6 },
    { "mu": 1.0e12, "radius": 1.0e6,
      "orbit": { "a": 1.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Twin", "mu": 1.0e12, "radius": 1.0e6,
      "orbit": { "a": 2.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Twin", "mu": 1.0e12, "radius": 1.0e6,
      "orbit": { "a": 3.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Badmu", "mu": -5.0, "radius": 1.0e6,
      "orbit": { "a": 4.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Flatland", "mu": 1.0e12, "radius": 0.0,
      "orbit": { "a": 5.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Backward", "mu": 1.0e12, "radius": 1.0e6,
      "orbit": { "a": -6.0e10, "e": 0.5, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Comet", "mu": 1.0e12, "radius": 1.0e6,
      "orbit": { "a": -7.0e10, "e": 1.5, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Grazer", "mu": 1.0e12, "radius": 1.0e5,
      "orbit": { "a": 5.5e8, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 } },
    { "name": "Wreck", "mu": 4.0e14, "radius": 6.0e6,
      "orbit": { "a": 1.5e11, "e": 0.02, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 },
      "atmosphere": { "seaLevelDensity": -1.2, "scaleHeight": 8500, "topAltitude": 140000 },
      "rotation": { "period": 0, "epochAngle": 0, "axis": [0, 0, 2], "epoch": 0 },
      "terrain": { "seed": 7, "amplitude": -2000, "featureScale": 0.05, "octaves": 6 },
      "seaLevel": -7.0e6,
      "physicsAltitude": -100,
      "children": [
        { "name": "Runaway", "mu": 5.0e12, "radius": 2.0e5,
          "orbit": { "a": 6.0e9, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] },
    { "name": "Storm", "mu": 4.0e14, "radius": 6.0e6,
      "orbit": { "a": 2.5e11, "e": 0.02, "i": 0, "raan": 0, "argPe": 0,
                 "meanAnomalyAtEpoch": 0, "epoch": 0 },
      "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 8500, "topAltitude": 140000 },
      "children": [
        { "name": "Skimmer", "mu": 1.0e8, "radius": 5.0e4,
          "orbit": { "a": 6.08e6, "e": 0.0, "i": 0, "raan": 0, "argPe": 0,
                     "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] } ] }
```

Coverage check embedded here: root-has-orbit (Kaos), child-missing-orbit (NoOrbit), name-missing, name-duplicate (Twin), mu-invalid (Badmu), radius-invalid (Flatland), orbit-domain (Backward), body-orbit-open (Comet), periapsis-below-surface (Grazer, peri 4.95e8 < 5e8), atmosphere-invalid + rotation-invalid + terrain-invalid + sea-level-invalid + physics-altitude-invalid (Wreck — its mu/radius/orbit stay VALID so Runaway still gets its SOI verdict), child-outside-soi (Runaway: Wreck SOI ≈ 1.04e9 m < apo 6e9), periapsis-in-atmosphere warning (Skimmer: r 6.08e6 within Storm's 6e6+1.4e5, above the surface).

- [ ] **Step 4: `Phase11App.cs`.** Structure (crib rendering/camera/warp boilerplate from Phase4App; keep this file focused on the authoring loop):
  - **State:** current file name (`system.json` ⟷ `system-broken.json`), `SystemValidationReport _report`, the loaded scene (`StarSystem`, controller, vessel, display map, context list) — nullable; kept when a reload fails validation.
  - **`Reload()`:** read file text → `_report = StarSystem.Validate(text)`; if `!_report.HasErrors` → rebuild scene: `StarSystem.LoadFromJsonFile`, `SystemDisplay.Load` (same path), place vessel "Wayfarer" on rails around the home body — deterministic fallback rule: *first body whose parent is not the root; else first child of the root; else no vessel* — on an ellipse with apoapsis ≈ 1.2× the home body's `SoiRadius` (exits the SOI under warp, so the context re-derivation is watchable); else keep the previous scene, the red report tells the author what to fix.
  - **Keys:** `R` = `Reload()`; `B` = toggle file + `Reload()`; warp keys and fly camera as Phase4.
  - **Per-frame:** step controller; if `vessel.Parent` changed since last frame → recompute `_contextBodies = FlightOrbitContext.BodiesInContext(vessel.Parent)`; draw bodies as spheres tinted by `BodyDisplay.Tint` (fall back to Phase4's gray), labels from `body.Name`; draw the vessel conic + one polyline per context body (`OrbitSampler` exactly as `Phase4App.DrawVesselOrbit` / `Phase3App:99-177` do, orbit line color = the body's tint), master ImGui checkbox "Orbit context" gates the overlay.
  - **ImGui report panel** ("System — <filename>"): one line per issue — `SystemValidationReport.Format(issue)` text, red for errors, yellow for warnings; green `system definition valid (N bodies).` when clean; a hint line "R: reload · B: toggle broken file".
- [ ] **Step 5: `Program.cs`** — copy Demo.Phase10's `Program.cs`, swap the app type.
- [ ] **Step 6: Verify.** `dotnet build demos/Demo.Phase11` clean. `dotnet run --project demos/Demo.Phase11` — window opens on the valid system: tinted bodies, labels, vessel orbit + context lines; `B` → red error list (count the rules: 15 content-rule lines + 1 warning), previous scene still rendering; `B` back, `R` after touching nothing → still clean. Full `dotnet test` green.
- [ ] **Step 7: Commit** — `feat(demo): Demo.Phase11 — authoring sandbox with live validation report (Phase 11 §8)` (+ trailers).

---

### Task 11: Docs — PRECISION.md §41, ARCHITECTURE-NOTES

**Files:**
- Modify: `PRECISION.md` (append §41), `ARCHITECTURE-NOTES.md` (append Phase 11 entry)

- [ ] **Step 1: PRECISION.md §41** — "Phase 11: validation strictness." Record, with the design-record §5/§10 rationale: exact double comparisons with no epsilon slop (rules mirror constructor bounds exactly — same numbers, same strictness, so validate-clean ⟹ construct-clean); `periapsis-below-surface` inclusive (≤) vs `child-outside-soi` strict (>) and the knife-edge argument (apoapsis exactly at the SOI boundary downgrades to the `soi-exceeds-parent` warning, never an error/legal coin-flip); the reused 1e-9 parabolic band (§11); the deliberately conservative radial `sibling-soi-overlap` predicate (annuli, ignores phasing/inclination — right bias for a lint); the `Math.BitIncrement` boundary pin proving the validator's SOI threshold is bit-identical to `CelestialBody.SoiRadius` via the shared `LaplaceSoiRadius` static.
- [ ] **Step 2: ARCHITECTURE-NOTES.md** — 5–15 lines: validation lives in `StarSystemValidator` over the internal DTO tree before construction (constructors stay belt-and-braces); rule ids are stable API; `LoadFromJson` now refuses error-laden files with the aggregated report text (ratified behavior change); display fields and orbit context are Demo.Common file-linked sources, deliberately outside the engine; the two things to understand: cascade suppression (one mistake, one line) and the single-SOI-implementation guarantee.
- [ ] **Step 3: Full `dotnet test`** — final count recorded for the queue entry (expect ≈ 30–35 new Sim tests over the 508 baseline).
- [ ] **Step 4: Commit** — `docs(phase11): PRECISION §41, architecture notes` (+ trailers).

---

## Self-Review (performed at plan-writing time)

- **Spec coverage:** §3 pipeline → Tasks 3–7; §4 API → Tasks 2–3, 7; §5 all 16 error rules → Tasks 3 (5: json-syntax, name-missing, name-duplicate, root-has-orbit, child-missing-orbit), 4 (7: mu, radius, atmosphere, rotation, terrain, sea-level, physics-altitude cl. 1–2), 5 (4: orbit-domain, body-orbit-open, periapsis-below-surface, child-outside-soi + physics-altitude cl. 3); 3 warnings → Task 6; §6 → Task 9; §7 → Task 8; §8 → Task 10; §10 pins (a)→Tasks 3–6, (b)/(c)/(d)/(e)/(f)→Task 7, (g)→Task 8, (h)→every task's full-suite step; §12 docs → Task 11. Adversarial review/evidence/queue = post-plan rhythm (header note).
- **Known deviation** (broken file cannot carry `json-syntax`) is declared in the header and goes in the queue entry.
- **Type consistency:** `SingleError`/`SingleWarning`/`V`/`Sys`/`ValidChild` defined Task 3, used Tasks 4–7; `ParentContext` defined Task 5; `SystemValidationReport.Format` internal static defined Task 2, used Tasks 7 and 10; `LaplaceSoiRadius` Task 1 → Task 5; `BodyDisplay`/`SystemDisplay` Task 8 → Task 10; `FlightOrbitContext` Task 9 → Task 10.
