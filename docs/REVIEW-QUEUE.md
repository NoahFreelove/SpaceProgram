# REVIEW-QUEUE — handoffs and historical decisions

## Roadmap completion — 2026-10-04

Noah delegated the remaining implementation/interface decisions and waived the
visual gate while away. Landing supports, finite-size ground contact, hard-landing
damage, pressure-dependent engines, first mission objectives and saved debrief
are implemented. There is no pending approval for this bounded slice.
See [completed roadmap](PLAN-FLIGHT-SANDBOX-AND-PARTS.md),
[interface decisions](DESIGN-LANDING-AND-MISSION.md) and
[validation/CPU report](performance/2026-10-04-MISSION-REPORT.md).
Earlier handoffs below are historical; their pending visual labels do not block
this delegated completion. Minimum-hardware/GPU profiling remains unclaimed.

## Radial construction handoff — 2026-10-03

Noah approved [the radial interfaces](PROPOSAL-RADIAL-CONSTRUCTION.md).
Game.Craft, symmetric two/four boosters, explicit engine feeds, grouped radial
then axial staging and blueprint v2/sandbox v3 migration are implemented.
A modeling subagent added radial separator brackets across all five sizes.
Headless acceptance covers isolated fuel, mixed engine efficiencies, symmetry,
conservation, exact 1×/100× burn grouping, migration and failed-plan preservation.
Graphical/minimum-hardware acceptance is still open; no engine public API or
engine save version change was needed. Final Release build is clean; 1,178
tests pass with three existing generators skipped. The expanded --verify check
passes both cuts and reloads. See the updated roadmap for controls.

## Current handoff — 2026-10-03

Noah confirmed the unified sandbox works after the startup geometry fix and
approved construction/staging, including delegated part modeling. The axial
one-/two-stage builder, reserved stage fuel, aggregate mass properties,
separation and blueprint/flight persistence are implemented. Procedural models
replace cubes for the supported parts. No engine public interfaces changed.
See [roadmap and acceptance](PLAN-FLIGHT-SANDBOX-AND-PARTS.md) and
[design limits](DESIGN-SANDBOX-CONSTRUCTION.md). Release solution build is clean; 1,167 tests pass, three existing reference
generators are skipped, and the expanded sandbox verification passes.
New visual acceptance is pending;
the implementation environment cannot connect to Wayland.

The prior performance handoff was approved on 2026-10-02. Its 33 CPU captures
remain valid evidence for that work, not graphical/hardware acceptance for
these new models. See [the performance report](performance/2026-10-01-FINAL-PERFORMANCE-REPORT.md).

## Previous handoff — 2026-09-30

Noah accepted the Phase13c visual/hazard work (committed as `b346cdd`) and
approved the Phase13d interface proposal, including save v10. Phase13d is now
implemented with authored events, atomic effects, disk conversion, intruder
windows and the runnable demo. See [EVENT-AUTHORING.md](EVENT-AUTHORING.md)
for controls, schemas and reproducible checks. Interactive acceptance remains
Noah's; no additional interface approval is pending. The Release suite passes
1,104 tests (three evidence generators skipped). One active window and
game-owned damage remain the agreed limits. Regression captures retain
>50 ms spikes; full performance acceptance is still open.


2026-10-01 control feedback: `/` resets warp; HUD explains limits. Reproduced
long-burn depletion pause at 299.98 s and added a demo-owned dry-mass/fuel
cutoff. Coast, burn and interception/landing now continue through aftermath;
mid-burn reload preserves cutoff. Release: 1,109 passed, three skipped.


## Phase 13b follow-up — execution record (2026-09-30)

Noah authorized execution of the remaining roadmap and reasonable
acceptance assumptions. The original 13b implementation and subsequent
review fixes have been checked with the Release suite; this is a new
technical verification, not an invented historical UAT verdict.

- Original acceptance coverage: transaction atomicity (`BodyTransactionTests`),
  conservation (`DisruptionPlannerTests`), swept collision/impulse
  (`DebrisCollisionTests`), orphan continuity (`OrphaningTests`), exact-tick
  warp (`DebrisWarpRuleTests`), and cap-sized save/determinism
  (`DebrisSpawnTests` and `Phase5Tests`). Numerical records remain §46–§48.
- Follow-up: reusable broadphase scratch, explicit conservative band
  rebuilding, diagnostic work counters, low/high render quality,
  countdown/burn controls, saved countdown state, and cosmetic effects.
  New behavior and limitations are documented in PRECISION §49.
- Correctness: **1,011 passed, 3 skipped generators** in Release. Fixed-input
  ring/meteor/aftermath saves remained byte-identical after scratch reuse.
  New tests cover band maintenance, event timing after reload, and
  graphics-independent disruption outcomes. A regression also verifies
  that releasing thrust restores managed coast without further mass loss.
- Performance evidence and commands are maintained in
  `docs/PLAN-PERFORMANCE-AND-SPECTACLE.md`; raw captures live in
  `docs/performance/`. Short smoke captures are not performance acceptance.
- The renderer's original constructor keeps its old defaults. Phase13b's
  low setting uses a scaled scene with native UI; high retains native
  scene resolution and 4x MSAA. Simulation saves remain v8.

**13c interfaces approved (Noah, 2026-09-30):** Phase 13 specification §23 contains the
concrete 13c API proposal and the proposed one-active-window restriction.
Noah explicitly approved both interfaces and one active window first. Its external
solver prototype passes analytic, request-partition, and checkpoint
checks. Production 13c is now implemented with full-field coupling,
continuous contact, save v9, collision demo, and measured CPU costs.
Release verification: **1,053 passed, 3 skipped generators, zero failures**.
Collision energy drift is 1.47e-14; the 2,048-particle test resumes exactly
after reload. Warm debris allocation dropped 99.4% through staging reuse.
Noah's interactive acceptance is still open; run
`dotnet run -c Release --project demos/Demo.Phase13c`.

**13d interface review:** the concrete proposal is
[PROPOSAL-PHASE-13D-INTERFACES.md](PROPOSAL-PHASE-13D-INTERFACES.md).
It defines scenario installation/runtime, trigger timing and persistence,
transactional disk consumption, fixed effect composition, tidal readout,
and save v10. Noah approved these interfaces on 2026-09-30. Implementation,
automated verification and a runnable demo now exist; see the current handoff.

**13c visual feedback follow-up:** Noah liked the crater but found the
particles weak and the orbit change unclear. Ranger is the green spacecraft,
not a moon; a regression confirms its orbit is perturbed and B is consumed.
The demo now overlays the original and osculating orbit, reports displacement
and apsides, and returns requested warp to 1× at impact. Cosmetic ejecta uses
2,048 dust points, 256 embers, 48 streaks, a surface ring and a fading flash.
Particle billboards now have soft circular alpha rather than square edges.
This changes presentation, not the collision outcome or physical population.

**Configurable visuals:** Demo.Phase13c now exposes presets and independent
effect toggles, density/brightness, render scale, MSAA, and orbit lines.
Preferences live in phase13c-visuals.json, separate from simulation saves;
writes are debounced and bounded values enforced on load. Lightweight sun
glare and optional lens ghosts use nine star-disk samples against body
spheres for eclipse visibility; terrain silhouettes are not sampled.
Bloom, atmospheric scattering and black-hole distortion remain unimplemented.
Follow-up verification (2026-09-30): normal Release build and full VSTest
suite now pass (1,055 passed, three evidence generators skipped). Live GL
sun/impact snapshots render without GL errors; user reports all quality
settings render fine. Visual tuning still awaits user feedback.

**Resolution/brightness correction:** the live particle regression reproduced
76 vs 38 output-pixel footprints and 3.9987× integrated brightness at half vs
full scene resolution. Using output viewport dimensions fixes this to 38 vs
38 pixels and a 0.9999 ratio. Small particles can still differ from raster
sampling. Independent particle/impact, glare and flare brightness controls
span 0–6; legacy particle brightness is preserved. The sun halo now scales
with its apparent disk size; a sun-view button makes it inspectable. Lens
ghosts also respond to visible impact flashes. No new simulation work or
post-processing pipeline is involved.

**Camera glare / eclipse feedback:** replaced nine-point sun visibility with
continuous angular-disk overlap after reproducing a false total eclipse in a
regression (exposed annulus returned zero). Sun camera glare is no longer
world-depth clipped. Impact camera glare adds a broad smooth halo, white core
and horizontal streak independent of lens ghosts and particle brightness;
its source is blocked by intervening body spheres. Settings default to enabled,
brightness 2, range 0–6, with a 12-s simulated-time envelope. Multiple occultors
use independent-coverage approximation; terrain is not sampled.
Release suite: 1,059 passed, three evidence generators skipped. Impact,
partial-eclipse and total-eclipse captures render without GL errors; manual
visual inspection confirms partial light retained and total light removed.
User acceptance of the new appearance remains pending.

**Glare angle follow-up:** Noah accepted the brightness and requested smooth
angular fading. Added view-wide smooth falloff with an offscreen tail and
surface-angle falloff before the impact crosses the horizon; other bodies
occlude a finite flash disk. Two regressions failed on the old plateau/binary
behavior and now pass. Release suite: 1,061 passed, three skipped. Peak
brightness is preserved; acceptance of the fade remains pending.

**Physical impact hazards:** Noah approved the bounded hazard/cosmetic split.
Demo.Phase13c now ejects 64 real rocks, with mass reserved from the merger,
recoil, existing ship/surface contacts, and always-on cyan hazard markers.
H sets up a ship intercept; the demo pauses and reports speed on contact.
No pairwise debris collision, damage policy, or new engine API was added.
Hazard-phase warp is deliberately 1×. Regression coverage verifies spawn
locality, mass/momentum, save/load, a consumed rock on ship hit and eventual
surface removal. Release: 1,064 passed / three skipped. A GL capture confirms
hazard markers survive disabled cosmetics. Interactive acceptance pending.

## Phase 13a — mutable bodies, craters & impacts — UAT PASS (Noah, 2026-08-03)

**UAT verdict (Noah, 2026-08-03): PASS, with three notes.** With it,
post-ratification decisions 1–18 below stand RATIFIED and the veto
window is closed. Flag before changing any of them. The two open
questions (pin (c) continuity wording; crater-vs-body bounds) remain
open — no code shipped either way.

Noah's UAT notes, triaged:
1. *"At one point we need to implement debris and particles"* — 13b's
   ruled scope (spec §9/§18); next by the ruled build order.
2. *"FPS drops heavily when zoomed near the planet"* — investigated and
   patched post-PASS. Root cause: the demo passed a static 30 km
   `heightAmplitude` to the LOD error metric, which subtracts that bound
   from EVERY patch's camera distance — pinning tessellation at ~depth 13
   (budget-saturated) for any camera altitude under 30 km, while the
   actual crater relief is ~7.5 km. Demo constant corrected to 9 km
   (bounds the real relief; shrinks the pathological band ~3.3×,
   matching Phase 9b's behavior envelope). Engine mechanism is
   pre-existing (Phase 9b had the same metric with a 6 km band).
   Deferred to 13b as engine QoL, where debris/rings will need it
   anyway: spatially-localized amplitude (per-patch bound from actual
   composed relief instead of one global scalar) and a per-frame
   patch-build budget to cap camera-sweep churn.
3. *"Shouldn't the body that crashes into the planet break apart"* —
   deliberately out of 13a (addendum §1: no debris, no transactions);
   impactor fragmentation is 13b `disrupt`/`SpawnDebris` machinery and
   is carried into the 13b interface addendum as a demo requirement.

Phase 13a is sub-phase one of the architect-authored
Phase 13 spec (`docs/PROPOSAL-PHASE-13-PLANETARY-EVENTS.md`, RULED;
13a interfaces in `docs/PROPOSAL-PHASE-13A-INTERFACE-ADDENDUM.md`,
A1–A13 RATIFIED 2026-08-02).

The round was: architect scope ruling (Phase 13 spec confirmed,
CLAUDE.md amendment ratified verbatim, §0.1 decision box struck) → 13a
interface addendum, ratified → 11-task plan, each task gated by its own
review (7 fix rounds total, every fix mutation-verified) → whole-branch
review (opus) + ONE fix wave → ONE adversarial workflow in the ratified
shape (`wf_0b509b36-4f3`: 3 opus finders, sonnet refuter per finding,
refute-by-default, worktree-isolated, cap 10 with the one drop
hand-worked) → 6 distinct confirmed findings, ALL fixed red-first and
mutation-verified → measured evidence.

Evidence (measured, published):
<https://claude.ai/code/artifact/8fab94d0-d1d7-4fc0-9377-8c20918d92d9>

**742 tests green, 0 failed** (Core 82, Sim 458 + 3 skipped generators,
Rendering 122, Platform 80), up from 653 after Phase 12. Main is clean
at `f436e70`.

### What shipped

`BodyStateController` — Invariant 7's second chokepoint (spec §0.2, the
one-way BSC→SMC call rule): `Generation` counter, `MasterSeed` (stored,
never drawn in 13a), `AddCrater`, `SetAtmosphere`, and `SetMass` with an
**eight-check atomic refusal predicate** and the state-vectors-invariant
μ cascade (spec §5.2). `Crater` + C¹ piecewise-smoothstep profile
composed into `SurfaceRadiusAt` (THE surface — physics and rendering read
the same function), 64-crater cap with deterministic smallest-drop.
`CraterScaling` (gravity-regime `(E/g)^¼`). `Touchdown` event with full
physics args, raised post-step (handlers may safely mutate bodies).
LANDED vessels re-seat when a crater forms under them. Save v7 (craters,
Generation, MasterSeed; v6 rejected, no migration; craters validated on
load per the thruster precedent). Conservative LOD cap predicate +
counted patch invalidation. **Demo.Phase13a**: fly Bolide (2.5e15 kg)
into Terra, watch the crater appear, land in it (G teleports the player
near the bowl). PRECISION §43–§45.

### The headline numbers

- **Continuity measured, not asserted**: μ-cascade absolute-state error
  5.2e-17…4.5e-16 on moderate-e fixtures (pin 1e-12); the full envelope
  is measured and documented in §44 — holds to re-derived e≈0.9, degrades
  toward parabolic, position plateaus ~1e-13 (see open question 1).
- **The adversarial review's critical**: `SetMass` could produce a save
  that loads NEVER (child periapsis 909 090.909 m under a 1 000 000 m
  surface — accepted, saved, then `Load` throws). All three finders found
  it independently; the eighth refusal check now mirrors the validator's
  `periapsis-below-surface` ERROR rule exactly.
- **A test that could not fail, replaced**: acceptance (b)'s original
  automated check was an identity by construction (sabotaging
  `CraterProfile.Evaluate` left it green). The new cross-boundary pin
  (real `SurfaceRadiusAt` → LOD vertices, 3+ depths, landed vessel
  ≤ 1 mm) fails 5 tests under the same sabotage.
- **Bolide floated 5 970.9 m** above its own crater before the re-seat
  fix; its landed radius now bit-equals `SurfaceRadiusAt(direction)`.

### Post-ratification decisions — ratify or veto

1. **`Touchdown` delegate MODIFIED, not added.** A9 assumed no such
   event existed; Phase 7 already had `Action<Vessel>? Touchdown`. What
   shipped is the exact ratified surface (`Action<TouchdownEventArgs>`)
   on the existing member name — a source-breaking modification of a
   completed-phase interface. Timing unchanged (the old event already
   deferred post-step). Veto path: restore the old event and add a
   separately named rich one.
2. **`SaveGame.Save`/`Load` gained a required `BodyStateController`
   parameter; `LoadResult` gained `BodyController`** (A1-implied but
   never proposed as a signature; breaking for Phase 5 callers — all
   in-repo call sites migrated mechanically, no assertion weakened).
3. **CraterScaling K = 1.0e-1** — the plan's 1.0e-2 violated ratified
   A11 ("tens-of-km class": it gave 4.5 km); implementer caught it,
   corrected under the addendum's authority, both values in §43.
4. **A12 reshape**: `PatchesIntersecting → list` became the pure
   predicate `PatchIntersectsCap` + counted `InvalidatePatchesWithin`
   (same ask, testable count for pin (e)).
5. **SetAtmosphere can never raise a body's atmosphere top above its
   frozen `PhysicsAltitude`** (A8's ctor-revalidation consequence — a
   capability limit: atmospheres can thin or vanish, never thicken past
   the frozen boundary; needs your eyes as a stated limit, not a bug).
6. **Unconditional `PhysicsExitRadius < SoiRadius` at SetMass** —
   stricter than the ctor's explicit-only clause (a body cannot remember
   whether its altitude was authored; loud over-refusal chosen over
   silent corruption).
7. **Sibling-into-B excluded from the refusal predicate** — it is
   snapshot-decidable but is NOT a membership change (bodies never
   reparent until 13b §8.3); it is the overlap condition Phase 11 rates
   a warning. Documented in the XML and §44.
8. **`SetSoiRadiusInternal` is a fifth internal mutator** where A7 said
   "exactly four" (the cascade needs it; dumb setter, chokepoint-only).
9. **Public members not literally named in the addendum**:
   `CraterProfile` (+ `RimCrestFraction`), `CraterScaling`'s three
   consts, `MaxCratersPerBody`, `TouchdownEventArgs`.
10. **Eighth refusal check** (adversarial): re-derived child periapsis
    must clear the parent's surface — mirrors the validator ERROR rule;
    prevents unloadable saves.
11. **SetAtmosphere now calls `RepredictForBodyChange`** (adversarial):
    without it a rails vessel flew through newly added air forever and
    live/reload worlds diverged (Invariant 6).
12. **NEW public `SimulationModeController.ReseatLandedVessels(body)`**
    (Invariant-9 additive ask), called by `AddCrater`; re-seat is
    UNCONDITIONAL (a skip predicate was measured 1-ULP-luck-dependent;
    far landed vessels move 2.3e-10 m, only ever on an `AddCrater`).
13. **`Engine.Sim.Tests` now references `Engine.Rendering` (test
    project only)** to automate acceptance (b); the headless invariant
    constrains `src/Engine.Sim` itself, which is untouched.
14. **Craters are validated on load** (adversarial-precedent parity with
    thrusters); a hand-edited save with a NaN/zero crater is rejected,
    not NaN-poisoned.
15. **Save v7 does not persist `SoiRadius`** (recomputed through
    `LaplaceSoiRadius` on load — pin (d) holds through the round trip).
16. **Crater-vs-body bounds are unpinned** (whole-branch review): a
    crater rim above the atmosphere top / a depth beyond the body radius
    are constructible via `AddCrater` today. Proposed rule: rim must
    keep the composed surface below `PhysicsAltitude`; depth < Radius.
    **Your ruling requested; nothing in the shipped demo reaches it.**
17. **PHYSICS/LANDED vessels' `Orbit` keeps the old μ after SetMass**;
    save/load silently re-derives it (9% `Period` jump on reload, no
    state change). Hand-worked from the adversarial cap-drop: `Orbit` is
    non-authoritative in PHYSICS — 13b should either refresh it or
    document it; no 13a code shipped.
18. **No Invariant-1 guard test exists** (Task 11 sweep discovery — the
    audit was always a manual grep; the plan's contrary claim was
    corrected in place). Source-scan guard test proposed for 13b.

### Open questions for Noah (no code shipped either way)

1. **Acceptance pin (c) wording**: the 1e-12 continuity bound is real
   and huge-margined for e ≤ 0.9 but measurement shows it cannot be
   unconditional — velocity error grows toward parabolic re-derivations,
   and an exactly-circular child re-deriving onto an apsis costs ~1.5e-8
   (the common case, currently uncapped by any check). Rule the pin's
   scope, or direct an engine-side fix in 13b.
2. Crater-vs-body bounds (decision 16) — ratify the proposed refusals or
   rule otherwise.

### UAT steps

1. `dotnet test` → **742 passed, 0 failed, 3 skipped**.
2. `dotnet run --project demos/Demo.Phase13a` → source-tree system path
   prints; warp (`,` `.`); Bolide impacts Terra; **the crater appears in
   the drawn terrain** (GL half of pin (e)); panel shows Generation,
   crater dimensions, touchdown numbers; **Bolide sits IN the bowl**
   (hovering above it = FAIL).
3. `G` teleports the player near the crater; land in the bowl; **the
   vessel rests on the drawn floor** (visual half of pin (b); the 1 mm
   bound is automated).
4. `dotnet run --project demos/Demo.Phase11` still runs (no drift).

## Phase 12 — physical atmospheres — UAT PASS (Noah, 2026-08-02)

**UAT verdict (Noah, 2026-08-02): PASS.** With it, post-ratification
decisions 1–6 below stand RATIFIED — including the SO2 countersign
(decision 1) — and the veto window is closed. Flag before changing any
of them. The two open questions (aggregation asymmetry;
`LoadFromJsonFile` naming the file) remain open — no code shipped either
way.

Phase 12 was: scope ruling ("can we implement atmospheres and some
elements … their density and such") → ratified interface proposal
(twelve decisions, `docs/PROPOSAL-PHASE-12-PHYSICAL-ATMOSPHERES.md`) →
six plan tasks, each gated by its own review → whole-branch review + one
fix wave → ONE adversarial review in the ratified shape → all fixes
red-first and mutation-verified → measured evidence → Noah's UAT.

Evidence (measured, published):
<https://claude.ai/code/artifact/3460dcc0-1a34-487a-9549-9ed5cebcbffa>

**653 tests green** (Core 82, Sim 373 + 2 skipped generators, Rendering
118, Platform 80), up from 588 after Phase 11. Main is clean at `23ac85b`.

### What shipped

The `atmosphere` block now accepts a **physical form** — `surfacePressure`
(Pa), `temperature` (K), and a `species` list — derived at load to the
Phase 7 exponential profile through the ideal gas law (one internal
static, `AtmosphereDerivation`; R_gas = 8.314462618 exactly). The legacy
density form stays valid forever and loads bit-identically; mixing forms
is an error. Molar masses are author-supplied with an eleven-gas IUPAC
2021 preset fallback (author value always wins). Public API grew exactly
two things: `AtmosphereSpecies` and `CelestialBody.AtmosphereSpecies`.
Four new validation rules (`atmosphere-form-conflict`, `species-invalid`,
`species-sum` with the documented 1e-9 band, `atmosphere-physical-invalid`)
join the Phase 11 table; derived values flow through the existing
`atmosphere-invalid` bounds. Demo.Phase11 gains **Venera** (a Venus-like
physical-form planet whose authored inputs are literally the reference
case) and a derived-readout panel line. Save schema stays v6.

### The three headline numbers

- **12/12 bit-equal**: every derived value (meanM, H, ρ₀ across four
  reference cases) is bit-identical between the stdlib-Python generator
  and the C# engine — no tolerance, no ULP slack.
- The **sum band is measured on both sides of 1.0**: legal at the band
  edge, `species-sum` exactly one ULP outside — including the below-1.0
  side, a hole the review closed (`Math.Abs` was deletable; a mixture
  summing to 0.9 would have validated clean).
- **SO2 = 0.064058**: the ratified table's 0.064066 contradicted its own
  IUPAC 2021 provenance; the adversarial review caught it and all eleven
  presets are now re-derived from element weights inside the committed
  generator, bit-equal to the engine table (Ar was separately verified
  CORRECT — conventional weight, not abridged).

### Review record

Plan execution: 6 tasks, 6 clean task reviews, whole-branch review (opus)
ordered one fix wave — its Critical was `species:[null]` crashing
`Validate` (the Phase 11 `body-null` class one level down), fixed
red-first as a `species-invalid` case with a mirrored belt-and-braces.
Adversarial review `wf_42fa8434-a96`, ratified shape (3 opus finders,
one high-effort sonnet refuter per finding, worktrees, refute-by-default,
14 agents): **21 findings → 11 refereed (10 confirmed, 1 refuted) → 10
dropped at the cap and hand-worked — none vanished.** No live product
defect among the confirmed: they were unpinned predicates (the validator's
derivation call could have its mu/radius swapped with the suite green —
now message-pinned and mutation-killed) plus the SO2 provenance bug and a
whitespace-name gap. Fixes: **23/23 mutants killed** (58 total across the
phase), every restore by exact inverse edit, byte-identical. One
equivalent mutant documented (the sum-band `>` vs `>=` — §42's Sterbenz
argument, independently re-verified by two reviewers).

### Decisions — made post-ratification, AWAITING RATIFY-OR-VETO

1. **SO2 preset corrected to 0.064058** (from the ratified table's
   0.064066): the data now follows the ratified provenance (IUPAC 2021);
   the generator derives all eleven values from element weights rather
   than restating them. No shipped system.json uses SO2. This is a
   correction to a ratified value — countersign or veto.
2. **`species:[null]` reports as `species-invalid`** ("contains a JSON
   null instead of a species object") — no new rule id, unlike Phase 11's
   `body-null`, because the species list already had a rule of exactly
   this scope.
3. **Species names are whitespace-checked** (`IsNullOrWhiteSpace`,
   matching body names); a whitespace-only name is an error, never a key.
4. **Missing `molarFraction` is its own message** ("molarFraction is
   missing"), consistent with missing `surfacePressure`/`temperature` —
   not a value-range error.
5. **The demo readout omits M** (mean molar mass): not stored, never
   recomputed demo-side; the design record's §7 example was amended at
   final review to match.
6. **Trace species display as more than "0%"** in the readout (below-1%
   fractions get honest precision).

### Open questions for Noah (no code shipped either way)

- **Aggregation asymmetry**: `species-invalid` emits one line per
  problem; `atmosphere-physical-invalid` aggregates P₀+T into one line.
  Both are message-complete; a ruling either way is a one-line change.
- **`LoadFromJsonFile` naming the file in error text** — still open from
  Phase 11.

### Known properties, documented and parked (not defects to fix)

- A degenerate-but-positive scale height (subnormal H) passes the bounds
  and makes `DensityAt` return +∞ below sea level — a PRE-EXISTING
  property shared with the legacy form (author-set `scaleHeight 5e-324`
  was always legal); documented in PRECISION §42's notes.
- The validator's derivation pin is a decimal-string pin (via the
  `atmosphere-invalid` message), not a bit pin — all the observable
  surface allows while the loader/validator orchestration stays
  deliberately duplicated. The loader path IS bit-pinned.
- A whitespace-named species with no molarMass draws two `species-invalid`
  lines (name + preset-lookup); same-rule repeats have the Phase 11 Wreck
  precedent.

### UAT steps (Noah runs these)

1. `dotnet test` at the repo root — expect **653 green** (82 / 373+2
   skipped / 118 / 80).
2. `dotnet run --project demos/Demo.Phase11` — Helios now has **Venera**
   between Hermia and Terra (sand-colored, physical-form CO2/N2). The
   report panel shows green "system definition valid (9 bodies)." plus
   the derived line: `Venera derived: ρ0 = 65.2331 kg/m³ · H = 15899.9 m
   — species: CO2 96.5% / N2 3.5%`. Wayfarer still orbits Luna.
3. Edit Venera in `demos/Demo.Phase11/system.json` (the panel prints the
   live path): change `temperature` 737 → 300, press **R** — watch ρ₀
   and H move (colder ⇒ denser, shallower). Change a `molarFraction` so
   the sum breaks (0.965 → 0.9), **R** — red `species-sum` line naming
   the sum and the 1e-9 band. Undo, **R**.
4. Add a made-up gas without a mass (`{ "name": "Unobtainium",
   "molarFraction": 0.1 }`), **R** — red `species-invalid` listing the
   eleven presets. Give it `"molarMass": 0.05`, rebalance fractions,
   **R** — loads, readout updates. Undo, **R**.
5. Mix the forms (add `"seaLevelDensity": 1.0` into Venera's block),
   **R** — red `atmosphere-form-conflict`. Undo. Put `null` into the
   species array, **R** — red `species-invalid`, no crash. Undo, **R**.
6. Press **B** — the broken file now shows **21 red error lines (20
   distinct rules) + 6 yellow warnings**, previous scene kept. **B** back.

Verdict options: PASS ratifies decisions 1–6 and closes the window; veto
any decision by number and it becomes the next fix.

---

## Phase 11 — system authoring — UAT PASS (Noah, 2026-08-02)

**UAT verdict (Noah, 2026-08-02): "Looks good" — PASS.** With it, the
post-ratification decisions below (2–7, plus the mid-round ruling 1) stand
RATIFIED and the veto window is closed. Flag before changing any of them.
The one open question (LoadFromJsonFile naming the file) remains open — no
code shipped either way; it waits for an explicit ruling.

Phase 11 was: scope ruling → ratified interface proposal (twelve decisions,
`docs/PROPOSAL-PHASE-11-SYSTEM-AUTHORING.md`) → implementation in 11 plan
tasks, each gated by its own review → one whole-branch review → ONE
adversarial review in the ratified shape → all fixes red-first and
mutation-verified → measured evidence → Noah's UAT.

Evidence (measured, published) — every number from a real program driving
the real engine:
<https://claude.ai/code/artifact/a8d84d68-e76e-4b9c-924e-915b3d98cd55>

**588 tests green** (Core 82, Sim 308 + 2 skipped generators, Rendering 118,
Platform 80), up from 508 at the start of the phase. Main is clean at
`597ae85`.

### What shipped

`StarSystem.Validate(json)` — an aggregating validator that walks the DTO
tree before any construction and never throws on content; 16 error rules +
3 warning rules with stable kebab-case ids, actionable messages (body path,
offending values, the constraint, the rule id), and cascade suppression
(one mistake, one line). `LoadFromJson` now refuses error-laden files with
ALL errors in one `InvalidDataException` (ratified decision 1); warnings
never block. The Laplace SOI formula is one internal static shared by the
constructor and the validator — bit-identical thresholds, pinned to 1 ULP.
Demo-side: `SystemDisplay` (shared `tint`/`texture` parser; Phase 2's
private copy deleted) and `FlightOrbitContext` (the local-context orbit
rule) in Demo.Common; **Demo.Phase11**, an authoring sandbox with an
editable source-tree `system.json`, a `system-broken.json` tripping every
content rule, R-to-reload / B-to-toggle, and a live red/yellow/green report
panel. Save schema stays v6. No public API beyond the four ratified types.

### The three headline numbers

- The SOI error threshold is **exactly one bit wide**: apoapsis at the
  parent's SOI draws the warning; `Math.BitIncrement` above it draws the
  error (measured bits 4708532863874081411 → …412).
- Validator-vs-engine SOI **bit-parity 6/6** across the Helios system.
- A vessel warping out of Luna's SOI at 10⁶× hands off at the exact
  scheduled tick **9360163** (confirmed by a tick-by-tick warp-1 replay),
  and the orbit context re-derives [Luna] → [Terra, Luna, Selene] with no
  keypress.

### Review record

Adversarial review `wf_84063d2e-b31`, ratified shape: 3 opus finders
(contract / numerics / test-honesty, high effort) over `b9305e1..166e378`,
one high-effort sonnet refuter per deduped finding, each in its own git
worktree, refute-by-default. 14 agents. **18 findings → 11 refereed (10
confirmed, 1 refuted) → 7 dropped at the cap and worked by hand — none
vanished.** One genuine product defect: `Validate` crashed with a
`NullReferenceException` on a JSON `null` inside a `children` array
(breaking ratified decision 5's never-throws guarantee and the demo).
Fixed red-first as the new `body-null` rule. The rest were coverage gaps:
every rule branch is now mutation-killed — **35/35 mutants**, every restore
by exact inverse edit, byte-identical. One equivalent mutant documented
(the `IsPositiveInfinity` guard in soi-exceeds-parent cannot be killed:
`x + s > +∞` is false either way). The refuted finding (missing queue
entry) was refuted for timing — this entry is it. Earlier, the SDD task
reviews forced two more fixes worth naming: a tolerant-parser crash on
non-numeric `tint` arrays, and the source-tree-vs-bin-copy reload trap in
the demo (your natural "edit the repo file, press R" now works and the
panel prints which file is live).

### Decisions — RULED during the round (recorded, veto window open)

1. **Engine.Sim stays compile-time sealed from its test assembly** (Noah,
   2026-08-02, during Task 2): no `InternalsVisibleTo`; tests reach the one
   internal constructor by reflection. Vessel's chokepoint discipline keeps
   its compiler teeth.

### Decisions — made post-ratification, AWAITING RATIFY-OR-VETO

2. **`body-null` rule (review-forced amendment to §5).** A JSON `null`
   inside `children` is a report line (`ERROR <parent>/(null) — children[]
   contains a JSON null instead of a body object`), not an exception. New
   error rule id appended to the ratified table, marked as an amendment in
   the design record and PRECISION §41.
3. **`physics-altitude-invalid` emits one line per field** — its three
   clauses are now mutually exclusive (else-if, atmosphere-top clause wins
   over the SOI clause, mirroring the constructor's own order) and emitted
   in §5 table position. Previously a value could draw two lines.
4. **A rotation `axis` with the wrong component count is an ERROR**, though
   the loader's build path silently defaults malformed axes to +Y. Stricter
   on purpose — decision 9's no-silent-normalization principle. Documented
   in §41, mutation-pinned.
5. **Demo.Phase11 edits the SOURCE-TREE `system.json`** when run from the
   repo (falls back to the build-output copy elsewhere), and the panel
   prints the resolved path. This is what makes "edit JSON, press R" work.
6. **The "Orbit context" toggle gates the vessel's own conic too** — the
   compliant reading of §6 ("one checkbox masters the whole overlay").
   Flag if you want the vessel conic always-on.
7. **`StarSystem.Build`'s belt-and-braces path keeps its null-deref**
   (unreachable: `body-null` is an ERROR, so validation refuses the file
   first). Left as-is deliberately rather than double-guarding.

### Open question for Noah (no code shipped either way)

- **Should `LoadFromJsonFile` name the file in its error text?** Today the
  aggregated errors carry body paths but not which file. Touching the
  message is cheap but it is completed-phase behavior (Invariant 9), so it
  waits for your ruling. The demo already mitigates by printing the
  resolved path in the panel.

### Known deviation (declared in the plan, restated here)

`system-broken.json` trips every **content** error rule; `json-syntax`
cannot co-exist in a parseable file. It is pinned by test and is one
keystroke away in UAT (delete a brace, press R). Live evidence the rules
bite: the validator caught two genuinely invalid PRE-EXISTING test
fixtures (a moon inside its star; a moon outside its parent's SOI) the
moment it was wired in.

### UAT steps (Noah runs these)

1. `dotnet test` at the repo root — expect **588 green** (82 / 308+2
   skipped / 118 / 80), zero failures.
2. `dotnet run --project demos/Demo.Phase11` — Helios renders with tinted
   bodies and labels; vessel **Wayfarer** orbits Luna with its conic plus
   the local orbit context drawn; the report panel is green
   ("system definition valid (8 bodies).") and prints the resolved
   source-tree path of `system.json`.
3. Press **B** — the broken file loads: the previous scene KEEPS rendering,
   the panel shows **16 red error lines + 2 yellow warnings**. Press **B**
   again to come back.
4. Edit `demos/Demo.Phase11/system.json` in your editor (change Luna's
   `tint`, say), press **R** — the change appears live. That file, not the
   bin copy, is the live one; the panel says so.
5. Delete a brace in that file, press **R** — one red `json-syntax` line
   with line/position, scene keeps rendering. Undo, press **R**.
6. Add `null` into any `children` array, press **R** — one red `body-null`
   line (this exact input crashed the process before the adversarial
   review). Undo, press **R**.
7. Warp up (same keys as Phase 4: `.` faster, `,` slower, `/` ×1, `V` max)
   — when Wayfarer leaves Luna's SOI the orbit context re-derives to
   Terra + Luna + Selene with no keypress. The `C` key / checkbox toggles
   the whole overlay.

Verdict options, as always: PASS (ratifies decisions 2–7 and closes the
window), or veto any decision by number and it becomes the next fix.

---

## Phase 10 — attitude dynamics — UAT PASS (Noah, 2026-07-28)

**UAT verdict (Noah, 2026-07-28): "Things look good from the UAT" — PASS.**
With it, every decision this entry queued stands RATIFIED and the veto window is
closed: the eleven §13 rulings and five §14 sub-decisions approved before
implementation, the four flagged below for a second look now that they have a
cost in code, and — read these two — the **two amendments the adversarial review
forced** (decision 8 widened so a tensor-less vessel has no attitude at all, and
`SetAttitude` refusing a non-zero ω on a LANDED vessel). Flag before changing any
of them. Both refutations recorded below also stand, undisputed.

Phase 10 is closed: scope handoff → interface proposal → ratified rulings →
implementation → eleven acceptance pins → ONE adversarial review (9/11 confirmed,
seven distinct defects fixed red-first, 8/8 mutants killed) → measured evidence →
Noah's UAT.

Evidence (measured, published) — the PASS above was given against this page and
the demo steps at the foot of this entry:
<https://claude.ai/code/artifact/ac237625-44d3-4898-bd8f-e258db79f362>

**508 tests green** (Core 82, Rendering 118, Platform 80, Sim 228 + 2 skipped
generators), up from 421 at the start of the phase and 494 before the review.
Main is clean.

### What shipped

`InertiaTensor` and `MassProperties` in Engine.Core — six stored components so
asymmetry is unrepresentable, positive-SEMI-definite at construction so
point-mass composition intermediates are legal, parallel-axis composition that
never sorts. `QuatD` gains componentwise `+`, scalar `*`, and
`Derivative(ω)`. `AttitudeState` and `Thruster` in Engine.Sim. `Vessel` gains
`CenterOfMass`, a nullable `Inertia`, mounted `Thrusters` with `SetThrottle`,
public `ControlTorque` and `CenterOfPressure`, `Orientation` /
`AngularVelocityBody` with a Previous pair for interpolation,
`CommandedThrustNewtons`, and `ParentRelativeAttitude`. The chokepoint gains
`SetMassProperties(MassProperties)`, `SetAttitude`, `SetThrusters`, and debris
rigid properties on `Separate`. Euler's equations and quaternion kinematics ride
the EXISTING RK4. Save schema v6. Demo.Phase10.

### The three headline numbers

- Same engine, same propellant, two mounts: **0° turned** (on the centre of
  mass, ω bit-exactly zero) versus **22.82°** (1.2 m off-axis).
- Torque-free asymmetric body over a simulated hour: ‖L‖ drifts **2.561e-10**
  and E_rot **4.840e-10** — matching the independent stdlib-Python RK4 to four
  significant digits.
- LANDED pose bit-identical after 20 × `Advance(1e6)`; the quarter-day pose
  matches the analytic quarter turn to `|dot| − 1 = −1.11e-16`.

### Decisions — RATIFIED by the PASS above

All eleven from §13 of the design record plus the five sub-decisions in §14 were
ruled at Noah's instruction and approved before implementation. Two are worth
re-reading now that they have a cost attached in code:

1. **Depletion never scales the tensor.** Measured: a vessel burning 2000 → 1360
   kg keeps exactly the tensor it was given, so it stays harder to rotate than it
   should be until the game recomposes.
2. **Legacy thrust and mounted thrusters throw at each other.** Nothing existing
   is affected — but any game code that sets both now fails loudly.

Two more decided during implementation, flagged here because they were NOT in
the approved interface:

3. **Attitude operations require an inertia tensor.** `SetAttitude` and
   `SetThrusters` throw without one, and a vessel with a null tensor reports the
   identity pose in EVERY mode — including LANDED, where it would otherwise
   co-rotate. This is the strict reading of decision 8, chosen so a point-mass
   vessel can never silently start rotating.
4. **`SetMassProperties` clearing a tensor zeroes the spin** rather than
   throwing, and refuses outright if thrusters are mounted.

### Adversarial review — RUN 2026-07-26

Run `wf_2e4109bf-3c2`, in the ratified shape: **3 opus finders** (contract /
numerics / test-honesty, high effort) over `832e4a8~1..4f52fa4`, then **one
high-effort sonnet refuter per deduped finding**, each in its own git worktree,
each instructed to *refute* and to default to refuted when uncertain. 14 agents,
0 deaths, ~22 min.

| | count |
|---|---|
| raw findings | 11 (contract 4, numerics 3, test-honesty 4) |
| after dedup | 11 |
| verified | 11 |
| **confirmed** | **9** |
| refuted | 2 |
| **dropped by the fan-out cap** | **0** (11 ≤ cap of 12 — nothing to work by hand) |

The nine collapse to **seven distinct defects**: findings 3 and 4 are one root
cause reported from the source side and the test side.

**Four of the seven were missing pins, not wrong numbers.** The implementation
was already correct and is byte-for-byte unchanged; what was wrong was §39 and
§10 claiming coverage the tests did not deliver. That is the review's most
useful result and the one worth your attention.

| # | Severity | Defect | Fix |
|---|---|---|---|
| 1 | major | `save→load→save` not byte-identical: three paths disagreed on what a null tensor means, and the save file could see the difference | one rule in one place (`Vessel.Admissible`) — see amendment 16.1 |
| 2 | major | `SetAttitude` succeeded on a LANDED vessel and did **nothing** — a rocket on the pad could not be pointed | honoured, stored body-fixed — see amendment 16.2 |
| 3+4 | major | `InertiaTensor.Rotated`'s R·I·Rᵀ direction was untestable: every test used a principal-axis rotation, where the transpose differs only in a product's sign, and no test asserted a sign | pinned on a general axis against a new offline reference |
| 5 | major | the LANDED pose freeze was unpinned — dropping `.Conjugate()` left all 494 tests green, with error unbounded in touchdown time | continuity across the touchdown tick pinned to 1e-5 rad |
| 6 | minor | `SaveGame.Load` mounted thrusters on a tensor-less vessel — a state the chokepoint refuses from every other direction | Load makes the chokepoint's refusals — see amendment 16.3 |
| 7 | minor | `IsInvertible` accepted a tensor `Solve` throws on (determinant overflows to `+∞`, which passes `> 0`) | finiteness required on all three minors |
| 8 | minor | the drag torque arm's centre-of-mass relativity was untested — every COP test used `com = 0` | pinned by an invariance: same arm ⇒ bit-identical flight |
| 9 | minor | the (d) zero-torque test proved "arm parallel to force", not "arm exactly zero" | thrust moved off the mount vector |

**Every fix mutation-verified: 8/8 mutants killed**, each file restored by the
exact inverse edit and confirmed byte-identical by SHA-256 (never
`git checkout`). Numbers, provenance and the R·I·Rᵀ vs Rᵀ·I·R reference table
are in **PRECISION.md §40**.

**The two refuted findings** — recorded because a refutation is a result:
(1) "acceptance (b) is blind to the orientation half" — true of the Sim project,
but `QuatDTests.Derivative_UsesBodyFrameOmega_RightMultiplication` is a
purpose-built pin that fails immediately under that mutation; the finder had
only run one project. (2) "`PreviousOrientation` / `InterpolatedAttitude` are
unpinned" — factually true and reproduced, but structurally identical to the
`PreviousPhysicsPosition` pair that has shipped unpinned since an earlier phase.
Precedent, not a Phase 10 regression. **If you disagree with either
refutation, say so and I will reopen it** — they were killed on my judgement of
the refuters' reasoning, not yours.

### Two more decisions — from the review, RATIFIED by the PASS above

5. **Decision 8 widened: no inertia tensor now means no ATTITUDE, not just no
   spin.** Clearing a tensor snaps the stored pose to identity as well as the
   spin. Nothing could observe the old pose through `ParentRelativeAttitude`
   anyway — this removes hidden state — but it *is* a wider rule than the one
   you ratified. Design record §16.1.
6. **`SetAttitude` now refuses a non-zero ω on a LANDED vessel** rather than
   accepting and ignoring it. A landed vessel's ω is the parent's, analytically.
   Design record §16.2.

### UAT steps — PASSED 2026-07-28

```
dotnet test                                    # expect 508 green, 2 skipped
dotnet run --project demos/Demo.Phase10
```

In the demo:

1. **Hold SPACE.** The craft torques over — the engine is mounted 1.2 m
   off-axis. Watch `omega body` and the torque line in the pane.
2. **Press M, then hold SPACE again.** Same engine, same thrust, now on the
   centre of mass: it pushes dead straight and the torque line reads zero. That
   one comparison is the whole phase.
3. **Press X** to kill rotation, then **I/K, J/L, U/O** to fly it on RCS alone.
4. **Press C** repeatedly. The centre of mass walks aft as a draining tank would;
   the mount does not move, but its arm and torque do.
5. **Press D.** An asymmetric body spun about its intermediate axis. It flips
   about every 4 s and keeps flipping, while ‖L‖ and E_rot hold — the drift
   figures in the pane stay at 1e-10.
6. **Press R.** A capsule released 120° off retrograde with its centre of
   pressure aft swings around to meet the airflow, then keeps swinging: there is
   no damping term, by ratified decision.
7. **Press N** to return to the orbit scenario.

Then confirm the two things that should NOT have changed: `Demo.Phase4` and
`Demo.Phase8` fly exactly as before (every pre-Phase-10 vessel is a point mass
and never enters the rotational path).

**The review changed nothing you can see in the demo** — its seven fixes are a
save-file asymmetry, a landed-pose API, a deserialization refusal, an overflow
guard, and four missing test pins. The demo steps above are unchanged from
before the review, so if you already ran them, they still stand.

## Phase 10 — attitude dynamics — interfaces approved (2026-07-25)

**Noah approved the interfaces and ratified all eleven decisions unchanged
("Go", 2026-07-25),** having asked for them to be ruled rather than posed.
Design record: `docs/PROPOSAL-PHASE-10-ATTITUDE.md` — public interfaces as C#
definitions with XML doc comments, the eleven rulings in §13, five
sub-decisions in §14, eleven acceptance criteria in §10, a demo sketch, and an
explicit out-of-scope list. One correction folded in at ruling time:
`CenterOfPressure` is a public settable property on `Vessel` like `DragArea`,
not a chokepoint method.

What it proposes, in one line each: `InertiaTensor` + `MassProperties` in
Engine.Core (symmetry structural, parallel-axis composition helper);
`AttitudeState` + `Thruster` in Engine.Sim; attitude state on `Vessel` with
`internal` mutators only; `SetAttitude` / `SetThrusters` /
`SetCenterOfPressure` / a widened `SetMassProperties` on the chokepoint;
Euler's equations and quaternion kinematics inside the EXISTING RK4 via a new
`Step` overload (the Phase-4 `PhysicsState` record is untouched); save v6.

The three decisions I most want a ruling on:

1. **Mass depletion does NOT scale the inertia tensor** — the engine cannot
   know the shape, so the game recomputes. Consequence: a rocket that burns
   90% of its mass stays 10× too hard to rotate until it does.
2. **Legacy `ThrustNewtons`/`ThrustDirection` and mounted thrusters are
   mutually exclusive, enforced by throwing** — rather than thrusters silently
   winning. Every existing demo and test is untouched either way.
3. **Centre of pressure IN, attitude-dependent drag AREA OUT** — buys capsules
   that fly retrograde; does not buy drag magnitude varying with attitude, and
   the resulting oscillation is undamped by construction.

Also flagged, both consequences of round 7: the automatic-switching triggers
must read a new `Vessel.CommandedThrustNewtons` (thrusters count as thrust),
and attitude has to be well defined on both sides of engine-initiated
transitions — the proposal has a table for every mode edge.

## Phase 6 round 7 — automatic mode switching — UAT PASS (Noah, 2026-07-25)

**UAT verdict (Noah, 2026-07-25): "Pass".** All eight queued decisions
below stand RATIFIED, including the two flagged for particular attention:
(1) automatic switching defaults ON, changing ratified demos, and (2)
mode authority (`Vessel.ModeIsEngineManaged`) as new public API and the
round's largest design decision. Flag before changing any of them.
Round 7 is closed: scope ruling → proposal → implementation → 25
acceptance pins → adversarial review (12/12 confirmed, 5 real defects
fixed red-first, 10 mutants killed) → measured remote-UAT evidence →
Noah's UAT.

Noah ruled (2026-07-25): round 7 is **automatic rails↔physics switching**
("so the user doesn't have to press P, like KSP based on altitude from
sea level, varies by planet"), chosen over the system-authoring slice and
over the Phase 10 attitude proposal. Design record in
docs/PROPOSAL-AUTO-MODE-SWITCHING.md; numerics PRECISION.md §38.

Reported alongside the ruling: **the system was never hardcoded** —
`StarSystem.LoadFromJson` already builds arbitrary hierarchies (any
number of planets, moons, moons-of-moons) with per-body μ, radius, spin,
atmosphere, terrain and sea level, and Phase 3's map view already draws
every body's orbit. The remaining work there is smaller than it looked
and is still on the table.

What shipped: `CelestialBody.PhysicsAltitude` (JSON `physicsAltitude`,
else the atmosphere top, else 2% of the radius) with entry/exit radii;
`TrajectoryPredictor.NextRadiusCrossing` (the generalized
`NextAtmosphereEntry`, which delegates to it);
`SimulationModeController.AutoModeSwitching` driving an exact-tick forced
entry at the threshold and an immediate entry on commanded thrust, plus
the return trip when a managed vessel is clear and coasting;
`Vessel.ModeIsEngineManaged`; save schema v5. Demo.Phase4 commands thrust
on rails, prints the threshold and the mode's owner, and A toggles the
policy. **421 tests green** (416 at the feature commits, +5 from review).

Adversarial review wf_a03022bb (3 opus finders + high-effort sonnet
refuters, worktree-isolated; 15 agents, ~1.3M tokens): 27 raw findings,
12 verified against a severity cap, **12 confirmed, 0 refuted**; the 15
below the cap were logged and worked through by hand. Five were real
defects, all fixed red-first with 10 mutants killed:
1. The thrust trigger smuggled vessels past the warp cap — `Advance`
   clamps and chunks BEFORE stepping, so one `Advance(1e6)` integrated a
   million RK4 substeps in a single call and burned a 2000 kg vessel to
   0.09 kg before throwing.
2. A failed exit stranded the vessel in the past (conic recovered after
   the loop had stopped; a throw left an older tick's state behind).
3. `AutoModeSwitching` was load-time: toggling it left armed entries to
   fire anyway.
4. The save dropped an explicit `physicsAltitude` AND the policy, so a
   reload moved every mode boundary in the world.
5. `BisectFirstTickInside`'s seed walk was unbounded: a 100 nm dip
   scanned 3.36 MILLION ticks (1 s) before a tick landed inside, 19
   orbits later — this round made that reachable on every body.
Five acceptance pins were too weak to fail and were rewritten (the LANDED
test passed while the vessel took off and re-landed every tick burning
33 kg; the thrust-tick test passed while a tick of burn was dropped; a
14 cm hysteresis band passed the chatter test; the entry-tick test asked
the predictor where the crossing was and checked the controller agreed;
"works exactly once" was invisible). §38 also corrected: it claimed all
155 pre-existing sim tests passed UNCHANGED — 154 did, the save-version
test was edited.

Decisions to ratify or veto:
1. **Automatic switching defaults ON**, which changes ratified demos: a
   vessel dipping below a body's physics altitude now enters PHYSICS by
   itself, and thrust commanded on rails switches instead of being
   ignored. `A` in Demo.Phase4 (and `AutoModeSwitching = false`) restores
   the old behaviour exactly.
2. **Mode authority** (`Vessel.ModeIsEngineManaged`, new public member):
   an explicit `SwitchToPhysics` means the CALLER owns the mode and the
   engine will not take it back; `SwitchToRails` hands ownership back;
   engine-initiated entries return on their own. This is the round's
   largest design decision and it is NOT in the original proposal — it
   came from the first draft breaking six existing tests.
3. **Thrust implies physics** as a second trigger, and its inverse: when
   the burn ends the engine returns the vessel to rails and warp is
   available again.
4. **The threshold rule**: JSON override, else the atmosphere top, else
   2% of the radius; 10% hysteresis band. Both constants, not knobs.
   Thresholds that could never fire (below the air) or never release
   (beyond the SOI) are now REFUSED at load.
5. **Save schema v4 → v5** (older rejected without migration, the
   standing rule), carrying mode authority, the policy, and the RESOLVED
   physics altitude per body — so a later change to the default rule
   cannot silently move an old save's boundaries.
6. **Manual rails below the threshold is refused by name** while the
   policy is on, rather than being silently undone next tick.
7. `Separate()` debris is engine-managed, so it returns to rails on its
   own once clear — which keeps warp available after staging, but differs
   from Phase 8's "spawns a PHYSICS vessel" reading. Flagged.
8. Demo.Phase4 commands thrust in RAILS mode (the burn-direction frame
   comes from the analytic state there) — the change that makes the
   feature reachable from the demo at all.

**UAT (Noah)**: `dotnet run --project demos/Demo.Phase4`. (1) **hold F**
from rails — it enters physics on the tick it sees thrust, mode reads
"Physics (engine)"; (2) **release** — back to rails by itself, press
**.** immediately to confirm warp is available; (3) **P first, then
burn** — mode reads "Physics (manual)" and STAYS after release until you
press P again; (4) lower periapsis below the altitude shown in the
overlay, return to rails and warp — entry happens at the exact crossing
tick at any warp; (5) **A** turns the policy off.
*Remote-UAT evidence (headless harness driving the real controller: one
traced pass with the hysteresis band measured, five warp factors
digit-identical, a whole burn with no mode command, authority through
save/load, per-body thresholds):
https://claude.ai/code/artifact/ee3878a8-f49d-4a78-b318-d31b7ce1dbab —
PASSED 2026-07-25.*

## Phase 6 round 6 — audio playback — UAT PASS (Noah, 2026-07-25)

**UAT verdict (Noah, 2026-07-25): "I just tested it things look good"
— PASS.** All ten queued decisions below stand RATIFIED, including the
two flagged for particular attention: (8) `dotnet test` now opens the
audio device, muted, reversing this round's own promise that it never
would; and (9) `AudioSource.LastPlacement`/`LastVelocity` as public API
added for testability. Flag before changing any of them. Round 6 is
closed: scope ruling → proposal → implementation → 37 acceptance pins →
adversarial review (23/25 confirmed, fixed red-first, 8 mutants killed)
→ measured remote-UAT evidence → Noah's UAT.

Noah ruled (2026-07-24, via AskUserQuestion): round 6 is **audio
playback**, chosen over input rebinding and closing Phase 6. Design
record in docs/PROPOSAL-AUDIO-PLAYBACK.md; numerics PRECISION.md §37.

What shipped, all in Engine.Platform: `SoundData` (16-bit PCM +
`ToMono`), `WavLoader` (hand-rolled RIFF — PCM u8/s16, IEEE float32,
WAVE_FORMAT_EXTENSIBLE; everything else refused BY NAME), `AudioSystem`
(device lifetime, master gain, doppler/speed-of-sound knobs),
`Sound`, `AudioSource` (world-double position/velocity, gain, pitch,
looping, per-source distance parameters in metres), `AudioScene` (the
device-free placement math). `WavWriter` joins `PngWriter` demo-side.
Demo.Phase4 gains a throttle-driven rumble, beeps at the mode chokepoint
and SOI handoff, a warp mute, a parkable listener, and `--no-audio`.
**399 tests green** (378 after the feature commits; +21 from the review).

The structural point: OpenAL is float-only, so at 1e11 m a listener and
a source 5 m apart land in the same float bucket. Audio therefore gets
the same treatment as rendering, through the same function — the AL
listener is pinned at the origin forever and every source is placed via
`CameraRelative.ToRenderPosition`. Invariant 2 earns its keep in a
subsystem that never touches the GPU.

Adversarial review wf_185bdc54 (ratified shape: 3 opus finders —
contract / numerics / test-honesty — + 1 high-effort sonnet refuter per
finding, worktree-isolated; 28 agents, ~1.8M tokens): 25 raw findings,
**23 confirmed, 2 refuted**, all fixed same session, red-first, with
8 mutants killed and every restore verified:
1. [major] Three bugs that exist only on REAL hardware — which is
   exactly what this round's "the suite never opens the audio device"
   decision was hiding. (a) `Play()` on a still-sounding source THREW
   (OpenAL rejects a buffer change while PLAYING/PAUSED), so the demo's
   second transition beep would have taken it down; (b) post-dispose
   calls SEGFAULTED the process — a crash no try/catch can see, in a
   class whose contract is that audio never takes the app down; (c) AL's
   sticky error slot let an unchecked per-frame push get blamed on the
   next checked call.
2. [major] `WavLoader` could HANG FOREVER: a chunk declaring 0xFFFFFFF0
   bytes made the advance (computed in int) go negative. Chunks are now
   bounds-checked, the advance is long and must move strictly forward,
   and an absurd sample rate raises `InvalidDataException` instead of
   escaping as `OverflowException`. Seven refusal paths that were
   deletable-while-green are pinned.
3. [major] Acceptance (a) never ran through the audio path: replacing
   `PushPlacement`'s body with the narrow-then-subtract catastrophe —
   or with nothing at all — left the whole suite green. The placement is
   now observable without hardware (`LastPlacement`/`LastVelocity`) and
   both mutants die.
4. [minor] `ListenerOrientation` emitted a NaN basis for non-finite up
   and discarded valid sub-picometre up vectors (absolute threshold);
   the `RelativeVelocity` test used a delta that survives the
   implementation it claims to forbid, so it could not fail.
5. [minor] The demo parked its listener in the HELIOCENTRIC frame while
   feeding AL PARENT-RELATIVE velocities — distance and doppler
   disagreed by Terra's 30 km/s. The capture harness measured this
   before the review reported it; three finders then found it too.
6. Two claims WITHDRAWN rather than quietly patched: NaN → silence is
   unobservable (.NET's conversion already saturates), and
   away-from-zero rounding is provably indistinguishable from to-even
   for this conversion (a float32 is m·2^e, so the only exact midpoint
   is ±0.5 → ±16383.5 → ±16384 either way).
Refuted (2): that MaxDistance/RolloffFactor violate Invariant 10, and
that §37's doppler framing is wrong.

Decisions to ratify or veto:
1. **Audio lives in Engine.Platform** — the OS-facing layer that already
   owns the window and input. The alternative, a new `Engine.Audio`
   project, edits the solution layout in CLAUDE.md; flagged rather than
   done. Engine.Sim cannot reference Platform, so the headless sim is
   untouched.
2. **Two new packages**: Silk.NET.OpenAL 2.23.0 (bindings from the
   Silk.NET family we already pin at 2.23.0) and
   Silk.NET.OpenAL.Soft.Native 1.23.1 (prebuilt OpenAL Soft, so demos
   run where no system OpenAL exists — Windows has none). Both
   contract-permitted; EFX/float extensions deliberately NOT taken.
3. **Listener pinned at the origin**; sources camera-relative in
   position AND velocity through the one conversion function. All
   relative motion rides on the source (§37).
4. **Doppler ships OFF** (factor 0) with `SpeedOfSound` exposed: at
   7.8 km/s with c = 343 m/s AL's ratio is degenerate. One global
   distance model (inverse-distance-clamped), per-source
   reference/max/rolloff in METRES, defaults 10 m / 1e9 m / 1.
5. **Audio is wall-clock presentation** — never scaled by sim time or
   warp. Ducking at warp is game policy; the demo does it.
6. **A missing device is not an error**: `Create()` returns a silent
   no-op system with a reason string, so no caller needs a try/catch.
7. **WAV support matrix** (PCM u8/s16, float32, EXTENSIBLE) with every
   other format refused by name, and **stereo refused on a positional
   source** (OpenAL spatializes mono only) rather than silently ignoring
   the source's position.
8. **REVERSAL, please read**: the round originally promised the test
   suite never opens the audio device. The review found three bugs that
   only exist there, so `AudioDeviceTests` now opens it — muted — and
   pins all three. On a machine without a device those four tests pass
   trivially, which the file states out loud. `dotnet test` therefore
   touches audio hardware now.
9. **`AudioSource.LastPlacement`/`LastVelocity` are public** — the seam
   that makes the double→float conversion observable without hardware,
   and a usable debug readout. Public API added for testability, which
   is worth your eye.
10. **Demo-visible changes to Demo.Phase4** (a ratified demo): audio
    added with K (park listener) / J (doppler) / M (mute) and
    `--no-audio`; transition beeps are head-relative rather than
    positional; the engine's audible range is 2500 km so the default
    map view is not silent; the parked listener is stored
    parent-relative. Sounds are synthesized at first run beside the
    executable (repo stays asset-free) — replace either WAV to hear your
    own material.

**UAT (Noah)**, headphones on, `dotnet run --project demos/Demo.Phase4`:
(1) **P** — beep at the mode chokepoint, **P** again to return.
(2) physics mode, hold **F** — the rumble comes up with throttle;
**-**/**=** move both level and pitch. (3) **scroll in** while burning:
louder, because gain comes from the real camera-to-vessel distance
computed in doubles 1.5e11 m from the origin. (4) **K** parks the ear
and lets the vessel fly away; **J** adds doppler — pitch falls as it
recedes. (5) **.** to warp (silence), **/** back; **M** mutes.
(6) optional: **L**, warp to the SOI handoff, listen for the lower beep.
*Remote-UAT evidence — the demo's REAL mixed output captured through
OpenAL Soft's wave backend, listenable in the page, with every claim
measured against theory (distance model within 0.7% across four orders
of magnitude; doppler within 0.8% of AL's formula predicted from the
demo's own telemetry; exact digital silence under warp):
https://claude.ai/code/artifact/6e68c000-c640-483a-9532-bf48a01b772b —
PASSED 2026-07-25.*

## Phase 6 round 5 — image textures — UAT PASS (Noah, 2026-07-24)

**UAT verdict (Noah, 2026-07-24): "I approve of the phase 6 round 5
uat" — PASS.** All seven queued decisions below stand RATIFIED (no
vetoes) — including the engine-wide UV convention with its Invariant-9
amendment to UvSphere, and the additive `LoadedMeshPart.BaseColorTexture`
touch to the round-4 API. Flag before changing any of them. Round 5 is
closed: scope ruling → proposal → implementation → 22 acceptance pins →
adversarial review (5/5 confirmed findings fixed red-first, 5 mutants
killed) → remote-UAT evidence → Noah's UAT.

Noah ruled (2026-07-22, via AskUserQuestion): round 5 is **image
textures** — per-planet textures from system.json plus glTF
baseColorTexture — chosen over audio and input rebinding. Design record
in docs/PROPOSAL-IMAGE-TEXTURES.md; numerics PRECISION.md §36.

What shipped: `TextureData`/`TextureLoader` (StbImageSharp — the
contract-listed image dependency, FIRST use), `Texture2D` +
`ForwardRenderer.CreateTexture` (fixed sampling state: trilinear mips,
REPEAT, anisotropy ≤ 8), `Material.Albedo` (one diffuse map, texel ×
BaseColor × existing lighting; null = bit-identical to before),
`GltfMeshLoader` decodes baseColorTexture into
`LoadedMeshPart.BaseColorTexture` (every other texture channel still
drops with a note — no PBR), equirect UVs on UvSphere and LOD patches.
Demos: Phase2 planets skinned from system.json `texture` fields
(generated noise art at first run, user-replaceable) and now spinning
analytically; Phase9 wears a generated graticule composed WITH the §32
checker (T toggles); Phase6's sample rocket hull is textured (sample
regenerates every run, self-healing round-4 files). **341 tests green**
(313 at round-4 close; +22 round-5 pins incl. review, +6 review pins).

Adversarial review wf_6e7139d4 (ratified shape: 3 opus finders —
contract / numerics / test-honesty — + 1 high-effort sonnet refuter
per deduped finding, worktree-isolated; 8 agents, ~0.53M tokens):
5 raw findings, **5 confirmed, 0 refuted**, all fixed same session:
1. [major + minor twin] Acceptance (d) claimed the glTF texture
   honesty-note branches were pinned; none were — the finder proved it
   empirically (TEXCOORD-check mutant survived the whole suite; its
   probe leaked into the main tree and was restored sha-verified).
   Fixed: TEXCOORD≠0 / non-REPEAT wrap / texture-transform /
   undecodable-image pins, all four mutation-verified. The image-less
   texture branch stays documented-DEFENSIVE (SharpGLTF cannot author
   that fixture) — recorded here as the honest residue.
2. [minor] PngWriter shipped as public Engine.Rendering API vs the
   proposal's ratified "demo-side" — moved to demos/Demo.Common as
   linked source (demos + rendering tests compile it; engine assembly
   clean).
3. [minor] §36 over-claimed per-patch u continuity "anywhere" — a
   pole-surrounding patch necessarily contains one ~1.0 u wrap jump
   (distinct from the pinch). §36 rescoped; wrap-seam existence PINNED
   on pole patches; the no-jump pin scoped to non-pole patches.
4. [minor] PngWriter's Adler-32/CRCs were unverifiable by the suite
   (stb checks neither) — the suite now recomputes chunk CRCs and
   inflates IDAT through .NET ZLibStream (Adler-enforcing);
   mutation-verified.

Decisions to ratify or veto:
1. **Engine UV convention = the glTF/image convention** (v = 0 = image
   top; u east-positive, +X meridian at 0), fixed engine-wide at the
   last cheap moment: NO shader had ever sampled UVs, so nothing
   rendered changed. Includes amending UvSphere's never-sampled
   Phase 1 UV mapping (geometry untouched) — a documented change to a
   completed-phase API, flagged per Invariant 9.
2. LOD patch UVs switch meaning grid→equirect (previously unused and
   unpinned) with the per-patch dateline unwrap; pole pinch + pole
   wrap seam accepted-and-pinned (§36).
3. Sampling state as fixed constants, not knobs (Invariant 10); glTF
   sampler wraps other than REPEAT are noted and sampled REPEAT.
4. The no-gamma color-space stance extends to texels (§36): authored
   values pass through, same as flat colors since Phase 1.
5. system.json carries OPTIONAL per-body `texture` paths read
   DEMO-side; the headless sim loader ignores them (test-pinned) — no
   schema version, no save impact, no Sim↔Rendering coupling. Sample
   art generated at first run beside the file; user PNGs win.
6. `LoadedMeshPart` gained an optional `BaseColorTexture` parameter —
   additive, but it touches the round-4 API ratified two days ago, so
   flagged; the round-4 "texture channel dropped" pin is SUPERSEDED
   for the baseColor channel only (now loads; everything else still
   notes).
7. Demo-visible changes to ratified demos: Phase2 bodies spin; Phase6
   pane width capped (a long model path grew the pane across the
   screen — found by the capture harness); Phase6 sample .glb
   regenerates every run.

**UAT (Noah)**: (1) `dotnet run --project demos/Demo.Phase2` — Focus
buttons + zoom: six distinct textured planets, spinning under warp
(watch Terra turn with '.'); replace any PNG under the output
`textures/` dir to re-skin a body. (2) `dotnet run --project
demos/Demo.Phase9` — press **O** (textured acceptance orbit), zoom out
to the graticule planet: grid lines continuous across all patch seams,
no dateline smear; **2** repeats at 1e11 m, **T** toggles the old
checker. (3) `dotnet run --project demos/Demo.Phase6` — the sample
rocket's hull is textured; optionally `-- path/to/model.glb` with any
textured model. *Remote-UAT evidence (deterministic auto-driven
captures at 2400×1350: 10 frozen frames BIT-IDENTICAL at 1e8 AND 1e11
with the textured LOD sphere; dateline/pole/spin-direction convention
shots; all planets; textured vessel):
https://claude.ai/code/artifact/7e638c3c-b68f-4795-9c7c-01574792b383 —
PASSED 2026-07-24.*

## Phase 6 round 4 — glTF mesh loading — UAT PASS (Noah, 2026-07-22)

**UAT verdict (Noah, 2026-07-22): "All things look good from the uat"
— PASS.** The five queued decisions below stand RATIFIED (no vetoes;
flag before changing any of them). Round 4 is closed: scope ruling →
proposal → implementation → 13 acceptance pins → adversarial review
(8/8 confirmed findings fixed red-first) → remote-UAT evidence →
Noah's UAT.

Noah ruled (2026-07-20, via AskUserQuestion): next scope is **glTF mesh
loading**, chosen from the four remaining contract candidates (over
per-planet image textures, audio, input rebinding). SharpGLTF is the
pre-approved dependency ("Mesh loading (Phase 6 only): SharpGLTF").
Standing execution rules reconfirmed by Noah in the same message: use
workflows to speed progress, but agents pinned to **opus/sonnet only —
never fable/default**; Noah handles UAT and wants each UAT step made
clear.

What shipped (same session, design record in
docs/PROPOSAL-GLTF-MESH-LOADING.md, numerics PRECISION.md §35):
`GltfMeshLoader.Load(path)` in Engine.Rendering (SharpGLTF.Toolkit
1.0.6) → `LoadedModel` = per-primitive parts (`MeshData` + flat
`Material`) + honest `Skipped` notes. Pure CPU, fully headless-tested;
no textures/PBR — baseColorFactor → Lambert, KHR_materials_unlit →
Unlit, everything else dropped WITH a note. Node transforms bake
child-first in double (§35); mirrored (negative-determinant) nodes flip
winding; missing normals→flat, missing UVs→zero, both reported.
Demo.Phase6 (new, in the solution): authors a sample rocket .glb at
first run — one fin is a MIRRORED node — or loads any user model via
`-- <path>`. **313 tests green** across all 4 projects (294 at round-3
close; +19 glTF pins — 13 acceptance + 6 from the review below).
Additive only — no existing public type touched.

Adversarial review wf_74e407e9-9ce (the ratified shape: 3 opus finders
— contract / numerics / test-honesty — + 1 high-effort sonnet refuter
per deduped finding, worktree-isolated; 11 agents, ~0.67M tokens):
8 raw findings, **8 confirmed, 0 refuted**, all fixed same session,
red-first where testable:
1. [major] The demo's mirrored-fin "winding rule, live" check COULD NOT
   FAIL — the fin was a double-sided plate (both windings authored), so
   a broken flip renders it correctly from every angle. Fixed: fin is
   now a CLOSED thin prism; the flip mutant measurably alters exactly
   that fin (localization figure in the evidence artifact). Measured
   honesty: the visual change is subtle (≤13/255 across a yaw sweep),
   so demo/notes text now states the ENFORCEABLE guarantee is the unit
   suite's mirror pins (mutant killed, sha-verified restore), and the
   eyeball check is "all four fins identical".
2. [major] The inverse-transpose normal pin was VACUOUS (axis-aligned
   fixture — the plain world matrix passes it) → tilted-plane +
   non-uniform-scale fixture that asserts its own discriminating power;
   plain-matrix mutant KILLED.
3. [major] Hierarchy composition order was unpinned → nested
   non-commuting fixture (child-first, row-vector); the double-vs-float
   compose is honestly rescoped in §35 as documented-not-pinned (not
   output-observable at these scales).
4. [minor] §35 claimed TRIANGLE_FAN decode was test-pinned — it was not
   → fan pin added; §35 wording corrected to record the near-miss.
5. [minor] §35 "bit-exact at identity" was FALSE for normals
   (renormalization shifts unit-in-float normals ~1 ULP) → verbatim
   identity fast path in the loader; pinned bitwise RED-FIRST with a
   searched-for normal renormalization provably moves.
6. [minor] The flat-normal bake's winding flip had no mirror coverage →
   mirrored no-normals pin.
7. [minor] The texture-channel `Skipped` note (the no-textures honesty
   mechanism) was never exercised → embedded 1×1 PNG fixture pin.

Decisions (RATIFIED by the PASS above):
1. `Load(string path)` only — no Stream overload until something needs
   it (Invariant 10).
2. `Skipped` notes as the honesty mechanism for dropped content
   (vs throwing on unsupported features — rejected as hostile to
   real-world files).
3. Sample vessel generated at first run beside the executable — the
   repo carries no binary assets; tests author all fixtures in-test
   through SharpGLTF's writer.
4. Loader lives in Engine.Rendering beside MeshData (a new
   Engine.Assets project rejected as structure for its own sake).
5. Review stances now in §35: identity bake is a VERBATIM copy
   (fast path); double-precision compose documented-not-pinned;
   winding-rule enforcement is suite-side, demo shows the path live.

**UAT (Noah)**: (1) `dotnet run --project demos/Demo.Phase6` — press
**O**: the sample rocket at 8 m should read clean (colors, four
IDENTICAL fins, green beacon glowing unlit, smooth shading, nothing
missing or inside-out). (2) Press **2** — the same scene at 1e11 m,
zero jitter (R freezes the tumble for a close look). (3) The real
test, optional: any .glb/.gltf you have —
`dotnet run --project demos/Demo.Phase6 -- path/to/model.glb` — parts
and any skipped notes appear in the pane. *Remote-UAT evidence
(auto-driven deterministic flight, 29 captures at both scales;
10 frozen consecutive frames BIT-IDENTICAL at 1e8 AND 1e11 — max
channel delta 0; mirrored-fin mutant comparison at matched pose with
amplified-difference localization):
https://claude.ai/code/artifact/fa42f14d-532b-4410-9673-4e99c2183b01 —
verdict: PASS (recorded at the top of this entry).*

## Phase 6 round 3 — analytic AA orbit lines — UAT PASS (Noah, 2026-07-20)

**UAT verdict (Noah, 2026-07-20, via AskUserQuestion against the
round-3 evidence artifact): "PASS".** Both queued decisions stand
RATIFIED: (1) the line weight constants (0.75 px core + 1.0 px
falloff, internal); (2) lines alpha-blend against prior frame content
(depth read-not-written, unchanged). Round 3 is closed; the line-AA
residual logged at round 1 is fully discharged.

Scoped by Noah directly off the round-1 PASS: "would it not be cheap
to just do high quality AA on the orbit lines? Like the things the
user will care about most are the lines, the gizmos, and the stats" —
promoting the residual the round-1 verdict logged. Assessment given
first: gizmos and stats are ImGui primitives and were already
anti-aliased; the GL orbit polyline was the only aliased element, and
analytic AA is the standard cheap fix with no sample-count ceiling.

What shipped: DrawPolyline renders instanced screen-space quads with a
smoothstep alpha edge (core 0.75 px + 1.0 px falloff — PRECISION §34);
LineSegmentPacker packs camera-relative endpoint pairs (Invariant-2
chokepoint, zero-length segments skipped, 6 pins); homogeneous-space
near-plane clip in the vertex shader (at close zoom half the loop is
behind the camera); square caps cover joins under the ¼-px chord
budget. Public API unchanged (Invariant 9 untouched) — all demos'
lines upgrade for free. 4× MSAA retained for mesh silhouettes.

294 tests green across all 4 projects (288 before this round — the
"285" stated at the Phase 9b close was a miscount of the same suite,
corrected here per the running count-honesty convention; +6 packer
pins this round).

Decisions to ratify or veto:
1. Line weight constants (0.75 px core + 1.0 px falloff, internal
   constants, not public API).
2. Lines alpha-blend against whatever was drawn before them in the
   frame; demos already draw bodies first, and lines still hide
   behind planets (depth read-not-written, unchanged).

**UAT (Noah)**: any demo with an orbit line, zoom close — the line
should be smooth at every angle, including with your eye right next
to it, noticeably beyond the round-1 MSAA result. *Remote-UAT
evidence (round 3 section on top of the round-1 page; three fresh
runs at matched resolution — old renderer, new renderer, new with
MSAA forced off; measured line intensity levels 4 → 207, and 197
with MSAA off, proving smoothness is analytic):
https://claude.ai/code/artifact/44200c4d-ec57-44cc-adee-39bf908fa99e —
verdict pending.*

## Phase 9b — terrain & sea level — UAT PASS (Noah, 2026-07-16)

**UAT verdict (Noah, 2026-07-16, via the evidence artifact): "PASS".**
With it, everything this entry queued stands RATIFIED: PUBLIC
SurfaceRadiusAt as THE surface of record, splashdown = plain touchdown
at the water radius (no new mode), LANDED recording nothing about
water-vs-land, opaque tinted-Lambert water, the noise design
(deterministic fractal value noise, hard amplitude bound), and the two
documented stances kept from the review record (sub-cell relief
outside the §31 metric; valleys below datum get denser air). The veto
window on the addendum decisions is closed.

Started on Noah's Phase 9 round-2 PASS + "sea level and of course
topology" (9b was pre-cleared "after stage 1 UAT" with its data package
ratified in advance). What shipped: TerrainModel (deterministic fractal
value noise, hard amplitude bound), CelestialBody.Terrain /
SeaLevelAltitude / PUBLIC SurfaceRadiusAt = max(solid, water),
touchdown against the surface of record (sphere-only fast path
bit-identical to Phase 7 — prior suite green unchanged), save v4,
terrain-displaced LOD patches (drawn mountains ARE the physics
mountains, pinned bit-level), ocean as a second LOD sphere, and
Demo.Phase9b (the Phase 7 flight over a 6 km-amplitude Terra with an
ocean). PRECISION §33. 285 tests green.

Addendum decisions applied as proposed (ratified by the PASS above):
LANDED records nothing about water-vs-land (game reads h vs seaLevel);
water is opaque tinted Lambert (no transparency).

Adversarial review wf_5fa90467-6b7 — FIRST under the new policy (one
workflow; 3 opus finders + 1 high-effort sonnet refuter per finding;
13 agents, ~1.0M tokens ≈ a third of the old shape): 10 raw findings,
6 confirmed (one a formal POSITIVE verification of the amplitude-bound
and lattice-range math), 4 refuted. Fixed same session, red-first:
1. [major] Acceptance (h) was entirely unpinned → bit-identity test
   between a terrain world and its terrain-stripped twin (states,
   peaks, forced-entry tick over a 40 s reentry segment).
2. [major] The tunnel-then-snap mutant survived (crossing check
   reverted to the datum sphere passed all 8 pins — the snap silently
   re-elevated) → anti-tunneling assert in the descent loop; mutant
   KILLED, sha-verified restore.
3. [minor] FeatureScale had no lower bound: double→int SATURATES on
   .NET, silently collapsing the finest octave → Validate rejects
   finest-lattice coordinates ≥ 2²⁴ (test-pinned).
4. [minor] Horizon cull ignored terrain amplitude — limb peaks could
   pop out of existence → cull widens by √(2A/R), matching the split
   metric's amplitude slack.
5. [minor] Hash 3D-dependence unpinned (a z-independent field passed)
   → mirrored-coordinate pin.
Refuted, kept on the record: sub-cell terrain relief is outside the
§31 metric's bound (documented visual stance); valleys below datum
get denser air (ratified datum consequence); edge-normal C0 seams
(documented lighting-only approximation); acceptance (i) second half
stays visual.

**UAT (Noah)**: `dotnet run --project demos/Demo.Phase9b` — the
Phase 7 walk, but the ground is real: D deorbits, ride the entry, the
pane shows AGL and whether the site below is highland or ocean;
touchdown lands ON the topology (or splashes at sea level). T takes
off again. *Remote-UAT evidence (auto-driven flight: night splashdown,
warp to dawn while LANDED, daylight takeoff over the sunlit ocean):
https://claude.ai/code/artifact/a23fca6e-0085-407c-9452-a4a01451f7bd —
verdict: PASS.*

## Phase 9 — rounds 1 & 2 PASS (Noah, 2026-07-16)

**Round 2 verdict: PASS** — "Things look good let's continue" (Noah,
2026-07-16, on the round-2 evidence), reconfirmed by the Phase 9b UAT
PASS, whose demo flies the same surface pattern and camera
up-alignment end to end. The known moiré-at-grazing item drew no
objection and stands accepted as documented (§32).

**Round 1 UAT verdict (Noah, 2026-07-16, via the evidence artifact):
"Pass" — the five queued decisions stand RATIFIED.** Two feature notes
came with it, built same-day as round 2 (d1cea52 + the 24 px tweak):
1. "solid blue... hard to determine perspective" → body-fixed
   procedural checker (fragment reads the raw normal = body-fixed
   direction; cells auto-size to ~24 px via fwidth cascade; ±17.5%
   albedo; no assets — the UAT-promoted procedural cousin of the
   Phase 6 "per-planet textures" candidate). PRECISION §32. Known
   item for the round-2 verdict: mild moiré at grazing mid-distance.
2. Camera "should follow the planet's forward vector [in atmosphere]
   ... universal down when orbiting" → MapCamera.UpVector (new
   Engine.Platform API; default bit-preserves the ratified Phase 3
   orientation, test-pinned) + QuatD.FromToRotation (new Engine.Core
   API, test-pinned incl. antiparallel); demos blend radial→world up
   by focus altitude + zoom distance. 276 tests green.
Round-2 evidence at the same artifact URL (label round2-pattern-camera).

**Future scope logged (Noah, same message): "sea level to some
planets and of course topology."** Topology = Phase 9b, already
parked-with-data-pre-ratified and cleared to start once round 2
passes. Sea level: designed as a 9b addendum in
docs/PROPOSAL-TERRAIN-LOD.md (water sphere at R + seaLevel, splashdown
= touchdown at the water radius, atmosphere datum untouched, two
decision points flagged for the 9b ruling round).

## Phase 9 (round 1 detail) — IMPLEMENTED 2026-07-16

Stage 1 of the approved proposal: LodSphereGeometry (pure cubed-sphere
quadtree) + LodSphereRenderer (GL lifecycle), Demo.Phase9 (THE
architecture test grounded on a SPINNING body), Demo.Phase7/8 swapped
off the 256×128 UV-sphere workaround (ground ring deleted). Numerics:
PRECISION.md §31. 271 tests green (Rendering 65 of them; an earlier
count of 279 mistakenly included 8 refuter probe tests since deleted).

One more finding class surfaced by the remote-UAT capture itself, all
demo-side, all fixed before the evidence record (95ff44e, 9c4abb2):
the acceptance auto-orbit inherited Phase 1's world-yaw circle and sank
underground on a planet (altitude +5.3 → −2.4 m over half a turn); a
manual 6 km zoom parked the camera at −77 m the same way (manual camera
now radially clamped to a 1.5 m floor); and the scene opened at the
terminator in near-darkness (spin now starts at local noon). Engine
geometry needed no changes; also noted engine behavior: a below-surface
camera collapses the horizon cull to ~2 patches — never legitimate,
left as-is. *Remote-UAT evidence:
https://claude.ai/code/artifact/602f1a24-8b06-4200-8460-c027e1bb0902 —
the round-1 "Pass" above was given against this artifact.*

Decisions to ratify or veto:
1. Grid 17×17 (N=16); split 1.0 px / merge 0.45 px hysteresis; depth
   cap 20 (budget choice — precision shrinks with depth); patch budget
   640 as a HARD cap; horizon culling.
2. Selection is GREEDY, largest projected error first (replaces the
   draft's depth-first walk whose budget check overshot — see review).
   Under a binding budget, splits go to the worst errors first.
3. Skirts cover neighbors up to 10 LOD levels coarser (4× margin),
   emitted double-sided; split state survives horizon culling.
4. Public API: LodPatchId / LodPatch / LodSphereGeometry /
   LodSphereRenderer in Engine.Rendering; renderer stays Sim-free
   (demos pass the spin quaternion from BodyRotation.OrientationAt).
5. Demo.Phase9 shape: Terra-radius body spinning at 600 s period, 1 m
   cube grounded at the body-fixed +Z equator point (axis-aligned so
   an axis-aligned cube sits flush — review-corrected), scenes at 1e8
   and 1e11 m, O = 5 m acceptance auto-orbit.

**Adversarial review wf_e321b7ba-c62 — and a cost incident.** 3 finders
ran; the refuter stage died on Noah's USAGE LIMITS (13 of 41 agents
completed; the run contributed to an unplanned ~$20 spend). Outcome
handled at near-zero further cost: 4 findings confirmed by surviving
refuters, 14 left unverified were triaged INLINE by the contractor.
Verdicts: 9 confirmed-and-FIXED (all red-first where testable) —
  1. Patch budget was NOT a hard cap (DFS overshoot up to ~40%; the
     old pin only looked at a face-center camera) → greedy selection,
     repinned at cube-corner cameras across three budgets.
  2. Demo.Phase9 cube tilted 11.65° off local vertical (13 cm corner
     gap at the 5 m orbit — would have read as an LOD failure at UAT)
     → grounded at the axis-aligned +Z point.
  3. Hysteresis pin was VACUOUS (monotone zoom cannot detect
     hysteresis removal — merges are geometrically impossible there)
     → direct band-hold pin; both hysteresis-deleting mutants KILLED.
  4. Winding/double-sidedness unpinned (an index swap hiding half the
     planet survived) → outward-winding pin + combinatorial
     reversed-twin pin (orientation-vs-radial is exactly degenerate
     for skirts: cube-face grid lines are great circles).
  5. Acceptance (a)'s vessel-to-ground-gap pin was never written →
     GroundGap_UnderFiveMeterCamera_WithinSplitBudget.
  6. Skirt 2-level coverage too shallow (measured deltas 4 default /
     9 starved) → skirts now cover 10 levels with 4× margin, pinned.
  7. Horizon-cull excursion silently discarded held splits (LOD pop
     with a body spinning under a fixed camera) → split state
     retained for untouched subtrees.
  8. boundRadius used R·sin(a), 149 km short of the chord at depth 0
     → chord form 2R·sin(a/2).
  9. Same-depth seams rely on skirts, not vertex identity (float
     divergence ~patchScale·2⁻²⁴) → §31 records it as load-bearing.
5 accepted with documentation or no action: the 1 m metric floor
(≤1 px holds for viewing ≥ 1 m; demo cameras floor at 2 m — §31),
Demo spin accumulated per-frame (Phase 1 precedent, render-side only),
child-traversal-order mutants surviving (any fixed order is valid;
run-to-run determinism is the pinned property), §31 referenced before
the docs commit (closed by this commit), Invariant-2 routing being
grep-only. 1 agent-refuted (the acceptance-(b) double-precision pin
mischaracterization).

**Process change (standing; amended by Noah same day):** Noah's
ruling — "You can use workflows if youd like just one at a time. Its
more efficient to use sonnet and opus agents instead of fable." So:
at most ONE workflow in flight, agents pinned to sonnet/opus via
explicit model overrides (never the fable default), inline review
remains the cheap default for small diffs.

**UAT (Noah)**: `dotnet run --project demos/Demo.Phase9` — press O and
watch the cube ride the spinning ground at 5 m (no jitter, gap, or
slide), scroll out to the full planet and back (no cracks/pop), press
2 and repeat at 1e11 m. Then Demo.Phase7: the reentry/landing looks
the same but the ground at touchdown is now the real surface (no
floating, no "surface" ring). A remote-UAT capture artifact follows.

## PROPOSAL — near-surface visuals & terrain (Phase 9 / 9b) — RULED (Noah, 2026-07-16)

**Rulings (via AskUserQuestion, all as recommended): (1) stage 1
APPROVED as Phase 9 — implementation begins under the standing
workflow; (2) 9b PARKED until stage-1 UAT ("Later — after stage 1
UAT"); (3) 9b's data package pre-ratified (Terra ~6 km / Luna ~4 km,
amplitude < atmosphere top, sea-level datum, save v4 with v3 rejected)
so 9b needs no further ruling to start; (4) SurfaceRadiusAt will be
PUBLIC when 9b builds it.**

Noah said "continue"; the last Noah-originated open question on the
queue was the Phase 7 UAT observation "near-surface terrain/LOD
visuals". Per the standing pattern for new engine scope, NO CODE was
written — docs/PROPOSAL-TERRAIN-LOD.md is the deliverable, proposed as
**Phase 9** (chunked LOD sphere, rendering-only, contract-safe) with a
separately-gated **Phase 9b** (analytic heightfield — amends the
ratified "surface = analytic sphere" decision, so it needs Noah's
explicit yes even under the delegation). Five open questions at the
doc's foot; question 3 now carries the save-schema cost (v4, v3
rejected) that stage 2 would incur.

Adversarial review wf_38cbf671-bbe (3 finders: contract / numerics /
honesty, 2 refuters per finding, 55 agents): 26 raw findings, 9
distinct confirmed (majors: missing body-rotation term in the patch
composition — mountains would sit inertially frozen while LANDED
vessels ride the spin; two acceptance criteria pinned to FP32-ULP /
double-ULP bounds LOD geometry cannot deliver; depth-cap rule wrong by
2¹⁰ and inverted; silent save-v4 cost; misleading touchdown-cost
gating aside. Minors: ~10× tessellation overstatement, sag-metric
imprecision, insufficient oscillation pin, unguarded amplitude-vs-
atmosphere property). ALL corrected in the doc before it reached this
queue, each marked *(review-corrected)* in place. 7 refuted (notable:
"airless terrain touchdown broken" — misread of a cost aside, the
normative design was already ungated; "1 px budget vs patch cap
irreconcilable" — quantitatively false, screen-space-error selection
is self-limiting).

## Phase 6 round 2 — physics warp cap 4x → 100x (2026-07-15, delegated)

**UAT verdict (Noah, 2026-07-16, via the remote-evidence artifact):
"PASS" — the six decisions below RATIFIED ("Regarding the decisions
they seem good"; no vetoes).** One UAT note, not a defect: the
staged-away booster's trajectory line is "just visually busy" after
separation — wants a way to hide it. Addressed same session, demo-side
only: **B** toggles the booster trajectory line in Demo.Phase8
(default ON so the separation "watch the lines diverge" beat still
reads; markers stay so the booster remains findable). Logged as a
Phase 6-class irritation satisfied; an ENGINE-side per-vessel
line-visibility setting stays out (orbit-line drawing is demo/game-side
by the Phase 3 ratified split).

Noah said "pick up the highest-value unblocked item under the standing
delegation". That item: the warp-cap question parked at Phase 7 UAT,
promoted to a logged irritation by Phase 8 (a reentering booster clamps
GLOBAL warp to 4x for a multi-minute descent — flagged in the proposal
and at UAT close-out). Full numerics record: PRECISION.md §30.

**FLAG — this amends a ratified decision.** Phase 4 decision 2 ("physics
warp limit = 4x") is superseded: `MaxPhysicsWarpFactor` is now **100**.
The amendment is safe by construction — warp multiplies substeps, never
substep length, so every documented accuracy number is warp-independent
— and the old "4 substeps/tick" budget predated measurement (§30: full
cap with 4 worst-case vessels ≈ 60 µs of the 20 ms frame, ~0.3%).

Decisions to ratify or veto:
1. **Cap = 100**, chosen because it sits exactly on the TimeWarp ladder
   (UI can request it directly) and because the honest bound is command
   latching for POLLING autopilots, not CPU: per-frame steering (the
   style all demos/tests use) updates once per Advance — every 2 s of
   sim time at the cap vs 0.08 s at the old 4x. Exact-tick control via
   the public scheduler works at any warp regardless, so this is a
   feel/QoL bound, not a hard one (review-corrected wording).
2. **Internal ≤4-tick chunking** (`PhysicsChunkTicks`, private): while
   any vessel integrates, Advance splits jumps to the ORIGINAL Phase-4
   cadence, so the SOI safety net / touchdown / event checks are no
   coarser at 100x than the ratified 4x behavior. Pinned bit-exactly:
   Advance(100) ≡ 25×Advance(4) across a live Luna SOI handoff, and
   ≡ 100×Advance(1) with drag+thrust+peaks live (PhysicsWarpCapTests);
   the chunk cap is red-checked (mutant killed). Rails-only advances
   remain one analytic jump — 1e6x rails warp never iterates.
3. **A const, not a knob**: no configurable cap property (Invariant 10 —
   nothing needs it; a game-side setting can be proposed if the game
   ever wants machine-dependent caps).
4. Demo warp-clamp strings now derive from the constant (Phase 4/7/8);
   flight profiles and ratified demo behavior untouched.
5. **Depletion-throw semantics changed at warp > 4** (the one behavior
   regression, caught by the review — my first draft of this entry
   claimed the opposite): Advance commits each ≤4-tick chunk as it
   goes (exact-tick events require it), so a depletion throw discards
   only the failing chunk; at 100x up to 96 ticks of the call stand
   committed. Per-call "throw ⇒ nothing happened" was already
   conditional pre-change (an event splitting the window partially
   committed), but the no-event case WAS fully atomic and now is not.
   Ruled: document honestly rather than restructure — the committed
   prefix is bit-identical to a clean run (test-pinned at the cap),
   both demos' catch blocks only cut thrust and never relied on
   rollback, and callers can diff SimClock.TickCount. Full record §30.

**UAT (Noah)**: Demo.Phase8 — press L, follow NEXT; after separation,
warp with '.'. The booster reentry that previously crawled at 4x now
runs at 100x (clamp readout in the pane header) and is over in seconds;
the burn-up Remove still un-clamps to 1e6x that instant. Demo.Phase7's
D-deorbit reentry likewise. 243 tests green (Sim 143 of them).
*Remote-UAT evidence published 2026-07-16 (Noah away from keyboard):
auto-piloted Demo.Phase8 flight record with framebuffer captures and
pacing log — https://claude.ai/code/artifact/58238b47-25d5-4bbf-bbd3-923c068c0c5e
(harness lived in a throwaway worktree, never committed). Verdict
above: PASS.*

Adversarial review wf_fb5afbc0-9f1 (3 finders — invariants / numerics-
claims / test-honesty with live mutation probes — + 2 refuters per
finding, 27 agents): 12 raw findings, 4 confirmed, 8 refuted. All four
confirmed were DOCUMENTATION-HONESTY defects in my own first-draft §30 /
comments, fixed same session before this entry was committed:
1. [major, two lenses] "Depletion-throw atomicity IMPROVED" was FALSE —
   see decision 5 above. Fixed: honest §30 item 3, Advance XML throw
   remarks, both demos' "mutates nothing" comments corrected, and a new
   pin (DepletionThrowAtMaxWarp_DiscardsOnlyTheFailingChunk: committed
   prefix ≡ clean run bit-exactly, whole chunks only). The refuters also
   proved per-call atomicity was already broken pre-change whenever an
   event split the window — the warp-1 pin only ever covered one chunk.
2. [major] "raising warp changes wall-clock speed only, bit-exactly at
   any warp" overclaimed: true on the same 4-tick grid always, true
   across grids only in crossing-free windows (warp 1 samples the SOI
   net between grid points). All four doc sites reworded to the precise
   scope.
3. [minor] Command-latching rationale overstated — see decision 1.
Notable refuted findings (correct behavior, kept): PhysicsChunkTicks=2
mutant survives the suite BECAUSE any fixed chunk grid is internally
consistent — the pinned claim is cap-independence of cadence, not the
literal 4 (the 4 is the ratified-behavior anchor, documented not
pinned); the rails-only fast path (1e6x never iterates) is stated as
rationale, not a pinned guarantee.

## Phase 8 — IMPLEMENTED 2026-07-13 (rulings given by Noah directly)

**UAT verdict (Noah, 2026-07-13): "Things look good" — PASS.** The five
implementation decisions below and the demo flight profile stand
RATIFIED (no vetoes; flag before changing any of them). Phase 8 is
complete: rulings → implementation → acceptance (a)–(g) → adversarial
review (3 confirmed findings fixed with mutant-killing tests) → UAT.

Noah answered the proposal's four open questions in-session, all as
recommended: **approved as Phase 8**, **peak readouts IN** (save v3, v2
rejected without migration), **SetMassProperties policy-free** (increases
allowed — future refuel needs no API change), **momentum-conserving
split**. Question 5 (names) drew no veto — `Separate` /
`SetMassProperties` / `Remove` stand, veto still open.

Shipped same session: the three chokepoint ops, per-substep peak q /
heat-flux readouts (§28–§29), save schema v3, acceptance (a)–(g) all
test-pinned (236 tests green), and Demo.Phase8 (two-stage ascent with a
booster burn-up rule driven by the ENGINE's peak-heat readout). The
wf_ada46826 ExecuteManeuver registration guard is in and red-checked —
the guard was temporarily deleted to confirm acceptance (d) fails
without it, then restored.

Implementation decisions to ratify or veto (beyond the four rulings):
1. Debris enters PHYSICS **before** Register, so registration never
   predicts a transition event from the placeholder elements.
2. The touchdown-crossing substep is excluded from peak sampling (its
   state is below the analytic surface — §29); peaks freeze on mode
   exit and survive on a Removed vessel's handle for post-mortem reads.
3. Touchdown callbacks skip vessels a handler already Removed in the
   same chunk (a handler may Remove a later entry of the same batch).
4. Engine.Platform.Tests now references Engine.Sim (test-only; the
   acceptance (b) determinism run drives a Sim scenario through
   HeadlessLoop twice). Engine.Platform itself stays Sim-free.
5. Demo flight profile (pinned in TwoStageAscentScenarioTests):
   MECO→coast→stage above the atmosphere, horizontal-lock stage-2
   insertion (prograde insertion buried Pe at −2,700 km), Pe target
   160 km, burn-up threshold 5e8 heat-proxy units.

Adversarial review wf_d227e0a1-a6f (3 finders with distinct lenses +
2 refuters per finding; the numerics/persistence finder returned zero
findings): 4 findings, 1 refuted, 3 confirmed — all MINOR, all the same
class: documented Phase 8 guarantees whose tests couldn't detect their
removal. The refuters proved each empirically (applied the hypothesized
mutation, full suite stayed green). All three fixed with pinning tests,
each verified to KILL its mutant via a scripted apply→test→revert pass:
1. Peak sampling's DragArea-independence (every peak assertion used
   DragArea > 0) → Peaks_TrackForZeroDragAreaVessel.
2. Peaks frozen across PHYSICS→RAILS exit (only the LANDED exit was
   pinned) → Peaks_FrozenAcrossSwitchToRails.
3. The touchdown-invoke guard / "Remove is legal from Touchdown
   callbacks" contract (no test had a handler remove a same-chunk
   sibling) → Touchdown_HandlerMayRemoveSiblingLandedInSameChunk.
Refuted: "re-registering a removed vessel resurrects its maneuver
events" — that is the ratified point-in-time registration semantics
(the guard checks membership at fire time), not a defect. 239 tests.

**UAT (Noah)**: `dotnet run --project demos/Demo.Phase8` — press L,
then just follow NEXT. The full profile flies itself: watch the two
orbit lines diverge at separation, Tab to follow the booster, warp
with '.' (stops at the exact entry tick, re-clamps to 4x), watch its
live q/heat + running PEAKS in the pane, and the burn-up log line when
the rule Removes it — warp un-clamps that instant. Post-mortem peak
readouts stay in the pane.

## Phase 6 UAT round 2 — Demo.Phase4 usability (Noah's feedback, 2026-07-13)

Noah's round-1 findings on Demo.Phase4: (1) "can't move the camera or
anything", (2) "can't tell where the Ap is going", (3) asked for a
KSP-style gizmo (prograde/retrograde/normal/antinormal, etc.).

Root causes: Phase 4 was the last demo on the Phase-0 FLY camera
(hold-RMB mouselook + WASD at 10 m/s against a 6,771 km orbit) while
every demo Noah has UAT'd recently (3 and 7) uses the MAP camera —
same mouse gestures, opposite outcome: RMB-drag spun the view off the
vessel and scroll changed fly speed invisibly. And the pane's Ap/Pe
readout was rails-only, so it vanished during the very burn the
acceptance script says to watch ("watch Ap climb").

Round-2 rework (demo-side only, no engine changes; 225 tests green):
1. MapCamera replaces DebugFlyCamera (RMB-drag orbits the vessel,
   scroll zooms, V resets the view — Phase 3/7 muscle memory).
2. Ap/Pe markers with live km readouts on the orbit line in BOTH
   regimes (hyperbolic legs show Pe only), plus live a/e/Pe/Ap in the
   pane during physics burns.
3. PNR burn gizmo: the six ManeuverFrame directions (the ratified
   Phase 5 PNR convention) drawn as labeled rays from the vessel;
   keys 1–6 select, F burns along the selection (was prograde-only).
4. Robustness while there: Demo.Phase4 had NO propellant floor and no
   catch around Advance — a long enough burn would have crashed the
   app on the integrator's depletion throw. Same floor + catch
   convention as Demo.Phase7 now.

BOUNDARY FLAG for Noah: the contract (Phase 5) puts the draggable
maneuver-node editor game-side, explicitly not the contractor's. This
gizmo is a demo-side direction display + burn selector, not a node
editor. If you want the full draggable KSP gizmo as ENGINE scope,
that's a contract amendment — say so and it becomes a proposal.

**Re-UAT (Noah)**: Demo.Phase4 is relaunched. RMB-drag + scroll should
feel like Phase 3/7. Press P, select directions with 1–6, hold F —
the Ap marker slides along the live line with its altitude readout.
Then the round-1 steps still stand: smooth lines when zoomed (MSAA),
L → warp to Luna SOI → zoom the hyperbolic leg (line through vessel).
Adversarial review of this rework runs when the UAT round settles.

**Round 2 verdict (Noah): "I think pass?"** — logged as provisional
PASS. One finding: "not enough force to see a change on any of the
normals". Not a defect — 5 kN × 30 s ≈ 75 m/s Δv tilts a 7.7 km/s LEO
plane ~0.6° (plane changes cost ~10× a prograde burn for the same
visual); the demo just had no way to push harder. Round 3: throttle
added (- halves, = doubles; 1.25–80 kN, default 5 kN unchanged) and
demo vessel vₑ raised 3000 → 9000 (NTR-ish) so an 80 kN plane change
doesn't hit the propellant floor in under a minute. At 80 kN, 30 s
buys ~9° of visible plane tilt. Demo-side data only; 225 tests green.

## PROPOSAL — vessel lifecycle & mass properties (staging / burning-up support) — AWAITING NOAH (2026-07-13)

Noah said "continue"; the only unblocked queue item was the interface-first
proposal for the hinted game direction (staging, burning-up rules). NO CODE
WRITTEN — docs/PROPOSAL-VESSEL-LIFECYCLE.md is the deliverable, proposed as
**Phase 8**. The engine gap it fills: `Separate` (momentum-conserving
physics-mode stage split), `SetMassProperties` (the mass/vₑ mutation
primitive behind jettison, engine swaps, future refuel), `Remove` (the
missing inverse of Register — what a game burning-up rule actually calls),
and optional peak-q / peak-heat readouts (Touchdown precedent; costs save
schema v3, v2 rejected without migration). Staging logic, destruction
thresholds, and fuel tanks all stay game-side. Five open questions at the
doc's foot need rulings before any implementation starts.

Adversarial review wf_ada46826-c17 (3 opus finders with distinct lenses +
2 opus refuters per finding): 12 findings, 10 refuted, 2 confirmed — both
the SAME defect through two lenses: the draft passed off Remove's maneuver
no-op as the "existing rails-only skip", but that skip is MODE-based; a
vessel removed while on rails would have executed the burn and re-armed a
zombie transition event. Doc corrected: ExecuteManeuver needs a NEW
registration guard, now stated explicitly (acceptance (d) pins it).

Phase 6 round-1 UAT passed 2026-07-16 via the remote evidence artifact
(see its section below).

## Phase 7 — Atmospheres, rotation, landing (implemented 2026-07-12 night)

Scope approved by Noah with design delegated ("fold in body rotation…
choose what you think is best"); design record in
docs/PROPOSAL-ATMOSPHERES-LANDING.md, numerics in PRECISION.md §22–§25.
All six acceptance criteria test-pinned; 216-test suite green.

**UAT (Noah)**: `dotnet run --project demos/Demo.Phase7` and just follow
the pane's **NEXT** line — it reads the sim state and tells you the one
thing to do (D deorbit → warp to the exact-tick entry → ride the reentry
readout → touchdown → warp while landed → T takeoff). On-screen gizmos:
cyan ring + "Icarus" = the ship, green arrow = velocity direction and
magnitude, Pe/Ap markers with altitudes on the yellow orbit line, cyan
ring = atmosphere top. The orbit line gets the UAT-1 local-arc treatment
(passes through the ship at any zoom) and is drawn live during reentry
(the instantaneous drag-degrading conic). Also re-run Demo.Phase4/5 —
their behavior should be unchanged (orbits clear the new atmospheres).
First-UAT feedback (Noah, 2026-07-12): orbit line missed the cube at
close zoom (UAT-1 class — Phase7's line lacked the arc), no labels/
markers/velocity gizmo, instructions confusing → all addressed above.

Adversarial review wf_c4f034e1-cf8 (3 opus finders + 2 refuters each):
4 findings confirmed, 0 refuted, all fixed same session —
1. [minor→fixed] NextAtmosphereEntry boundary FP: a vessel ~1 ULP from
   the inbound crossing deferred the forced entry a whole orbit
   (elliptic k-ceiling overcount) or dropped it (hyperbolic) — rails
   through the atmosphere. Regression-pinned red-first; crossings within
   a tick of "now"/"now + a period" clamp to now.
2. [major→fixed] Demo.Phase7 never exercised the forced-entry event (the
   deorbit left it in physics all the way). The burn now ends with
   SwitchToRails, so the coast warps freely and the event demonstrably
   stops it at the entry tick.
3. [minor→fixed] Demo/UAT prose put the ~465 m/s co-rotation figure on
   the wrong frame (it is the INERTIAL touchdown speed; air-relative
   bleeds toward 0).
4. [minor→fixed] Test count corrected (216, was misstated as 220).

Decisions (RATIFIED 2026-07-13 under the standing delegation — Noah
walked the demo through three feedback rounds and continued without
vetoes; flag before changing):
1. **Advance semantics change** (the one existing-API behavior change):
   Advance re-clamps warp after events fire mid-call (forced atmosphere
   entry at 1e6× must not integrate the remainder at 1e6×) and now
   returns TICKS ACTUALLY ADVANCED, not the applied warp factor. All
   existing tests pass unchanged; Phase 4/5 demos use the return only
   for display.
2. **Uniform forced-entry rule**: even zero-DragArea vessels switch to
   physics at the atmosphere top (a DragArea change can never make an
   in-atmosphere rails state retroactively wrong).
3. **Policy-free landing**: every touchdown becomes LANDED (snapped
   radially, ≤ one substep of travel) with air-relative TouchdownSpeed
   recorded + Touchdown event; no engine destruction/threshold.
4. **Save schema v2** (rotation/atmosphere config, LANDED vessels,
   DragArea); v1 saves are rejected — no migration (no shipped saves
   exist).
5. **Demo.Phase3 quirk accepted**: its e=0.95 acceptance orbit dips to
   129 km inside Terra's new 140 km atmosphere, but that demo has no
   mode controller (rails visualization only) — left as-is to preserve
   the ratified acceptance shape.
6. system.json data choices: Terra N2/O2 (ρ₀ 1.225, H 8500, top 140 km),
   Ares thin CO2, Zeus deep H2/He (radius = 1-bar reference, no
   surface); Luna and Io-like tidally locked via data.

## Re-UAT results (Noah, 2026-07-12 night)

**UAT-1 PASS. UAT-2 PASS. UAT-3 PASS.** Object sits on its line at all
zooms with no handoff pop; labels/markers glued through resizes and
monitor moves; pane fully drawn at all sizes. The 7 decisions queued
below (4 under UAT-1, 3 under UAT-2/3) were RATIFIED 2026-07-12: Noah
delegated the call ("whichever you think works best") and the contractor
ratified all 7 — each is test-pinned, adversarially reviewed, and sits
under the passed UAT. Flag before changing any of them.
Line-AA: Noah ruled "leave for Phase 6" — stays a candidate, not UAT-4.

**New observation (Noah, not a failure): orbit lines alias ("a little
jagged") at closer zooms — no anti-aliasing.** Cause: the offscreen FBO
(single-sample renderbuffers, required for FP32 reversed-Z depth) draws
GL lines with hard edges. Clean fix when wanted: 4× multisampled
renderbuffers (glRenderbufferStorageMultisample) + the existing
EndFrame blit becomes the MSAA resolve — small, contained, no
post-processing stack (contract-compatible). GL_LINE_SMOOTH rejected
(legacy, driver-dependent, blend-order sensitive). Queued as a Phase 6
candidate per the contract's irritation-driven scope; Noah may promote
it to a defect (UAT-4) instead.

## Phase 6 round 1 — UAT PASS (Noah, 2026-07-16)

**UAT verdict (Noah, 2026-07-16, via the evidence artifact): "msaa is
better still not perfect but its better for sure. everything else
looks good" — PASS.** The round-1 scope choice and both deferral lists
stand RATIFIED. The residual observation is LOGGED as a future
Noah-scoped candidate (nothing built — irritation-driven scope only):
orbit-line AA beyond 4× MSAA. Options when/if scoped: bump the FBO
sample clamp above min(driver max, 4) (one line, but re-verify §26 and
driver support), or analytic anti-aliased lines (screen-space quads
with alpha falloff — a real feature, needs a proposal). 4× MSAA cannot
fully smooth 1 px GL lines; "better, not perfect" is its expected
ceiling.

Both scoped items shipped (PRECISION §26–§27): 4× MSAA on the offscreen
FBO (EndFrame blit = resolve; Invariant 4 untouched) and hyperbolic
local arcs (Demo.Phase4 wires the quarter-pixel splice in both regimes).
Adversarial review wf_be9744b4-de7: 1 confirmed (doc citation §26→§27,
fixed) + 3 refuted minors, two of which still earned free hardening
(budget>0 guard on the splice engage in both demos; hyperbolic cap-
degradation test added). 225 tests green.

**UAT (Noah)**: (1) Demo.Phase3 or Phase7 — zoom close to any orbit
line: previously-jagged lines should be smooth (MSAA). (2) Demo.Phase4 —
press L for the Luna transfer, P for physics, zoom the fly camera close
to the vessel on a hyperbolic leg near Luna: the line must pass through
the vessel (hyperbolic arc splice). Decisions to ratify: the Phase 6
round-1 scope itself and the two deferral lists (above).
*Remote-UAT evidence (2026-07-16, two auto-driven Demo.Phase4 runs at
identical camera poses — the before-run forces the FBO to 1 sample via
a worktree-only env switch; 8× pixel pairs plus the Luna flight:
SOI handoff → PHYSICS on the e=2.72 leg → line through the vessel at
250 m):
https://claude.ai/code/artifact/44200c4d-ec57-44cc-adee-39bf908fa99e —
verdict: PASS (recorded at the top of this entry).*

## Phase 6 — SCOPED AND STARTED 2026-07-13 (delegated continuation)

Noah said "lets continue" under the standing high-velocity delegation.
Scope chosen from the menu below, limited to logged irritations:
- IN: #1 orbit-line anti-aliasing (Noah's explicit Phase 6 ruling) and
  #3 hyperbolic local arcs (completes the UAT-1 fix class).
- DEFERRED, needs Noah: #2 input queue (no flight-feel complaints on
  record), #4 Span overload (no profiling evidence), #5 contract
  candidates (glTF/textures/audio/rebinding — game-direction calls),
  plus the two open questions from Phase 7 UAT: raising the 4x physics
  warp cap, and near-surface terrain/LOD visuals.

### The original menu (for reference)

Gathered from the contract plus everything the sessions made annoying:
1. **Orbit-line anti-aliasing** (Noah, re-UAT observation): 4× MSAA
   renderbuffers on the offscreen FBO; EndFrame blit becomes the resolve.
2. **Engine-side input command queue** (Phase 5 review): demos sample
   key state per frame; a real queue delivers presses at tick boundaries
   — promote if flying feels wrong in Phase 4/5 demos.
3. **Hyperbolic local arcs** (UAT-1 scope cut): flyby legs in Demo.4/5
   polygonalize at close zoom exactly like UAT-1 did — promote when a
   hyperbolic leg is UAT'd at vessel zoom.
4. **Span-reuse overload for SamplePositionsWithLocalArc** (UAT-1 scope
   cut): kills the per-frame array allocation — promote only if
   profiling ever blames it.
5. Contract candidates from the original plan: glTF mesh loading,
   per-planet textures, audio playback, input rebinding.

Also on file, OUTSIDE Phase 6 (new engine scope, needs its own ruling):
atmospheres + landing — see docs/PROPOSAL-ATMOSPHERES-LANDING.md.

## UAT round 2 (Noah, 2026-07-12 evening)

**UAT-2 (labels off/missing) + UAT-3 (pane text vanishing above a Y) —
FIXED, re-UAT PASSED (see top).** One root context, measured live on this machine:
the desktop runs fractional display scaling (window 1600×900 units,
framebuffer 2400×1350 px ⇒ 1.5×). Two defects fell out:
1. UAT-3: Silk.NET's ImGuiController computes io.DisplayFramebufferScale
   with INTEGER division (2400/1600 → 1) and derives its scissor rects
   from DisplaySize×scale — every ImGui draw was clipped against a
   1600×900 region of the 2400×1350 framebuffer, so nothing could render
   in the top 450 physical rows ("text disappears above a Y").
   ImGuiOverlay.BeginFrame now overrides the io scale with the true float
   ratio each frame (engine-side workaround; no Silk fork).
2. UAT-2: Demo.Phase3 fed FRAMEBUFFER pixels (TryProjectToScreen) into
   ImGui draw lists, which take WINDOW units — labels/markers drifted by
   the display scale (1.5–2×), pushing some (vessel label, Ap) off-window.
   New ImGuiOverlay.FramebufferToOverlay does the mapping; Label/Marker
   route through it. Test-pinned red-first (7 tests, incl. the exact
   measured 1.5× configuration and degenerate-size fallbacks; honesty
   note — "red" was the missing API failing to compile: the Silk scissor
   bug itself lives behind a live GL context and is not reachable from
   headless tests, so the visual half of the proof is Noah's re-UAT).
**Re-UAT (Noah)**: run Demo.Phase3 on the scaled monitor — every body
label sits at its body, Eccentra/Pioneer labels at their markers, Ap+Pe
on the focused orbit, and the overlay pane fully drawn at any window
size (resize + drag it around, including across monitors).
Decisions (RATIFIED 2026-07-12, delegated):
1. ImGuiOverlay public API additions: FramebufferToOverlay (instance +
   pure static) and ComputeDisplayFramebufferScale (pure static).
2. Policy: ImGui/window units are the overlay's coordinate space; only
   the renderer speaks framebuffer pixels. Demos must convert via the
   overlay (documented in ImGuiOverlay remarks + ARCHITECTURE-NOTES).
3. The io.DisplayFramebufferScale per-frame override as a permanent
   engine-side workaround for the upstream Silk int-division bug.

## UAT results (Noah, 2026-07-12)

**PASS**: Phase 1 jitter test (both cubes), Phase 2, Phase 4, Phase 5 demos,
and the queued decisions below (no vetoes raised — treated as ratified;
flag before changing any of them).

**UAT-1 — FIXED 2026-07-12, re-UAT PASSED (see top)**: Phase 3,
vessel-scale zoom: the object sat visibly off its orbit line (true conic
vs 1024-vertex chord, 611.778 m measured at the e=0.95 periapsis). Fixed
via ratified direction (a): `OrbitSampler.SamplePositionsWithLocalArc`
splices a dense uniform-E arc around the focused object's current anomaly
into the cached loop; the object's anomaly is an exact arc vertex, so it
sits ON the drawn line to FP64 ULPs at any zoom. Demo.Phase3 engages it
for the focused orbit only, once the cached loop's worst sagitta exceeds
a quarter pixel at the current zoom (handoff error ≤ ¼ px ⇒ no pop-in).
Full analysis in PRECISION.md §21. The pinning test is unskipped and
green (now asserts the drawn geometry; the raw-loop defect is still
asserted at >600 m to keep the repro honest); 13 new tests cover the
sagitta budget, wraparound splices, vertex preservation, the point cap,
and argument rejection. Adversarial review wf_935f51ef-064 (3 opus
finders, 2 refuters each): 0 findings confirmed; 2 refuted minors still
produced hardening — the loop-origin guard now also checks vertex 0's
DIRECTION against periapsis (radius alone false-accepted a rolled
near-circular loop; test-pinned red-first), and a §21 claim about splice
junctions was corrected (they can be on-screen near the engage threshold,
at ≤ ¼ px error).
**Re-UAT (Noah)**: `dotnet run --project demos/Demo.Phase3` → focus
Eccentra, zoom all the way to the cube at periapsis — it must sit ON the
red line at every zoom level (MapCamera floor is 10 m). Also Tab to
Pioneer and to a planet (e.g. Terra) and zoom in: same expectation, and
watch the arc↔cached handoff while zooming for any visible pop.
Decisions (RATIFIED 2026-07-12, delegated; details §21):
1. New public sim API `SamplePositionsWithLocalArc` (elliptic-only —
   Invariant 10; hyperbolic legs in the Phase 4/5 demos have the same
   defect in principle and are a Phase 6 candidate if it ever shows).
2. Quarter-pixel budget policy and per-frame resample of the ONE focused
   orbit (per-frame allocation ~tens of KB; a Span-reuse overload is a
   Phase 6 candidate if profiling ever cares).
3. 16384-per-arc-half backstop with documented graceful degradation.
4. Demo.Phase3 refactor: per-orbit caches moved into the Focusable list
   (one drawing loop instead of three special cases).

While Noah is AFK the contractor proceeds phase-by-phase without blocking on
per-phase interface approval (authorized 2026-07-11). Every decision that
would normally gate on review is logged here instead. Anything rejected gets
reworked; reported bugs become failing tests first, as always.

## Awaiting Noah

### Phase 1 — visual acceptance (code complete, tests green)
- Run `dotnet run --project demos/Demo.Phase1`. Press **O** for the
  acceptance auto-orbit (5 m circle around a cube), **1**/**2** to switch
  between the 1e8 m and 1e11 m cubes. Watch for position/depth jitter.
- Demo choice to ratify: sun radius shrunk to 5e7 m so the contract's
  (1e8, 0, 0) acceptance point sits outside the sun (real radius 6.96e8
  would swallow it). Real system data arrives via Phase 2 JSON anyway.

### Phase 2 — interfaces implemented without prior review (queued)
Public surface: `OrbitalElements`/`OrbitalState`, `KeplerSolver`,
`OrbitalMechanics`, `CelestialBody`, `StarSystem` (+JSON schema), `Vessel`,
`TimeWarp`. All acceptance tests pass (a: bit-identical after 100 y warp;
b: 1e-12 round-trips at e = 0.0001/0.1/0.9/1.5/3.0; c: SciPy hyperbolic
reference at 1e-9). Decisions to ratify or veto:
1. **Warp semantics**: FixedTick advances the SimClock by warp-many ticks
   (integer ladder 1…1e6). Phase 0's IEngineApp doc said "exactly 1 tick";
   propose amending that sentence to "a whole number of ticks (1 at no warp)".
2. **Frame mapping**: orbital math in textbook Z-up, one boundary mapping
   orbital (x,y,z) → world (x,z,−y); ecliptic = world X–Z plane
   (PRECISION.md §11). Pinned by FrameConvention test.
3. **Parabolic band |e−1| < 1e-9 rejected** (throws) rather than special-cased.
4. **Degenerate conventions**: circular → ω=0; equatorial → Ω=0; documented
   §11. Round-trip at e=1e-4 asserts the well-conditioned ω+M sum rather than
   the individually ill-conditioned angles (state reproduction still 1e-12).
5. **JSON schema**: orbit μ not in the file — inherited from parent body.
   `mu`, `radius` required per body; `raan`/`argPe` property names.
6. **Vessel.Orbit has no setter** until Phase 4's mode chokepoint exists.

### Phase 5 — implemented, all acceptance numeric and green
Decisions to ratify or veto:
1. **No custom double converter**: System.Text.Json's default shortest-
   round-trip double formatting satisfies the contract's "R"-exactness
   requirement (byte-identity test-pinned, §19). The contract wording says
   "custom converter strategy" — I used the built-in guarantee instead.
2. Engine-internal SOI events are not serialized — re-predicted on load,
   deterministically identical. User events (arbitrary Actions) are
   game-side persistence, later.
3. Rails SOI transitions are now scheduled exact-tick events (predictor
   drives scheduler); the Phase 4 tick-granular check remains for physics
   mode and as a safety net.
4. ManeuverFrame convention: prograde=v̂, normal=ĥ, radial=v̂×ĥ (KSP-style).
5. Second adversarial review (wf_54df589b-40a, 13 agents) confirmed 3 of 5
   findings, all fixed with tests-first: Advance atomicity on depletion
   throw, r=0 NaN guard in the integrator, and Demo.Phase4's input command
   channel (frame-sampled bool read mid-tick → explicit pending-command
   consumed at tick boundary). A real engine-side input command queue is a
   candidate for Phase 6 if flying feels wrong.

### Phase 4 — implemented, all acceptance numeric and green
Decisions to ratify or veto:
1. **Floating-origin rebasing = SOI reparenting.** The contract lists
   floating-origin rebasing for physics mode as a deliverable; PRECISION.md
   §16 argues it is structurally satisfied (parent-relative doubles +
   camera-relative rendering; rebase event = SOI handoff, threshold =
   Laplace SOI radius) and that a separate origin-shift would be
   speculative. **This is the one place I consciously interpreted rather
   than implemented the contract text — please rule.**
2. Physics warp limit = 4x (1 RK4 substep of dt per warp multiple).
3. Energy-drift threshold documented as 1e-10/hour (measured, LEO dt=0.02).
4. Thrust command frozen per tick (prograde-following updates at tick rate).
5. `SetRailsOrbit` added to the chokepoint (scenario setup + future
   maneuver execution) after I caught myself writing a reflection bypass in
   the demo — the chokepoint now covers every legitimate orbit mutation.
6. SOI detection is tick-granular under warp; exact-tick events deferred to
   Phase 5 step-splitting per the contract.

### Phase 3 — implemented, visual acceptance queued (with Phase 1's)
- Run `dotnet run --project demos/Demo.Phase3`. Acceptance: (1) focus
  "Eccentra" (e=0.95), zoom to periapsis — smooth curve, no segmentation;
  (2) zoom out to full system, drag the view — orbit lines pixel-stable.
  Tab cycles focus; , . / control warp.
- Decisions to ratify: uniform-E orbit sampling with cached parent-relative
  shapes (PRECISION.md §14 — including an honest correction of my first
  "density" claim); orbit lines depth-test but don't depth-write; MapCamera
  lives in Engine.Platform; labels/Ap-Pe markers are ImGui screen-space
  (per contract).
