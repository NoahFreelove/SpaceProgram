# PROPOSAL — Phase 13a interface addendum (mutable bodies, craters, impacts)

Written 2026-08-02 at commit `c951aaf`. Contractor proposal under the
ratified architect specification `docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md`
(hereafter "the spec"). This addendum pins only what the spec leaves
unpinned for sub-phase 13a, plus two staleness corrections. It does not
touch any §0/§1/§22 ruling.

**Status of the veto window: CLOSED — RATIFIED 2026-08-02.** Noah
ratified A1–A13 in-session ("The spec looks fine"), no vetoes.
Post-ratification decisions accumulate in the REVIEW-QUEUE entry.

---

## 1. 13a scope recap (spec §18)

`BodyStateController` + `Generation`, craters, `AddCrater` /
`SetAtmosphere` / `SetMass` with the μ cascade, save-format bump (bodies
only), impactor as a heavy `Vessel` on existing machinery. **No n-body,
no debris, no transactions.** Demo: fly an asteroid into Terra, watch
the crater appear, land in it.

## 2. Staleness corrections (facts verified against the repo)

- **Save version.** The spec (§4, §15, §22.16) is written against v4 as
  current and proposes v5. The repo is at **v6** (Phase 10 attitude
  package; literal at `SaveGame.cs:67-72`, rejection at `:87-88`).
  Phase 13's bump is therefore **v6 → v7**, preserving §22.16's full
  substance: v7 rejects v6, no migration. → decision A1.
- **PRECISION numbering.** The spec's §16 reserves §42–§48, but Phase 12
  already occupies §42. Phase 13 entries start at **§43**; the spec's
  §16 mapping shifts by +1. → decision A2.
- **Test baseline.** The spec's §17/§19(x) say "508+"; the measured
  baseline at `c951aaf` is **653 green** (Core 82, Sim 373+2 skipped
  generators, Rendering 118, Platform 80). The acceptance floor is 653.

## 3. Proposed public surface

### 3.1 `Crater` and its profile (new, Engine.Sim)

The record is the spec's §6 verbatim; the profile function is the part
the spec leaves open ("a smooth radial function") and is pinned here:

```csharp
/// <summary>An analytic crater term composed onto a body's height
/// function (spec §6). Deterministic and pure; the drawn ground and the
/// physics ground read the same composition by construction.</summary>
public readonly record struct Crater(
    Vec3d BodyFixedDirection,   // unit, center of the crater
    double RadiusMeters,        // rim-to-rim / 2, along the surface
    double DepthMeters,         // floor below the undisturbed datum
    double RimHeightMeters);    // raised rim above the datum
```

Profile (decision A3): with `θ = Atan2(|u×v|, u·v)` between the sample
direction and `BodyFixedDirection` (numerically stable at small angles),
arc distance `s = θ · body.Radius`, normalized `x = s / RadiusMeters`,
smoothstep `S(t) = t²(3−2t)`, and rim-crest constant `c = 0.6`:

```
x ∈ [0, c):  f(x) = −Depth + (Depth + Rim) · S(x/c)      // bowl → crest
x ∈ [c, 1):  f(x) = Rim · (1 − S((x−c)/(1−c)))           // crest → datum
x ≥ 1:       f(x) = 0                                     // exactly zero
```

C¹ everywhere (zero slope at center, crest, and rim edge), exactly zero
at and beyond `RadiusMeters`, so composition is local and
order-independent outside overlap (spec §6). Inside overlap, list order
is composition order and is saved. Full derivation lands in PRECISION
§43 with a stdlib reference generator in `tools/`.

`SurfaceRadiusAt` becomes (decision A5):

```
solid = Radius + (Terrain?.HeightAt(dir) ?? 0) + Σ CraterProfile(craters[i], dir)
return SeaLevelAltitude is { } sea ? Max(solid, Radius + sea) : solid
```

i.e. the sea-level clamp applies **after** crater composition — a bowl
dug below sea level floods to sea level. `HasElevatedSurface` becomes
true whenever `Craters.Count > 0` (decision A6), so the touchdown
fast-path in `SimulationModeController.StepBy` engages automatically.

Cap (decision A4): `MaxCratersPerBody = 64`. When an add would exceed
it, the crater with the smallest `RadiusMeters` is dropped (the incoming
one, if it is smallest); ties broken by insertion order, oldest dropped
first. Deterministic, documented in PRECISION §43.

### 3.2 `CelestialBody` — the authorized Invariant-9 change

Mirrors the `Vessel` precedent (`get; private set;` + `internal`
mutators, `Vessel.cs:21-28`). Exactly four mutators and one new
property in 13a (decision A7); everything else stays immutable:

```csharp
public double GravitationalParameter { get; private set; }
public OrbitalElements? Orbit { get; private set; }        // μ-cascade re-derivation
public AtmosphereModel? Atmosphere { get; private set; }
public double SoiRadius { get; private set; }              // recomputed on μ change
public IReadOnlyList<Crater> Craters { get; }              // new; ordered, saved

internal void SetGravitationalParameterInternal(double mu);
internal void SetOrbitInternal(in OrbitalElements elements);
internal void SetAtmosphereInternal(AtmosphereModel? atmosphere);
internal void AddCraterInternal(in Crater crater);         // enforces the cap
```

`AtmosphereSpecies` stays get-only. `SetAtmosphereInternal` clears it to
null (decision A8): species are system-definition data describing the
authored load-time composition (Phase 12 decision 11); they cannot
describe a runtime-replaced atmosphere.

### 3.3 `BodyStateController` — the 13a subset (new, Engine.Sim)

Constructor exactly as ruled in spec §5.1. 13a ships the subset its
demo and acceptance tests require (Invariant 10); the rest of §5.1
arrives with 13b/13c:

```csharp
/// <summary>Invariant 7's second chokepoint (spec §0.2): the ONLY
/// mutator of celestial-body state. May call into
/// SimulationModeController; the reverse is forbidden.</summary>
public sealed class BodyStateController
{
    public BodyStateController(StarSystem system, SimClock clock,
                               SimulationModeController vessels, ulong masterSeed);

    /// <summary>Monotonic; bumped by every successful mutation.
    /// Derived caches key on this (spec §13). Saved and restored.</summary>
    public long Generation { get; }

    /// <summary>Stored and saved from 13a; substreams first drawn in 13b
    /// (spec §0.4).</summary>
    public ulong MasterSeed { get; }

    public void AddCrater(CelestialBody body, in Crater crater);
    public void SetAtmosphere(CelestialBody body, AtmosphereModel? atmosphere);
    public void SetMass(CelestialBody body, double gravitationalParameter);
}
```

Deferred from spec §5.1 to 13b/13c: `BeginTransaction`/`Commit`,
`PromoteToNBody`/`ResolveWindow`, and all four events — including
`BodyImpact` (decision A9, rationale next).

### 3.4 Impact reporting — where it lives in 13a (decision A9)

In 13a the impactor is a `Vessel`, so the impact IS a touchdown, and
touchdown lives in `SimulationModeController` — which is forbidden from
calling into `BodyStateController` (spec §0.2's one-way rule). Raising
`BodyStateController.BodyImpact` from the touchdown path would invert
the ruled call direction (an event invocation is a call), and routing it
through a subscription creates reentrancy into body mutation mid-`StepBy`.

Proposed instead: **`SimulationModeController` gains one public event**
(an Invariant-9 *additive* change to a completed-phase interface —
explicitly asking, per spec §0.2 "every other completed-phase interface
still requires asking"):

```csharp
public readonly record struct TouchdownEventArgs(
    Vessel Vessel, CelestialBody Body, Vec3d BodyFixedDirection,
    double TouchdownSpeed, double VesselMassKg, SimTime Tick);

/// <summary>Raised on every LANDED transition with the physics numbers
/// attached. The engine never decides consequences (spec §2).</summary>
public event Action<TouchdownEventArgs>? Touchdown;
```

The demo (game-side) subscribes, computes a crater via `CraterScaling`
(§3.5), and calls `BodyStateController.AddCrater` — game policy, engine
numbers, call direction intact. `BodyImpact` arrives in 13b where
engine-internal impact sources (debris) genuinely originate inside
`BodyStateController`'s own machinery.

### 3.5 `CraterScaling` (new, Engine.Sim) — decision A11

The spec sizes no craters. Engine-side pure helper, game decides
whether to call it:

```csharp
/// <summary>Gravity-regime impact scaling: crater radius ∝ E^(1/4).
/// Order-of-magnitude physics deliberately tuned for legibility, not a
/// research code; constants and provenance in PRECISION §43.</summary>
public static class CraterScaling
{
    public static Crater FromImpact(in Vec3d bodyFixedDirection,
        double impactorMassKg, double impactSpeed, double surfaceGravity);
}
```

Proposed shape: `R = K · (E/g)^(1/4)` with `E = ½mv²`, depth = `R/5`,
rim = depth/4, `K` a named constant chosen so a 2.5e15 kg impactor at
18 km/s (the spec §14 example) yields a crater in the tens-of-km class.
Exact constants pinned in PRECISION §43 with the reference generator.

### 3.6 `SetMass` semantics — the 13a μ cascade (decision A10)

Spec §5.2 recipe, subsetted. On `SetMass(B, μ')`:

1. Validate μ' finite and > 0. Capture parent-relative state vectors of
   every direct child of B and every vessel whose SOI parent is B, at
   the current tick (state vectors are the invariant, spec §22.7).
2. **Refusal checks, before anything is applied (atomic):** if the
   recomputed SOI radii would change any body's or any rails/physics
   vessel's SOI *membership*, or would violate the constructor's
   physics-altitude/SOI semantic checks (`CelestialBody.cs:98-109`),
   throw `InvalidOperationException` — body reparenting is spec §8.3
   and ships with 13b transactions. Nothing mutates on refusal.
3. Apply μ'. Re-derive B's `SoiRadius` and each child's elements via
   `FromStateVectors` under μ', then each child's `SoiRadius` — all
   through `LaplaceSoiRadius` so acceptance (d) is bit-exact by
   construction.
4. Vessels around B: keep state vectors; rails vessels get re-derived
   elements through the existing `SimulationModeController` public
   surface; physics vessels are untouched (state vectors already
   authoritative); LANDED vessels are body-fixed and unaffected.
5. Bump `Generation`; trigger re-prediction (§3.7).

Continuity pin: every affected child's and vessel's absolute state at
the mutation tick is continuous to 1e-12 relative (acceptance (c)).

### 3.7 Cache invalidation surface in 13a (decision A12)

- **Orbit-line caches** are caller-side, keyed today on
  `OrbitalElements` value equality (e.g. `Phase9bApp.cs:343`); a μ
  cascade changes the elements struct, so they self-invalidate. Demo
  display data additionally re-reads on `Generation` change (spec §13
  table, last row). No engine-side sampler cache exists or is added.
- **LOD patches**: two additive changes (Invariant-9 ask):
  `LodSphereGeometry.PatchesIntersecting(in Vec3d centerBodyFixed,
  double angularRadius) → IReadOnlyList<LodPatchId>` (pure query;
  crater extent is `RadiusMeters / body.Radius` radians) and an
  invalidation hook on `LodSphereRenderer` to drop cached GL buffers
  for those ids. Rendering stays Sim-free: the demo mediates, passing
  the crater's extent when it calls `AddCrater`. The LOD error metric's
  `heightAmplitude` must account for live crater depth/rim — wiring
  detail for the plan.
- **Predictions**: one additive `SimulationModeController` method
  (Invariant-9 ask): `public void RepredictForBodyChange(CelestialBody
  body)` — cancels and reschedules transition events for every vessel
  whose prediction assumed B's old μ (the existing
  cancel-then-recompute path, `SimulationModeController.cs:519-554`,
  made reachable for body mutations). Called by `BodyStateController`
  in cascade step 5 — direction BSC → SMC, as ruled.

### 3.8 Save v7 (decision A1)

Additions over v6, all bodies-only per spec §18: top-level `Generation`
+ `MasterSeed`; per-body `Craters[]` (ordered list of the four-double
record). Runtime-changed μ and atmosphere already round-trip through
the existing `BodyDto` fields. `AtmosphereSpecies` stays null after
load (Phase 12 decision 11, unchanged). Version literal 7; `!= 7`
rejected, no migration. Byte-identical round-trip acceptance extends to
saves containing craters and a bumped generation.

### 3.9 Validator — no changes in 13a (decision A13)

Craters and runtime mutations are save-state, not authoring input;
`system.json` and its schema are untouched. The spec's new rule ids
(`nbody-*`, `event-*`) belong to 13c/13d. The 21-error/6-warning corpus
facts stay exactly as they are.

## 4. What 13a explicitly does not ship

Deferred to their spec'd sub-phases, restated to keep Invariant 10
auditable: transactions and body add/remove (13b — `StarSystem` gains
its internal add/remove mutators then, none in 13a), orphaning (13b),
debris (13b), all `BodyStateController` events (13b+), the n-body
window and Hill-radius SOI (13c), `events.json` and its vocabulary
(13d), black holes/intruders (13d).

## 5. Acceptance mapping (spec §19, 13a rows)

| Pin | Test shape |
|---|---|
| (a) | `HeightAt`/`SurfaceRadiusAt` with craters: bit-identical across runs and across save→load, including an overlapping-crater ordering case |
| (b) | Patch vertices from `LodSphereGeometry` with the crater height function vs `SurfaceRadiusAt`: equal at every LOD depth (vertices sample the function directly); landed-vessel radius vs drawn vertex radius within 1 mm |
| (c) | `SetMass` on a parent with children + orbiting vessels: absolute states at the tick continuous to 1e-12 relative |
| (d) | Post-`SetMass` `SoiRadius` == `LaplaceSoiRadius(new values)` bit-for-bit |
| (e) | Counting fake caches keyed on `Generation` + `PatchesIntersecting` counts: exactly the affected entries invalidate — pinned by count |
| (f) | No mutations → 100-year propagation bit-identical to the Phase 12 pins (existing tests are the oracle; one explicit new pin) |
| (x) | 653-test baseline stays green |
| (y) | `grep float src/Engine.Sim` returns nothing |

Every mutator also gets refusal-path tests (atomicity: failed `SetMass`
leaves the system bit-identical — the 13b transaction pin (g), applied
early to the one mutator that can refuse).

## 6. PRECISION entries for 13a

- **§43** Crater profile + composition ordering + cap-drop rule +
  `CraterScaling` constants and provenance.
- **§44** μ cascade: state-vectors-invariant recipe, refusal predicate,
  continuity bound, `SoiRadius` recomputation.
- **§45** Save v7: field additions, version-rejection precedent chain
  (v1→v2, v4, v6, v7).

## 7. Demo.Phase13a

Loads the Phase 11 system, spawns a massive impactor vessel on a
collision trajectory with Terra (existing PHYSICS machinery — spec §4:
"you can fly one into Terra today"), subscribes to `Touchdown`, applies
`CraterScaling` → `AddCrater`, and lets you fly down and land in the
crater. ImGui panel: `Generation`, crater list, live `SoiRadius`,
touchdown numbers. Keys follow the Demo.Phase11 house style.

## 8. Decisions for ratify-or-veto

- **A1** Save bump is v6 → v7 (spec's v4/v5 references were stale);
  §22.16's substance (reject older, no migration) preserved verbatim.
- **A2** PRECISION numbering starts at §43; spec §16 mapping shifts +1.
- **A3** Crater profile: piecewise smoothstep, crest at x = 0.6, C¹,
  exactly zero at rim radius; arc metric `θ·Radius` with
  `θ = Atan2(|u×v|, u·v)`.
- **A4** Cap 64/body; drop smallest radius, ties oldest-first.
- **A5** Sea-level clamp applies after crater composition (bowls flood).
- **A6** `HasElevatedSurface` includes craters.
- **A7** `CelestialBody` mutability is exactly: μ, `Orbit`,
  `Atmosphere`, `SoiRadius` (private set) + `Craters` (new) + four
  internal mutators. Nothing else.
- **A8** `SetAtmosphere` nulls `AtmosphereSpecies` and re-runs the
  constructor's atmosphere validations, refusing atomically.
- **A9** `BodyImpact` deferred to 13b; 13a impact reporting is a new
  public `Touchdown` event on `SimulationModeController`
  (Invariant-9 additive ask).
- **A10** `SetMass` refuses (atomic throw) any change that would alter
  SOI membership — body reparenting stays in 13b.
- **A11** `CraterScaling.FromImpact` engine-side pure helper,
  gravity-regime `(E/g)^(1/4)`, constants in PRECISION §43.
- **A12** Invariant-9 additive asks for invalidation:
  `LodSphereGeometry.PatchesIntersecting`, a `LodSphereRenderer`
  patch-drop hook, `SimulationModeController.RepredictForBodyChange`.
- **A13** No validator or `system.json` schema changes in 13a.
