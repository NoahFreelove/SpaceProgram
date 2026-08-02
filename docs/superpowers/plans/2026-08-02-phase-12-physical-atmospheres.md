# Phase 12 — Physical Atmospheres Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Authors write `surfacePressure`, `temperature`, and a `species` list; the loader derives the Phase 7 exponential profile (ρ₀, H) via the ideal gas law behind an unchanged `AtmosphereModel`, with four new validation rules and a preset molar-mass table.

**Architecture:** One internal pure static (`AtmosphereDerivation`, the `LaplaceSoiRadius` pattern) does the physics at load; the validator and loader share it and the DTO form-detection helpers. The only public API addition is `AtmosphereSpecies` + a nullable `CelestialBody.AtmosphereSpecies` (ratified decision 9). Everything downstream of `AtmosphereModel` — drag, heating, mode controller, saves — never learns which form authored it.

**Tech Stack:** C# 13 / net10.0, System.Text.Json, xUnit, stdlib-only Python in `tools/`. No new packages.

**Authority:** `docs/PROPOSAL-PHASE-12-PHYSICAL-ATMOSPHERES.md` (ratified in full, Noah, 2026-08-02). §-references point there. CLAUDE.md overrides everything.

## Global Constraints

- Baseline **588 green** (Core 82, Sim 308+2 skipped, Rendering 118, Platform 80) — stays green after every task. Run tests per-project (`tests/Engine.Core.Tests` etc.); the solution file is `SpaceProgram.slnx`.
- `src/Engine.Sim` must not contain the token `float`. No new NuGet dependencies. No `InternalsVisibleTo` (architect ruling; tests reach internals only via reflection, pattern established in `SystemValidationTests`).
- Public API additions are EXACTLY: `AtmosphereSpecies` record + `CelestialBody.AtmosphereSpecies` property (ratified decision 9). `AtmosphereModel` untouched. `CelestialBody`'s ctor is `internal` — its new trailing parameter is not API surface.
- New rule ids are stable API: `atmosphere-form-conflict`, `species-invalid`, `species-sum`, `atmosphere-physical-invalid`. Messages carry offending values, the constraint, and read like the Phase 11 rules.
- R_gas = `8.314462618` J/(mol·K) exactly (CODATA 2018, exact by the 2019 SI); no other constants enter. Fraction-sum band: reject iff |Σf − 1| > 1e-9; never renormalize (ratified decision 4).
- Preset table = exactly the eleven §6 gases with the §6 kg/mol values; author-supplied `molarMass` always wins; exact-name case-sensitive match (ratified decisions 2, 8).
- Save schema stays v6; species are NOT serialized into saves (ratified decision 11) — after save→load, `AtmosphereSpecies` is null by design; pin it, don't "fix" it.
- Bugs become tests first; every fix and every new rule branch is mutation-verified: apply mutant → targeted suite red → restore with the exact INVERSE EDIT (never `git checkout`) → confirm byte-identical.
- Commits: conventional messages + the two standard trailers (`Co-Authored-By: Claude Fable 5 <noreply@anthropic.com>` and `Claude-Session: https://claude.ai/code/session_01SBFCgzM42HZid4rK6arJLc`).
- After this plan: whole-branch review, ONE adversarial review (ratified shape), measured evidence artifact, REVIEW-QUEUE entry, Noah's UAT — outside this plan.

---

### Task 1: Reference generator in `tools/`

**Files:**
- Create: `tools/gen_atmosphere_reference.py`
- (No repo tests yet — its output feeds Tasks 2–3's embedded constants.)

**Interfaces:**
- Produces: printed `repr()` doubles for meanM, g, H, ρ₀ for the four §8(a) cases, and the preset-table sanity block. Tasks 2–3 embed these values with the provenance comment `// tools/gen_atmosphere_reference.py (stdlib Python 3, R=8.314462618)`.

- [ ] **Step 1: Write the generator** (stdlib only — this machine has no SciPy):

```python
#!/usr/bin/env python3
"""Phase 12 reference values: exponential-profile derivation via the ideal
gas law. stdlib only. R_gas = 8.314462618 J/(mol K) (CODATA 2018, exact).
Operation order MUST match Engine.Sim.AtmosphereDerivation exactly:
meanM = sum(f*M sequentially, document order) / sum(f sequentially);
g = mu / (R*R); H = RGAS*T / (meanM*g); rho0 = P0*meanM / (RGAS*T)."""
RGAS = 8.314462618

PRESETS = {  # kg/mol, IUPAC 2021 standard atomic weights (design record §6)
    "H2": 0.002016, "He": 0.004003, "CH4": 0.016043, "NH3": 0.017031,
    "H2O": 0.018015, "Ne": 0.020180, "N2": 0.028014, "O2": 0.031998,
    "Ar": 0.039948, "CO2": 0.044009, "SO2": 0.064066,
}

CASES = [
    ("earth-like", 101325.0, 288.0, 3.986004418e14, 6.371e6,
     [("N2", 0.78, PRESETS["N2"]), ("O2", 0.21, PRESETS["O2"]), ("Ar", 0.01, PRESETS["Ar"])]),
    ("venus-like", 9.2e6, 737.0, 3.24859e14, 6.0518e6,
     [("CO2", 0.965, PRESETS["CO2"]), ("N2", 0.035, PRESETS["N2"])]),
    ("gas-giant", 1.0e5, 165.0, 1.26686534e17, 6.9911e7,
     [("H2", 0.9, PRESETS["H2"]), ("He", 0.1, PRESETS["He"])]),
    ("trace-n2", 0.3, 210.0, 8.71e11, 1.1883e6,
     [("N2", 1.0, PRESETS["N2"])]),
]

for name, p0, t, mu, radius, species in CASES:
    fm = 0.0
    fs = 0.0
    for _, f, m in species:      # sequential, document order — mirror in C#
        fm += f * m
        fs += f
    mean_m = fm / fs
    g = mu / (radius * radius)
    h = RGAS * t / (mean_m * g)
    rho0 = p0 * mean_m / (RGAS * t)
    print(f"{name}: meanM={mean_m!r} g={g!r} H={h!r} rho0={rho0!r}")
```

- [ ] **Step 2: Run it** — `python3 tools/gen_atmosphere_reference.py` — and paste the four output lines into a comment block at the bottom of the file (house convention: generator carries its own captured output).
- [ ] **Step 3: Sanity-check by hand:** earth-like meanM must be 0.02896998 (0.78·0.028014 + 0.21·0.031998 + 0.01·0.039948, sum of fractions 1.0), and rho0 must land within 1e-3 relative of 1.225 (§8(b)). If not, stop and find the arithmetic error before committing.
- [ ] **Step 4: Commit** — `chore(tools): stdlib reference generator for physical-atmosphere derivation (Phase 12 §8a)` (+ trailers).

---

### Task 2: `AtmosphereDerivation` + `AtmosphereSpecies` + reference-pinned unit tests

**Files:**
- Create: `src/Engine.Sim/AtmosphereSpecies.cs`
- Create: `src/Engine.Sim/AtmosphereDerivation.cs`
- Test: create `tests/Engine.Sim.Tests/AtmosphereDerivationTests.cs`

**Interfaces:**
- Produces (Task 3 and 4 consume these exact names):
  - `public readonly record struct AtmosphereSpecies(string Name, double MolarFraction, double MolarMassKgPerMol)` — XML docs from design record §4.
  - `internal static class AtmosphereDerivation` with:
    - `public const double GasConstant = 8.314462618;` (J/(mol·K), doc comment: CODATA 2018, exact by the 2019 SI)
    - `public static readonly IReadOnlyDictionary<string, double> PresetMolarMasses` — the eleven §6 entries, `StringComparer.Ordinal`.
    - `public static double MeanMolarMass(IReadOnlyList<AtmosphereSpecies> species)` — sequential Σ(fᵢ·Mᵢ) and Σfᵢ in list order, returns the quotient (matches the generator's op order exactly).
    - `public static (double SeaLevelDensity, double ScaleHeight) DeriveExponentialProfile(double surfacePressure, double temperature, double meanMolarMass, double gravitationalParameter, double radius)` — `g = mu/(radius*radius); H = GasConstant*temperature/(meanMolarMass*g); rho0 = surfacePressure*meanMolarMass/(GasConstant*temperature);` — exactly these expressions, this order. XML doc from design record §4 verbatim (isothermal statement included).

- [ ] **Step 1: Write failing tests.** Internal class ⇒ reflection helper (house pattern; no InternalsVisibleTo). In `AtmosphereDerivationTests.cs`:

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public sealed class AtmosphereDerivationTests
{
    private static readonly Type Derivation =
        typeof(StarSystem).Assembly.GetType("Engine.Sim.AtmosphereDerivation")!;

    private static double MeanMolarMass(params AtmosphereSpecies[] species) =>
        (double)Derivation.GetMethod("MeanMolarMass")!.Invoke(null, [species.ToList()])!;

    private static (double Rho0, double H) Derive(
        double p0, double t, double meanM, double mu, double radius)
    {
        object tuple = Derivation.GetMethod("DeriveExponentialProfile")!
            .Invoke(null, [p0, t, meanM, mu, radius])!;
        return ((double, double))tuple;
    }

    private static AtmosphereSpecies S(string name, double f, double m) => new(name, f, m);

    // Expected values: tools/gen_atmosphere_reference.py (stdlib Python 3,
    // R=8.314462618). Paste the generator's actual repr() output here —
    // the four cases below show the shape; use the REAL printed doubles.
    [Fact]
    public void Derivation_MatchesOfflineReference_EarthLike()
    {
        double meanM = MeanMolarMass(
            S("N2", 0.78, 0.028014), S("O2", 0.21, 0.031998), S("Ar", 0.01, 0.039948));
        Assert.Equal(0.02896998, meanM);          // exact: 3-term double sum
        (double rho0, double h) = Derive(101325.0, 288.0, meanM, 3.986004418e14, 6.371e6);
        Assert.Equal(REF_EARTH_RHO0, rho0);       // generator repr(), bit-exact
        Assert.Equal(REF_EARTH_H, h);
        Assert.True(Math.Abs(rho0 - 1.225) / 1.225 <= 1e-3);   // §8(b) sanity
    }
    // ...three more facts: venus-like, gas-giant, trace-n2, same shape,
    // each asserting the generator's exact meanM/rho0/H doubles.

    [Fact]
    public void PresetTable_HasExactlyTheElevenRatifiedGases()
    {
        var presets = (IReadOnlyDictionary<string, double>)
            Derivation.GetField("PresetMolarMasses")!.GetValue(null)!;
        Assert.Equal(11, presets.Count);
        Assert.Equal(0.028014, presets["N2"]);
        Assert.Equal(0.002016, presets["H2"]);
        Assert.Equal(0.064066, presets["SO2"]);
        Assert.False(presets.ContainsKey("n2"));  // exact-name, case-sensitive
    }
}
```

Replace `REF_*` with the generator's printed values (Task 1 committed them in the file's footer). **Bit-exact equality is the target** — same IEEE-754 ops in the same order. If any case differs at implementation: STOP, diff the op order against the generator; only if it is genuinely a correctly-rounded-order artifact, relax that assertion to ≤ 2 ULP via `Math.BitIncrement` bounds and record the decision for PRECISION §42 (Task 6) and the round report.

- [ ] **Step 2: Run** — `dotnet test tests/Engine.Sim.Tests --filter AtmosphereDerivationTests` — FAIL (type missing).
- [ ] **Step 3: Implement** the two files per the Interfaces block above (XML docs from design record §4; preset dictionary literal with the §6 values and a provenance comment naming IUPAC 2021 + the generator).
- [ ] **Step 4: Run tests** — targeted PASS, then all four projects green (Sim 308+2 → 308+new+2).
- [ ] **Step 5: Commit** — `feat(sim): AtmosphereSpecies + AtmosphereDerivation — ideal-gas profile, preset table (Phase 12 §4/§6)` (+ trailers).

---

### Task 3: Loader — physical form parsed, derived, exposed

**Files:**
- Modify: `src/Engine.Sim/StarSystem.cs` (AtmosphereDto + Build path)
- Modify: `src/Engine.Sim/CelestialBody.cs` (trailing internal-ctor param + public property)
- Test: `tests/Engine.Sim.Tests/AtmosphereDerivationTests.cs` (extend) and `tests/Engine.Sim.Tests/SaveGameTests.cs`-adjacent (one new fact; put it in `AtmosphereDerivationTests` if SaveGame tests are structured awkwardly — read them first)

**Interfaces:**
- Consumes: Task 2's `AtmosphereDerivation` members exactly as named.
- Produces:
  - `StarSystem.AtmosphereDto` gains `double? SurfacePressure, double? Temperature, SpeciesDto[]? Species` where `internal sealed record SpeciesDto(string? Name, double MolarFraction, double? MolarMass)`; plus two computed helpers Task 4's validator reuses verbatim:
    `internal bool HasPhysicalFields => SurfacePressure is not null || Temperature is not null || Species is not null;`
    `internal bool HasLegacyFields => SeaLevelDensity is not null || ScaleHeight is not null || Composition is not null;`
    (This requires making the legacy scalar DTO fields nullable `double?` — the loader supplies today's behavior for legacy form by using `.Value`; the validator's existing legacy checks read `.Value` behind `HasLegacyFields`. Keep `TopAltitude` non-nullable? NO — make it `double?` too and treat "missing" as 0.0-equivalent failure in the existing atmosphere-invalid rule, because the physical form also requires it. Simplest consistent rule: `TopAltitude` stays required in BOTH forms; a missing one reads as 0.0 (JSON default) exactly as today and fails the existing `> 0` check — behavior unchanged.)
  - `CelestialBody` internal ctor gains trailing `IReadOnlyList<AtmosphereSpecies>? atmosphereSpecies = null`; new `public IReadOnlyList<AtmosphereSpecies>? AtmosphereSpecies { get; }` (XML doc: "As authored in the physical form (Phase 12); null for legacy-form and airless bodies, and null after save/load — species are system-definition data, not sim state (design record decision 11).").
  - Build path (physical form): resolve each species' molar mass (explicit wins, else preset, else this task throws `InvalidDataException` — Task 4's validator will front-run it); `MeanMolarMass`; `DeriveExponentialProfile`; Composition tag = names joined `"/"` ordered by fraction descending, ties by document order; construct `AtmosphereModel(rho0, h, topAltitude, tag)`; pass the resolved `AtmosphereSpecies` list to the body.

- [ ] **Step 1: Write failing tests** (extend `AtmosphereDerivationTests`):

```csharp
private const string PhysicalTerra = """
    { "name": "Root", "mu": 1.0e20, "radius": 5.0e8, "children": [
      { "name": "Terra2", "mu": 3.986004418e14, "radius": 6.371e6,
        "orbit": { "a": 1.5e11, "e": 0.01, "i": 0, "raan": 0, "argPe": 0,
                   "meanAnomalyAtEpoch": 0, "epoch": 0 },
        "atmosphere": { "surfacePressure": 101325.0, "temperature": 288.0,
          "topAltitude": 1.4e5,
          "species": [ { "name": "N2", "molarFraction": 0.78 },
                       { "name": "O2", "molarFraction": 0.21 },
                       { "name": "Ar", "molarFraction": 0.01 } ] } } ] }
    """;

[Fact]
public void Loader_PhysicalForm_DerivesBitEqualToDerivationCall()
{
    StarSystem sys = StarSystem.LoadFromJson(PhysicalTerra);
    AtmosphereModel atm = sys["Terra2"].Atmosphere!.Value;
    double meanM = MeanMolarMass(
        S("N2", 0.78, 0.028014), S("O2", 0.21, 0.031998), S("Ar", 0.01, 0.039948));
    (double rho0, double h) = Derive(101325.0, 288.0, meanM, 3.986004418e14, 6.371e6);
    Assert.Equal(BitConverter.DoubleToInt64Bits(rho0),
                 BitConverter.DoubleToInt64Bits(atm.SeaLevelDensity));
    Assert.Equal(BitConverter.DoubleToInt64Bits(h),
                 BitConverter.DoubleToInt64Bits(atm.ScaleHeight));
    Assert.Equal("N2/O2/Ar", atm.Composition);           // fraction-descending
    Assert.Equal(1.4e5, atm.TopAltitude);
}

[Fact]
public void Loader_PhysicalForm_ExposesSpeciesWithResolvedPresetMasses()
{
    StarSystem sys = StarSystem.LoadFromJson(PhysicalTerra);
    IReadOnlyList<AtmosphereSpecies> sp = sys["Terra2"].AtmosphereSpecies!;
    Assert.Equal(3, sp.Count);
    Assert.Equal(new AtmosphereSpecies("N2", 0.78, 0.028014), sp[0]);  // preset resolved
    Assert.Null(sys["Root"].AtmosphereSpecies);                        // airless: null
}

[Fact]
public void Loader_ExplicitMolarMass_BeatsPreset()
{
    string json = PhysicalTerra.Replace(
        "{ \"name\": \"N2\", \"molarFraction\": 0.78 }",
        "{ \"name\": \"N2\", \"molarFraction\": 0.78, \"molarMass\": 0.05 }");
    Assert.Equal(0.05, StarSystem.LoadFromJson(json)["Terra2"].AtmosphereSpecies![0].MolarMassKgPerMol);
}

[Fact]
public void Loader_LegacyForm_IsBitIdenticalToBefore_AndSpeciesNull()
{
    string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "testdata", "helios-phase2.json"));
    StarSystem sys = StarSystem.LoadFromJson(json);
    Assert.Equal(1.225, sys["Terra"].Atmosphere!.Value.SeaLevelDensity);  // untouched
    Assert.Null(sys["Terra"].AtmosphereSpecies);
}

[Fact]
public void SaveLoad_PhysicalFormBody_ResolvedFieldsRoundTrip_SpeciesNullByDesign()
{
    // Read tests/Engine.Sim.Tests/SaveGameTests.cs FIRST and reuse its
    // save/load helper pattern verbatim. Assertions:
    //  - save -> load -> save produces byte-identical files (existing helper);
    //  - reloaded Terra2.Atmosphere fields bit-equal the originals;
    //  - reloaded Terra2.AtmosphereSpecies is NULL (ratified decision 11 —
    //    species are system-definition data, not sim state).
}
```

- [ ] **Step 2: Run** — FAIL (DTO fields missing).
- [ ] **Step 3: Implement** per the Interfaces block. In `Build`: `if (dto.Atmosphere is { } atm)` branches on `atm.HasPhysicalFields` (conflict handling stays the validator's job in Task 4; the loader trusts a validated tree, but keep a defensive `InvalidDataException` for both-forms as belt-and-braces, matching house style).
- [ ] **Step 4: Run** — targeted PASS; ALL FOUR projects green (existing loader/validator/save tests must be untouched — the legacy path must be behavior-identical; if any Phase 7/11 test breaks, your nullable-DTO refactor changed legacy semantics: stop and fix that, not the test).
- [ ] **Step 5: Commit** — `feat(sim): physical-form atmosphere authoring — loader derivation, species exposed (Phase 12 §3/§4)` (+ trailers).

---

### Task 4: Validator — the four new rules

**Files:**
- Modify: `src/Engine.Sim/StarSystemValidator.cs` (the atmosphere block)
- Test: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (extend; reuse `V`/`SingleError`/`SingleWarning`/`Sys` helpers — do NOT redefine)

**Interfaces:**
- Consumes: `AtmosphereDto.HasPhysicalFields`/`HasLegacyFields` (Task 3), `AtmosphereDerivation` members (Task 2).
- Produces: rules `atmosphere-form-conflict`, `species-invalid`, `species-sum`, `atmosphere-physical-invalid` in the atmosphere slot of the per-body rule order; derived (ρ₀, H) flow through the existing `atmosphere-invalid` bounds with "derived" named in the message.

Rule logic (replaces the current single legacy check where `dto.Atmosphere is { } atm`):

```csharp
if (atm.HasPhysicalFields && atm.HasLegacyFields)
    // atmosphere-form-conflict (Error): "atmosphere mixes the legacy form
    // (seaLevelDensity/scaleHeight/composition) with the physical form
    // (surfacePressure/temperature/species); pick one [atmosphere-form-conflict]"
else if (atm.HasPhysicalFields)
{
    // 1. species-invalid (Error), one issue per distinct problem, aggregated:
    //    - Species null or empty: "physical-form atmosphere needs a species list"
    //    - per species: name null/empty; duplicate name (ordinal);
    //      MolarFraction non-finite or <= 0 or > 1;
    //      explicit MolarMass non-finite or <= 0;
    //      MolarMass omitted && !PresetMolarMasses.ContainsKey(name):
    //      "no molarMass and 'Xe' is not a preset; presets: Ar, CH4, CO2,
    //       H2, H2O, He, N2, NH3, Ne, O2, SO2 [species-invalid]"
    // 2. species-sum (Error) when every fraction was individually valid:
    //    sum sequentially in document order; |sum - 1.0| > 1e-9 →
    //    "molar fractions sum to 0.98, off by more than the 1e-9 band;
    //     fractions are used as-given, never renormalized (PRECISION §42)
    //     [species-sum]"
    // 3. atmosphere-physical-invalid (Error): surfacePressure/temperature
    //    non-finite or <= 0, each named with its value.
    // 4. ONLY when 1–3 produced nothing AND muValid AND radiusValid:
    //    resolve masses, MeanMolarMass, DeriveExponentialProfile, then run
    //    the EXISTING atmosphere-invalid bounds over (derived rho0, derived H,
    //    atm.TopAltitude) with a message that prefixes "derived: " on the
    //    two derived numbers. atmosphereTop local = TopAltitude only when
    //    that passes (cascade suppression as established).
}
else { /* existing legacy checks, verbatim, reading .Value behind HasLegacyFields */ }
```

- [ ] **Step 1: Write failing facts** — one per branch, `Sys(...)` fixtures, each asserting rule id + path + an offending value in the message (Phase 11 discipline). The full list — write ALL of these:
  1. both forms → `atmosphere-form-conflict`, message contains both field families.
  2. physical with no species array → `species-invalid` ("needs a species list").
  3. empty species array → `species-invalid`.
  4. species name missing → `species-invalid`.
  5. duplicate species name → `species-invalid`, message names it.
  6. fraction 0.0 → `species-invalid`; fraction 1.5 → `species-invalid` (two facts or one two-species fixture asserting two issues).
  7. explicit molarMass -1 → `species-invalid`.
  8. unknown gas "Xe" without molarMass → `species-invalid`, message contains "Xe" and the sorted preset list.
  9. fractions 0.5/0.6 → `species-sum`, message contains "1.1" (the sum) — and NO derived atmosphere-invalid issue (suppression).
  10. sum-band boundary: fractions [0.5, 0.5 + 1e-9] → sum error is 1e-9 exactly → LEGAL (no species-sum); [0.5, 0.5 + Math.BitIncrement(1e-9)]-style one-ULP-outside → `species-sum`. Build the JSON numbers with `.ToString("R", CultureInfo.InvariantCulture)` like the Phase 11 knife-edge fact.
  11. temperature -10 → `atmosphere-physical-invalid`; surfacePressure 0 → `atmosphere-physical-invalid`.
  12. valid species but surfacePressure so tiny the DERIVED rho0 underflows to 0 (e.g. 5e-324-scale inputs) → the existing `atmosphere-invalid` fires with "derived" in the message. (Craft: surfacePressure = 1e-320 keeps P0 > 0 legal but rho0 derives ≤ 0 after underflow — verify while implementing; if underflow can't reach exactly 0, use a fixture where derived H is non-finite instead: temperature huge × molarMass tiny. The point pinned: derived values flow through the existing bounds.)
  13. cascade: bad mu on the body + valid physical atmosphere → no derived atmosphere-invalid issue (derivation needs mu), but species checks still run.
- [ ] **Step 2: Run** — new facts FAIL.
- [ ] **Step 3: Implement** per the block above. Emit issues in the listed order (1→4) so document-order discipline holds.
- [ ] **Step 4: Run** — targeted PASS; all four projects green; the two corpus theories and the broken-corpus fact still pass untouched.
- [ ] **Step 5: Mutation-verify** (inverse-edit restores, byte-identical, evidence in your report): flip the sum band `> 1e-9` → `>= 1e-9` (boundary fact 10 goes red); delete the preset-fallback lookup (fact 8's error message fact... that one still errors — instead mutate: make explicit mass NOT win by preferring preset when both present → fact `Loader_ExplicitMolarMass_BeatsPreset` from Task 3 goes red); delete the `species-sum` emission (fact 9 red); flip `<= 0` → `< 0` on temperature (fact 11's zero-pressure/negative-T pair red); delete the derived flow-through (fact 12 red).
- [ ] **Step 6: Commit** — `feat(sim): four physical-atmosphere validation rules, derived values through existing bounds (Phase 12 §5)` (+ trailers).

---

### Task 5: Demo.Phase11 — Venera, the derived readout, broken-file additions

**Files:**
- Modify: `demos/Demo.Phase11/system.json`, `demos/Demo.Phase11/system-broken.json`, `demos/Demo.Phase11/Phase11App.cs`
- Modify: `tests/Engine.Sim.Tests/SystemValidationTests.cs` (the broken-corpus fact's expected set/counts)

**Interfaces:**
- Consumes: `CelestialBody.AtmosphereSpecies`, `AtmosphereModel` fields; the existing report-panel and corpus-fact structure.

- [ ] **Step 1: Add "Venera" to `system.json`** — a NEW direct child of Helios (a planet: parent IS the root, so the `HomeBody` rule — first body whose parent is not the root — still selects Luna; Wayfarer's placement is untouched; STATE this in the diff comment). Physical form, Venus-like:

```jsonc
{ "name": "Venera", "mu": 3.24859e14, "radius": 6.0518e6,
  "tint": [0.86, 0.72, 0.44],
  "orbit": { "a": 7.5e10, "e": 0.008, "i": 0.06, "raan": 1.2, "argPe": 0.4,
             "meanAnomalyAtEpoch": 2.1, "epoch": 0 },
  "atmosphere": { "surfacePressure": 9.2e6, "temperature": 737.0,
    "topAltitude": 2.5e5,
    "species": [ { "name": "CO2", "molarFraction": 0.965 },
                 { "name": "N2", "molarFraction": 0.035 } ] } }
```

Place it in document order between Hermia and Terra. Then RUN the validator on the file (scratch program or a temporary test) and require **zero issues** — if `sibling-soi-overlap` or anything else fires, adjust `a` until clean (the corpus fact will pin it anyway). Do not touch any existing body.

- [ ] **Step 2: Broken-file additions** (`system-broken.json`) — four new Kaos children, each isolating one new rule, plus one `null` element in Kaos's children array (the `body-null` rule became broken-file-coverable when Phase 11's review added it):

```jsonc
null,
{ "name": "Mixture", "mu": 1.0e12, "radius": 1.0e6,
  "orbit": { "a": 8.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
             "meanAnomalyAtEpoch": 0, "epoch": 0 },
  "atmosphere": { "seaLevelDensity": 1.0, "surfacePressure": 1.0e5,
                  "temperature": 300, "scaleHeight": 8000, "topAltitude": 1.0e5,
                  "species": [ { "name": "N2", "molarFraction": 1.0 } ] } },
{ "name": "Mystery", "mu": 1.0e12, "radius": 1.0e6,
  "orbit": { "a": 9.0e10, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
             "meanAnomalyAtEpoch": 0, "epoch": 0 },
  "atmosphere": { "surfacePressure": 1.0e5, "temperature": 300, "topAltitude": 1.0e5,
    "species": [ { "name": "Unobtainium", "molarFraction": 1.0 } ] } },
{ "name": "Lopsided", "mu": 1.0e12, "radius": 1.0e6,
  "orbit": { "a": 1.0e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
             "meanAnomalyAtEpoch": 0, "epoch": 0 },
  "atmosphere": { "surfacePressure": 1.0e5, "temperature": 300, "topAltitude": 1.0e5,
    "species": [ { "name": "N2", "molarFraction": 0.5 },
                 { "name": "O2", "molarFraction": 0.6 } ] } },
{ "name": "Frigid", "mu": 1.0e12, "radius": 1.0e6,
  "orbit": { "a": 1.1e11, "e": 0.1, "i": 0, "raan": 0, "argPe": 0,
             "meanAnomalyAtEpoch": 0, "epoch": 0 },
  "atmosphere": { "surfacePressure": 1.0e5, "temperature": -10.0, "topAltitude": 1.0e5,
    "species": [ { "name": "N2", "molarFraction": 1.0 } ] } }
```

Update the file's header comment (rule/warning counts) to the MEASURED numbers after step 4.

- [ ] **Step 3: Panel readout** (`Phase11App.cs`): in the report panel, after the green/issue lines, for each loaded body with `AtmosphereSpecies is not null` print one line:
  `Venera derived: ρ0 = <SeaLevelDensity:G6> kg/m³ · H = <ScaleHeight:G6> m · M = <MeanMolarMass via recompute? NO — recomputing means drift; print only the two AtmosphereModel fields plus the species tag> — species: N2 78% / O2 21%` (compose from `AtmosphereSpecies` fractions, `P0`... the DTO isn't retained — print name+percent from `AtmosphereSpecies` and the two derived fields from `AtmosphereModel`). Keep it one `ImGui.Text` per body, muted color.
- [ ] **Step 4: Update the broken-corpus fact** in `SystemValidationTests.cs`: expected distinct-error-rule set grows to include `body-null`, `atmosphere-form-conflict`, `species-invalid`, `species-sum`, `atmosphere-physical-invalid` (now 20 of the 21 total rules — `json-syntax` stays the lone unreachable-in-a-parseable-file). Update expected error-line and warning counts to the MEASURED values (run `StarSystem.Validate` on the file and read them; do not guess — the physical-form bodies may add zero warnings, verify). Update the demo's on-screen acceptance text and class doc to the same numbers.
- [ ] **Step 5: Verify** — `dotnet build demos/Demo.Phase11` clean; brief `timeout 15 dotnet run --project demos/Demo.Phase11`; all four test projects green; the phase11-system corpus theory still zero-issue (now with Venera).
- [ ] **Step 6: Commit** — `feat(demo): Venera physical-form planet, derived readout, broken-file coverage for the new rules (Phase 12 §7)` (+ trailers).

---

### Task 6: Docs — PRECISION §42 + ARCHITECTURE-NOTES

**Files:**
- Modify: `PRECISION.md` (append §42), `ARCHITECTURE-NOTES.md` (append Phase 12 entry)

- [ ] **Step 1: PRECISION §42** — "Phase 12: physical-atmosphere derivation." House voice (§39–§41 as style guide). Cover: R_gas = 8.314462618 exactly (2019 SI definition — the constant is exact, not measured; provenance); the derivation formulas and their stated assumptions (isothermal T, surface g = μ/R² — exactly the regime where one scale height is self-consistent); op order fixed to match the committed generator (sequential document-order sums) and the bit-equality pin (or the ≤2-ULP contingency if Task 2 hit it — record whichever is true); the 1e-9 fraction-sum band (why a band: decimal fractions aren't binary-exact; why reject-not-renormalize: the ratified no-silent-normalization principle; weighted mean divides by Σf inside the band); preset table provenance (IUPAC 2021, generator-committed) and the author-value-wins rule; the decision-11 consequence stated plainly (species are absent after save/load by design).
- [ ] **Step 2: ARCHITECTURE-NOTES** Phase 12 entry, 5–15 lines: two authoring forms behind one unchanged `AtmosphereModel`; derivation is one internal static shared loader/validator; the one public addition (`AtmosphereSpecies` + property); four new rules in the Phase 11 validator machinery; the thing to understand: everything downstream of the loader is form-blind.
- [ ] **Step 3: Run all four test projects; record exact final counts** for the queue entry.
- [ ] **Step 4: Commit** — `docs(phase12): PRECISION §42, architecture notes` (+ trailers).

---

## Self-Review (performed at plan-writing time)

- **Spec coverage:** §3 two forms/conflict → Tasks 3–4; §4 derivation/API/tag/saves → Tasks 2–3; §5 rules → Task 4; §6 presets → Tasks 1–2 (values), 4 (unknown-gas error); §7 demo → Task 5; §8 acceptance: (a)→Tasks 1–2, (b)→Task 2 sanity assert, (c)→Task 4 pins+mutations, (d)→Task 3 legacy fact + Task 5 corpus updates, (e)→Task 3 explicit-wins + Task 4 conflict facts, (f)→every task's full-suite step; §11 decision 11 → Task 3 save fact pinning species-null. Post-plan rhythm in the header.
- **Placeholder scan:** Task 3's save fact is intentionally described-not-coded pending reading SaveGameTests' helper (named, with exact assertions listed) — acceptable because the assertions are fully specified; everything else has literal code/values. Task 4 fact 12's fixture has an explicit contingency path, not a TBD.
- **Type consistency:** `AtmosphereSpecies(Name, MolarFraction, MolarMassKgPerMol)` used identically in Tasks 2/3/5; `DeriveExponentialProfile` tuple order (SeaLevelDensity, ScaleHeight) consistent; `HasPhysicalFields`/`HasLegacyFields` defined Task 3, consumed Task 4; rule ids match the Global Constraints list everywhere.
