# PROPOSAL — Phase 11: system authoring

Written 2026-08-02. Scope ruled by Noah the same day: the system-authoring
slice — loader validation with actionable messages for hand-written
systems, a local-context orbit-visibility rule for flight-side scenes, and
optional per-body display fields — shipped with a new authoring demo.

Four architectural rulings were made during scoping (recorded in §13 as
decisions 1–4, already RULED); everything else in this document awaits
ratify-or-veto. Per the contract's interface-first rule, **nothing below
is implemented yet.**

Status of the veto window: **CLOSED — ratified in full (Noah,
2026-08-02, "Looks good"). This proposal is now the design record;
implementation may begin.**

---

## 1. Why this phase exists

`StarSystem.LoadFromJson` builds arbitrary hierarchies and the map view
draws them, but hand-authoring a system today is flying blind:

- The loader checks structure only (names, root/child orbit presence,
  duplicates, finite μ/radius). A moon outside its parent's SOI, a body
  on a hyperbolic orbit, or a periapsis below the parent's surface all
  load silently and misbehave later, far from the JSON that caused them.
- What *is* checked throws one `ArgumentException` at a time, phrased for
  a programmer at a constructor, not an author in a JSON file. Fixing a
  hand-written system is one-error-per-reload archaeology.
- Flight-side demos draw only the controlled vessel's orbit, hardcoded by
  identity. Fly a system you just authored and you cannot see it.
- Body colors are duplicated hardcoded `switch (name)` blocks (Phase 2
  and Phase 3 carry independently hand-tuned copies); a new system's
  bodies all render generic gray.

## 2. The engine/game boundary

The engine owes the author *validation* and the demos owe them
*visibility*. Everything cosmetic stays out of the sim:

- **Engine.Sim** gains the validator and its report types — pure data,
  headless, deterministic. It keeps ignoring visual JSON fields (the
  existing pinning test `Load_IgnoresUnknownProperties_DemoSideVisualFields`
  is untouched).
- **Demo.Common** (file-linked sources, like `PngWriter`) gains the
  display-field parser and the orbit-context helper. No engine API grows
  render-facing surface.
- A system *editor* remains permanently out of scope per CLAUDE.md. The
  demo is a viewer with a reload key, not an editor.

## 3. Validation pipeline — validate DTOs, then build

`LoadFromJson` today deserializes to a private DTO tree and builds
`CelestialBody` instances whose constructors throw fail-fast. Aggregating
every issue therefore requires a validation pass **over the DTO tree,
before any construction**:

```
JSON text ──deserialize──▶ DTO tree ──validate (aggregate all)──▶
   report has errors? ──yes──▶ throw InvalidDataException(all errors)
                       ──no───▶ Build() exactly as today
```

The existing constructor throws stay exactly as they are, as
belt-and-braces for direct construction; after a clean validation pass
they are unreachable from the loader by design.

One rule (child apoapsis vs parent SOI, and the existing
physics-altitude-vs-SOI check) needs the parent's SOI radius before any
`CelestialBody` exists. The Laplace formula currently lives inline in the
constructor (`CelestialBody.cs:85-88`). It moves to one **internal**
static —

```csharp
/// <summary>Laplace sphere-of-influence radius a·(μ/μ_parent)^(2/5),
/// meters. The single implementation; the constructor and the system
/// validator both call it (bit-identical by construction).</summary>
internal static double LaplaceSoiRadius(
    double semiMajorAxis, double mu, double parentMu);
```

— called from both places. Internal, not public: nothing outside
Engine.Sim needs it, and no speculative public surface appears
(Invariant 10). Acceptance pin (f) locks bit-identity.

Rejected alternatives: build-then-validate (constructors fail fast on the
first bad body — full aggregation impossible without weakening
completed-phase constructors, an Invariant 9 violation); try/catch-per-body
during build (children of a failed body go unreported, messages stay
constructor-phrased).

## 4. Public API — Engine.Sim

```csharp
namespace Engine.Sim;

/// <summary>Severity of a system-definition validation issue.
/// Errors block loading; warnings never do.</summary>
public enum ValidationSeverity
{
    /// <summary>Suspicious but simulable; the system still loads.</summary>
    Warning,
    /// <summary>The sim would misbehave; <see cref="StarSystem.LoadFromJson"/>
    /// refuses the file.</summary>
    Error,
}

/// <summary>One issue found in a system definition.</summary>
/// <param name="Severity">Whether this blocks loading.</param>
/// <param name="BodyPath">Slash-joined path from the root, e.g.
/// "Helios/Terra/Luna". Empty for file-level issues (JSON syntax,
/// empty document).</param>
/// <param name="Rule">Stable kebab-case rule id, e.g. "child-outside-soi".
/// Ids are API: tests and tooling may match on them.</param>
/// <param name="Message">One human sentence naming the offending value,
/// the violated constraint, and — where it is not obvious — the fix.</param>
public readonly record struct ValidationIssue(
    ValidationSeverity Severity,
    string BodyPath,
    string Rule,
    string Message);

/// <summary>The full result of validating one system definition.</summary>
public sealed class SystemValidationReport
{
    /// <summary>All issues in document order (the order an author
    /// reading the file top to bottom would meet them).</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    /// <summary>True when at least one issue is an error.</summary>
    public bool HasErrors { get; }

    /// <summary>Errors only, document order.</summary>
    public IEnumerable<ValidationIssue> Errors { get; }

    /// <summary>Warnings only, document order.</summary>
    public IEnumerable<ValidationIssue> Warnings { get; }

    /// <summary>One line per issue, document order:
    /// "ERROR Helios/Terra/Luna — apoapsis 4.5e8 m exceeds Terra's SOI
    /// 6.62e7 m; a moon must orbit inside its parent's sphere of
    /// influence [child-outside-soi]". An issue-free report formats as
    /// "system definition valid." (the demo appends the body count from
    /// the loaded system; the report does not know it).</summary>
    public override string ToString();
}
```

On `StarSystem` (additive; no existing member changes):

```csharp
/// <summary>Validates a system definition without building it. Never
/// throws on content: even malformed JSON becomes a single
/// "json-syntax" error carrying the parser's line and byte position.
/// <see cref="LoadFromJson"/> runs exactly this pass first and refuses
/// the file when <see cref="SystemValidationReport.HasErrors"/>.</summary>
public static SystemValidationReport Validate(string json);
```

`LoadFromJson` keeps its exact signature. Behavior change (**ruled**,
decision 1): it now throws `InvalidDataException` — the type it already
throws for structural problems — whose message is the report's error
lines plus, when warnings exist, a trailing
"…and N warning(s); call StarSystem.Validate for the full report."
Warnings alone never block. `LoadFromJsonFile` is unchanged (it delegates).

## 5. The rules

Severities and exact predicates. Scalar rules mirror the existing
constructor checks one for one — same bounds, same strictness — so a file
that validates clean can never hit a constructor throw. Graph rules are
new. All comparisons are exact double comparisons with **no epsilon
slop**; strict-vs-inclusive choices below are deliberate and go into
PRECISION.md.

### Errors (block loading)

| Rule id | Predicate (violation) |
|---|---|
| `json-syntax` | `JsonException` during deserialize; message carries line + byte position. Also the empty/null document. |
| `name-missing` | `name` absent, empty, or whitespace. |
| `name-duplicate` | Same name appears twice anywhere (ordinal comparison, as today). |
| `root-has-orbit` | Root body carries `orbit`. |
| `child-missing-orbit` | Non-root body lacks `orbit`. |
| `mu-invalid` | `mu` non-finite or ≤ 0 (note in message: JSON `1e400` parses to Infinity). |
| `radius-invalid` | `radius` non-finite or ≤ 0. |
| `orbit-domain` | Elements outside `OrbitalElements.Validate`'s domain: any member non-finite; e < 0; the parabolic band \|e − 1\| < 1e-9 (PRECISION.md §11); a-sign inconsistent with regime (e < 1 needs a > 0, e > 1 needs a < 0). μ is inherited from the parent, so its check is subsumed by `mu-invalid` on the parent. |
| `body-orbit-open` | e > 1 on a *body*. Bodies are permanent members of a patched-conics hierarchy and must be on closed orbits; only vessels may fly hyperbolic. |
| `periapsis-below-surface` | a(1 − e) ≤ parent `radius`. Inclusive: a grazing periapsis touches the surface. |
| `child-outside-soi` | a(1 + e) > parent's Laplace SOI (strict: touching the boundary is already meaningless, but exactly-at is left to the warning below to avoid a knife-edge error). |
| `atmosphere-invalid` | `seaLevelDensity`, `scaleHeight`, or `topAltitude` non-finite or ≤ 0. |
| `rotation-invalid` | `period` zero or non-finite; `epochAngle`/`epoch` non-finite; `axis` present with \|‖axis‖ − 1\| > 1e-9 (message says: normalize it, or omit for the +Y default). No silent normalization. |
| `terrain-invalid` | `amplitude` non-finite or ≤ 0; `featureScale` non-finite, ≤ 0, or > π; `octaves` outside [1, 12]; the 2^(octaves−1)/featureScale ≥ 2^24 frequency guard; `amplitude` ≥ atmosphere `topAltitude`. |
| `sea-level-invalid` | `seaLevel` non-finite, ≤ −radius, or ≥ atmosphere `topAltitude`. Its own rule id — a sea-level mistake must not read as a terrain problem. |
| `physics-altitude-invalid` | Explicit `physicsAltitude` non-finite or ≤ 0; below the atmosphere top (could never fire); or exit radius ≥ the body's SOI (nothing could return to rails) — the last two mirror the round-7 review fixes. |
| `body-null` **— Amendment (adversarial review wf_84063d2e, 2026-08-02)** | A `children[]` element is a JSON `null` instead of a body object. Path is the parent's path + `/(null)`; the walk reports and does **not** recurse into it. Added because System.Text.Json materialises a null array element as a null DTO regardless of the non-nullable element annotation, so without this row the walk dereferenced it and `Validate` threw `NullReferenceException` — breaking ratified decision 5 ("Validate never throws") and acceptance (e). |

### Warnings (load proceeds)

| Rule id | Predicate (suspicion) |
|---|---|
| `periapsis-in-atmosphere` | a(1 − e) ≤ parent radius + atmosphere top. Bodies on rails ignore drag, so this simulates fine — but an author almost certainly did not mean a moon skimming through air. |
| `soi-exceeds-parent` | a(1 + e) + child SOI > parent SOI: the child's own sphere of influence pokes out of its parent's at apoapsis, and vessels near that edge get ambiguous handoffs. |
| `sibling-soi-overlap` | For two children of one parent, the radial annuli [a(1−e) − SOI, a(1+e) + SOI] intersect. Deliberately conservative (radial only, ignores phasing and inclination): it can warn on systems that never actually collide influence spheres, which is exactly the right bias for an authoring lint. |

**Cascade suppression:** a graph rule whose inputs are already reported
invalid is skipped for that body — a moon with `orbit-domain` errors gets
no `child-outside-soi` verdict, and a parent with `mu-invalid` suppresses
SOI-dependent rules for its subtree. One mistake produces one report
line, not an avalanche of derived nonsense.

Every message follows one shape:
`ERROR <path> — <what, with the numbers> ; <the constraint> [<rule-id>]`.

## 6. Orbit visibility — `FlightOrbitContext` (Demo.Common)

The **local-context rule** (ruled, decision 2): a flight scene draws

1. the controlled vessel's conic — rails elements as today, or the conic
   recovered via `OrbitalMechanics.FromStateVectors` in physics mode,
2. the current SOI parent's own orbit, when the parent is not the root,
3. every orbit in `parent.Children`.

The set re-derives whenever `vessel.Parent` changes (SOI transitions,
including engine-managed automatic ones), and one ImGui checkbox masters
the whole overlay. Hyperbolic sampling stays capped at the parent's
`SoiRadius` exactly as Demo.Phase4 does today.

```csharp
// Demo.Common/FlightOrbitContext.cs — file-linked, internal.
/// <summary>Which orbits a flight scene shows: the local-context rule
/// (Phase 11). Pure selection over the loaded hierarchy; sampling and
/// drawing stay with the caller.</summary>
internal static class FlightOrbitContext
{
    /// <summary>The bodies whose orbits are in context for a vessel
    /// currently parented to <paramref name="parent"/>: the parent
    /// itself when it has an orbit, then its children, document order.
    /// The vessel's own conic is the caller's (it already derives it).</summary>
    public static IReadOnlyList<CelestialBody> BodiesInContext(
        CelestialBody parent);
}
```

Only Demo.Phase11 adopts it this round (ruled, decision 4); retrofitting
Phase 4/7/8/9b is a future round.

## 7. Display fields — `SystemDisplay` (Demo.Common)

Phase 2's private `SystemVisuals.LoadTexturePaths` is promoted into a
shared parser and extended with one field. Demo-side JSON schema, per
body, both optional:

```jsonc
{ "name": "Luna",
  "texture": "textures/luna.png",   // existing (Phase 6 round 5)
  "tint": [0.8, 0.78, 0.72],        // NEW: linear RGB 0–1
  ... }
```

`tint` is the body's flat material color *and* its orbit-line color —
one field, no per-use variants until a demo actually needs them. Bodies
without a tint keep today's defaults (generic gray body, gray line).

```csharp
// Demo.Common/SystemDisplay.cs — file-linked, internal.
/// <summary>Per-body display fields from a system definition. The sim
/// loader ignores these by design; this is the demo-side reader.</summary>
internal sealed record BodyDisplay(string? TexturePath, Vector3? Tint);

internal static class SystemDisplay
{
    /// <summary>Reads display fields for every body in the file, keyed
    /// by body name. Tolerant: missing fields, unknown bodies, and a
    /// file that fails sim-side validation all yield whatever display
    /// data is syntactically present (the report panel handles errors;
    /// display should not double-report them).</summary>
    public static IReadOnlyDictionary<string, BodyDisplay> Load(string jsonPath);
}
```

Demo.Phase2 switches to the shared parser and its private copy is
deleted — the one consolidation refactor in this phase, and the only
change to an existing demo.

## 8. Demo.Phase11 — the authoring sandbox

- Ships **its own editable** `system.json` (a copy of Helios with tints
  added — deliberately *not* Content-linked to Phase 2's file, since the
  point is editing it) and a `system-broken.json` that trips **every
  error rule at least once plus at least one warning**.
- **R** reloads the current file from disk; **B** toggles between the
  two files. An ImGui panel shows the report: errors red, warnings
  yellow, a green "system definition valid (N bodies)" line when clean.
  A broken file keeps the previous valid scene up with the report
  overlaid — the author fixes and reloads.
- When valid: bodies render as tinted spheres with name labels, a rails
  vessel orbits Luna on an ellipse whose apoapsis exits Luna's SOI, and
  the local-context orbit overlay (§6) is on. Warping through the SOI
  exit shows the context re-derive from {Luna, siblings, vessel} to
  {Terra's children, vessel} with no keypress.
- Fly camera and warp controls as in every demo. No file watcher, no
  editing UI — a reload key is the whole authoring loop.

## 9. What does NOT change

- `Engine.Core`, `Engine.Rendering`, `Engine.Platform`: untouched.
- Save schema stays **v6** — no sim state is added.
- No public signature changes anywhere; Engine.Sim's additions are the
  two records, the enum, and `StarSystem.Validate`.
- The sim-side loader still ignores `texture`/`tint` (pinned test
  unchanged) — unknown fields must stay legal or display fields would
  become sim schema.
- `OrbitalElements.Validate` and all constructor checks keep their exact
  behavior for direct construction.

## 10. Acceptance criteria

- (a) **Per-rule pins:** for every rule id in §5, a minimal JSON file
  trips exactly that rule; the issue carries the body path, the
  offending value, and the rule id.
- (b) **Aggregation:** one file with ≥ 5 distinct errors across
  different bodies reports all of them in a single `Validate` report and
  a single `LoadFromJson` exception message.
- (c) **Clean corpus:** both existing repo `system.json` files (Phase 2,
  Phase 9b) validate with zero errors and zero warnings. If a warning
  fires on either, that is surfaced to Noah before the rule or the file
  is touched (decision 11).
- (d) **Warnings never block:** a warnings-only file loads and the
  loaded hierarchy is identical to the pre-Phase-11 loader's output.
- (e) **Loader/validator agreement:** `LoadFromJson` throws iff
  `Validate` reports ≥ 1 error, and its message contains every error
  line verbatim.
- (f) **SOI single source:** the validator's SOI values equal
  `CelestialBody.SoiRadius` bit-for-bit for every body of a loaded
  system.
- (g) **Display parser:** tints/textures read back exactly; absent
  fields yield null; names not in the system are ignored; a file with
  sim-side errors still yields its syntactically-present display data.
- (h) **Regression:** all 508 existing tests stay green, including the
  unknown-property pinning test.

PRECISION.md gains a §41 documenting the strictness choices: exact
double comparisons with no epsilon slop, the inclusive/strict choices in
§5 and why, the reused 1e-9 parabolic band, and the conservative radial
sibling-overlap predicate.

## 11. Out of scope — permanently, or until asked

- A scene/system *editor* of any kind (CLAUDE.md, permanent).
- Auto-fixing or normalizing author input (e.g. normalizing a non-unit
  spin axis): the validator reports, the author decides.
- Binary-star / multi-root systems: patched conics assume a single root;
  a true binary is a different conversation (handoff §5).
- Retrofitting the orbit overlay into Phase 4/7/8/9b (future round).
- Per-body display fields beyond `texture` and `tint` (labels already
  come from `name`; more fields wait for a demo that needs them).
- Schema/version stamping of system.json files.

## 12. What ships

1. `StarSystemValidator` (internal), `ValidationSeverity`,
   `ValidationIssue`, `SystemValidationReport`, `StarSystem.Validate`,
   the `LaplaceSoiRadius` extraction, and the stricter `LoadFromJson` —
   Engine.Sim.
2. `SystemDisplay` + `BodyDisplay` + `FlightOrbitContext` — Demo.Common;
   Phase 2 consuming `SystemDisplay`.
3. Demo.Phase11 with its two JSON files.
4. Tests per §10; PRECISION.md §41; ARCHITECTURE-NOTES entry;
   REVIEW-QUEUE entry.
5. One adversarial review in the ratified shape, fixes red-first with
   mutation verification, then the measured evidence artifact and
   Noah's UAT.

## 13. Decisions — ALL RATIFIED (Noah, 2026-08-02)

Decisions 1–4 were RULED by Noah during scoping (2026-08-02) and are
restated for the record; 5–12 were the contractor's leanings, **ratified
in full with the proposal the same day.** Flag before changing any of
them.

1. **(RULED)** Validation is always-on inside `LoadFromJson` — a
   behavior change to a completed-phase API, explicitly approved — and
   throws one exception listing ALL errors; a separate `Validate`
   returns the full report including warnings.
2. **(RULED)** Flight-side orbit visibility is the local-context rule:
   vessel + current SOI parent + that parent's children, re-derived on
   SOI change, one ImGui toggle.
3. **(RULED)** Display fields are parsed demo-side in Demo.Common; the
   sim stays pure and keeps ignoring them.
4. **(RULED)** The round ships a new authoring demo labeled
   **Phase 11 — system authoring**, with a deliberately-broken example
   file and a reload key; existing flight demos are not retrofitted
   this round.
5. `Validate` never throws: JSON syntax errors become a `json-syntax`
   issue with line/position, so the demo's report panel handles every
   failure mode through one code path.
6. The severity split of §5 as tabled — in particular: e > 1 on a body
   is an ERROR; periapsis-at-parent-radius is an ERROR (inclusive);
   apoapsis exactly at the SOI boundary is only the
   `soi-exceeds-parent` WARNING (strict error comparison), avoiding a
   knife-edge between error and legal.
7. `LoadFromJson`'s exception message carries error lines only, plus a
   warning-count pointer to `Validate` — warnings never appear as
   exception text.
8. `LaplaceSoiRadius` is **internal**, not public API surface.
9. A non-unit rotation axis is an ERROR with a "normalize or omit"
   message; the loader never silently normalizes author input.
10. All rule comparisons are exact double comparisons with no epsilon
    tolerance, documented in PRECISION.md §41.
11. If a new warning fires on either existing repo system.json, the
    finding goes to Noah before either the rule or the file changes.
12. Demo.Phase11 owns editable copies of its JSON files rather than
    Content-linking Phase 2's, accepting the duplication because
    editability is the demo's entire point.
