# PROPOSAL — Phase 12: physical atmospheres

Written 2026-08-02, immediately after the Phase 11 PASS. Scope ruled by
Noah the same day: structured atmospheric composition that is
**physically load-bearing** — authors write pressure, temperature, and
species; the engine derives the density profile through the ideal gas
law. Two rulings were made during scoping (recorded in §11 as decisions
1–2); everything else awaits ratify-or-veto. Per the contract's
interface-first rule, **nothing below is implemented yet.**

Status of the veto window: **CLOSED — ratified in full (Noah, 2026-08-02,
"Looks good lets proceed"). This proposal is now the design record;
implementation may begin.**

---

## 1. Why this phase exists

Phase 7 gave every body an exponential atmosphere, but its knobs —
`seaLevelDensity`, `scaleHeight` — are the *outputs* of physics, not the
inputs an author thinks in. You know Venus-like means "9 MPa of CO₂ at
700 K"; you do not know off-hand that this implies ρ₀ ≈ 67 kg/m³ and
H ≈ 15.9 km. And `composition` today is an opaque display string the
engine ignores by design. After Phase 11 made hand-authoring systems
safe, the natural next slice is making the atmosphere's most physical
fields authorable *as physics*, with the same actionable validation.

## 2. The engine/game boundary

The engine applies the **ideal gas law**, nothing more:

- No chemistry: species are (name, fraction, molar mass) triples the
  author owns. The one concession — ruled by Noah, "nothing heavy" — is
  a small built-in molar-mass **preset table** (§6) so common gases can
  omit the number. It is data, not behavior.
- No thermodynamics beyond a single isothermal temperature: one T, one
  scale height, the exact model Phase 7 ratified. Lapse rates, per-species
  scale heights, and winds stay out (§9).
- The species list is exposed for the game to read (display, future
  resource use); the engine consumes only the derived ρ₀ and H.

## 3. Authoring surface — two forms, mutually exclusive

The `atmosphere` JSON block accepts exactly one of:

**Legacy form** (unchanged, valid forever — every existing file loads
bit-identically):

```jsonc
"atmosphere": { "seaLevelDensity": 1.225, "scaleHeight": 8500.0,
                "topAltitude": 1.4e5, "composition": "N2/O2" }
```

**Physical form** (new):

```jsonc
"atmosphere": {
  "surfacePressure": 101325.0,        // Pa
  "temperature": 288.0,               // K, isothermal
  "topAltitude": 1.4e5,               // m — still author-set (Phase 7 hard top)
  "species": [
    { "name": "N2", "molarFraction": 0.78 },                      // preset mass
    { "name": "O2", "molarFraction": 0.21 },                      // preset mass
    { "name": "Argon-X", "molarFraction": 0.01, "molarMass": 0.039948 }  // explicit
  ] }
```

Mixing fields of both forms in one block is the error
`atmosphere-form-conflict` — the Phase 10 "legacy thrust and mounted
thrusters throw at each other" pattern, applied to authoring.

## 4. The derivation — at load, one implementation

A single internal pure static (the `LaplaceSoiRadius` pattern; the
validator and the loader both call it):

```csharp
/// <summary>Derives the Phase 7 exponential-profile parameters from
/// physical authoring inputs via the ideal gas law (Phase 12, design
/// record §4): mean molar mass M = Σ(fᵢ·Mᵢ)/Σfᵢ, surface gravity
/// g = μ/R², scale height H = R_gas·T/(M·g), sea-level density
/// ρ₀ = P₀·M/(R_gas·T). Isothermal by construction — the only
/// self-consistent choice for a single scale height. R_gas =
/// 8.314462618 J/(mol·K) (CODATA 2018, exact by definition since the
/// 2019 SI). One implementation; bit-identical wherever consumed.</summary>
internal static (double SeaLevelDensity, double ScaleHeight) DeriveExponentialProfile(
    double surfacePressure, double temperature, double meanMolarMass,
    double gravitationalParameter, double radius);
```

- **`AtmosphereModel` is untouched** (Invariant 9: zero public API
  change). The loader derives the same four stored fields; drag, heating,
  the mode controller, and saves never learn which form authored them.
- `Composition` (the existing string field) is derived in the physical
  form: species names joined fraction-descending, e.g. `"N2/O2/Argon-X"`.
- The species list itself is carried on a new small public record so the
  game can read it — the ONE public addition of the phase:

```csharp
/// <summary>One atmospheric constituent as authored (Phase 12). The
/// engine consumes only the derived profile; this is game-facing data
/// (display, future resource use).</summary>
public readonly record struct AtmosphereSpecies(
    string Name, double MolarFraction, double MolarMassKgPerMol);
```

  exposed as `IReadOnlyList<AtmosphereSpecies>? CelestialBody.AtmosphereSpecies`
  (null for legacy-form and airless bodies). *(Alternative if this is one
  type too many: stash it demo-side like display fields. Flagged as
  decision 9 — my leaning is engine-side, because unlike tint it is
  physical data the derivation consumed, and reproducing it game-side
  would mean re-parsing.)*
- Save schema stays **v6**: saves already store the resolved
  `AtmosphereModel` fields. Species are system-definition data (like μ
  and radius), not sim state — they are not serialized into saves.

## 5. Validation — extends the Phase 11 rule table

New rules, same machinery, same message shape, mutation-killed like the
rest:

| Rule id | Severity | Predicate (violation) |
|---|---|---|
| `atmosphere-form-conflict` | Error | Fields of both forms in one block. |
| `species-invalid` | Error | Empty/missing species list in physical form; a name missing/empty or duplicated; `molarFraction` non-finite or outside (0, 1]; explicit `molarMass` non-finite or ≤ 0; `molarMass` omitted and name not in the preset table (message lists the table). |
| `species-sum` | Error | \|Σ molarFraction − 1\| > 1e-9. A **documented band** (PRECISION §42): 0.78+0.21+0.01 is not exactly 1.0 in binary, so an exact comparison would torture authors — but silently renormalizing would violate the ratified no-silent-normalization principle (Phase 11 decision 9). Inside the band, fractions are used as-given; the weighted mean divides by Σf. |
| `atmosphere-physical-invalid` | Error | `surfacePressure` or `temperature` non-finite or ≤ 0 (topAltitude keeps its existing check). |

Derived ρ₀ and H then flow through the **existing** `atmosphere-invalid`
bounds, so physical inputs that derive to nonsense are still refused with
the derived numbers in the message. Cascade suppression as established:
species errors suppress the derivation-dependent checks for that body.

## 6. The preset table — "nothing heavy"

Eleven common gases, exact-name match (case-sensitive), values from the
IUPAC 2021 standard atomic weights (kg/mol, computed offline; generator
committed in `tools/` with the provenance comment):

| Name | kg/mol | Name | kg/mol | Name | kg/mol |
|---|---|---|---|---|---|
| H2 | 0.002016 | He | 0.004003 | CH4 | 0.016043 |
| NH3 | 0.017031 | H2O | 0.018015 | Ne | 0.020180 |
| N2 | 0.028014 | O2 | 0.031998 | Ar | 0.039948 |
| CO2 | 0.044009 | SO2 | 0.064058 | | |

*Amended 2026-08-02 (adversarial review wf_42fa8434, finding C7): SO2 was
ratified as 0.064066, which cannot be produced from this table's own stated
source — IUPAC 2021 gives S 32.06 + 2 × O 15.999 = 64.058 g/mol. 0.064066
is the figure from superseded atomic weights, a 1.25e-4 relative error
against the cited authority, and it was the only one of the eleven that
failed to reproduce. Corrected to 0.064058 in the table, in
`AtmosphereDerivation`, and in the generator, which now DERIVES all eleven
from an explicit atomic-weight table instead of restating the finished
numbers. No shipped system definition uses SO2, so nothing else moved.*

An author-supplied `molarMass` **always wins**, including for preset
names (your Argon can be heavy). Unknown name + no mass = `species-invalid`.
The table is a `static readonly` dictionary in Engine.Sim — data, not
chemistry; it never grows without a ruling.

## 7. Demo — Demo.Phase11 is the vehicle

No new demo. The authoring sandbox grows three things:

1. Its own editable `system.json` (NOT the shared Phase 2 file — zero
   ripple into Phase 4/7 drag physics or their pinned tests) gains ONE
   NEW body with a physical-form atmosphere; every existing body's
   numbers stay untouched.
2. The report panel prints the derived values for physical-form bodies:
   `Venera derived: ρ0 = 65.2331 kg/m³ · H = 15899.9 m — species: CO2 96.5% / N2 3.5%` —
   edit a fraction, press R, watch the numbers move. That readout IS the
   UAT.

   *(Amended at final review: M omitted — not stored, never recomputed
   demo-side.)*
3. `system-broken.json` gains one trip each for the four new rules.

## 8. Acceptance criteria

- (a) **Reference pin:** derivation matches a stdlib-Python offline
  reference (same constants, generator in `tools/`, provenance comment)
  on ≥ 4 cases spanning Earth-like, Venus-like, gas-giant H₂/He, and a
  single-species trace atmosphere — expected doubles embedded exactly.
- (b) **Physics sanity:** an Earth-like physical form (101325 Pa, 288 K,
  N2/O2/Ar) reproduces Terra's hand-authored ρ₀ = 1.225 to ≤ 1e-3
  relative — documented as a sanity bound, not a bit-pin (the legacy
  values were hand-rounded).
- (c) **Per-rule pins** for all four new rules including the 1e-9 sum
  band boundary (exactly at the band: legal; one ULP outside: error),
  each branch mutation-killed with inverse-edit restores.
- (d) **Corpus:** both repo corpus files still validate clean and load
  bit-identically (legacy form untouched); Phase 11's own file stays
  clean with its physical-form body.
- (e) **Form conflict** errors with both forms present; preset override
  pinned (explicit mass beats table); unknown-species error lists the
  table.
- (f) Full suite green; all existing atmosphere/drag/save tests
  untouched and passing.

## 9. Out of scope — permanently, or until asked

- Temperature profiles, lapse rates, per-species scale heights, winds —
  contradicts Phase 7's ratified single-exponential model.
- Any engine chemistry beyond the static preset table; reactions;
  condensation; clouds.
- Resource/ISRU semantics for species (game-side; the list is exposed
  precisely so the game can build that).
- Serializing species into saves (system-definition data, not sim state).
- Editing UI of any kind (permanent, CLAUDE.md).

## 10. What ships

1. `DeriveExponentialProfile` (internal static) + the preset table —
   Engine.Sim.
2. `AtmosphereSpecies` + `CelestialBody.AtmosphereSpecies` (the one
   public addition, pending decision 9).
3. Loader: physical-form parsing; validator: the four new rules.
4. Demo.Phase11: physical-form body, derived-value readout, broken-file
   additions.
5. Tests per §8; `tools/` reference generator; PRECISION.md §42;
   ARCHITECTURE-NOTES entry; REVIEW-QUEUE entry; ONE adversarial review
   in the ratified shape; measured evidence artifact; Noah's UAT.

## 11. Decisions — ratify or veto

Decisions 1–2 were RULED by Noah during scoping (2026-08-02); 3–12 were
the contractor's leanings, **ratified in full with the proposal the same
day.** Flag before changing any of them.

1. **(RULED)** Composition is physically load-bearing: authors write
   `surfacePressure`, `temperature`, `species`; the loader derives ρ₀
   and H via the ideal gas law. The exponential model downstream is
   untouched.
2. **(RULED)** Molar masses are author-supplied, with a lightweight
   preset table as fallback for common gases — author value always wins;
   "nothing heavy."
3. Two authoring forms, mutually exclusive; mixing is the error
   `atmosphere-form-conflict`. The legacy form is valid forever.
4. The fraction-sum band: reject when \|Σf − 1\| > 1e-9; never silently
   renormalize; inside the band fractions are used as-given (weighted
   mean divides by Σf). Documented in PRECISION §42.
5. Isothermal T and surface g = μ/R², stated openly as the model's
   assumptions (the exact regime where a single scale height is
   self-consistent).
6. R_gas = 8.314462618 J/(mol·K), exact by the 2019 SI definition,
   provenance-commented; no other physical constants enter.
7. In the physical form, `AtmosphereModel.Composition` is derived:
   species names joined fraction-descending ("N2/O2/Ar").
8. The preset table is exactly §6's eleven gases, exact-name
   case-sensitive match, `static readonly` data in Engine.Sim; it grows
   only by ruling.
9. `AtmosphereSpecies` + a nullable `CelestialBody.AtmosphereSpecies`
   list is the phase's one public API addition (engine-side, because the
   derivation consumed it and the game shouldn't re-parse JSON to see
   it). Veto to keep the engine surface at zero and leave species
   demo/game-side.
10. Demo.Phase11 is the vehicle; the shared Phase 2 Helios file is not
    touched; no new demo project.
11. Save schema stays v6; species are not serialized into saves.
12. Acceptance (b)'s Earth-sanity bound is 1e-3 relative and is a sanity
    check, not a precision pin; the precision pins are (a)'s offline
    references.
