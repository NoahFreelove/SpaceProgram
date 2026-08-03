# HANDOFF — after Phase 12, awaiting the next scope ruling

Written 2026-08-02 at commit `5ce4d86`, to hand the project to a fresh
session. Read CLAUDE.md first — it is the contract and it wins over
everything here. This document covers what a new session cannot infer
from the repo: where things stand, how we have been working, and the one
thing the next session must do first.

> **THE OPENING MOVE:** Noah was asked for the next round's scope and
> answered "Something else" without naming it. The next session's FIRST
> action is to ask him what that is. The standing candidates he passed
> over (still valid, in the contractor's recommended order): the
> **aerodynamic completion pair** (attitude-dependent drag area + aero
> damping — Phase 10's "a builder game asks for this next" deferrals),
> **input rebinding** (last Phase 6 contract candidate), and the
> **orbit-context retrofit** into Demo.Phase4/7/8/9b (Phase 11 deferral).
> Do not start any of them without his ruling.

---

## 1. Where the project stands

All contract phases 0–9b, Phase 10 (attitude), **Phase 11 (system
authoring)** and **Phase 12 (physical atmospheres)** are SHIPPED and
UAT-PASSED — Phases 11 and 12 both on 2026-08-02, same-day scope-to-PASS.
Phase 6 (Noah-scoped QoL) remains open; input rebinding is its last
untouched candidate.

`dotnet test`: **653 green** (Core 82, Sim 373 + 2 skipped generators,
Rendering 118, Platform 80). Main clean. Solution file is
`SpaceProgram.slnx` (no classic .sln); run tests per-project if the
solution-level run misbehaves (one CLR flake 0x80131506 was seen once,
never reproduced).

What the two new phases built, one line each (full records in
`docs/PROPOSAL-PHASE-11-SYSTEM-AUTHORING.md` and
`docs/PROPOSAL-PHASE-12-PHYSICAL-ATMOSPHERES.md`, both RATIFIED with
in-file amendment notes; PRECISION §41–§42; the two newest
REVIEW-QUEUE entries):

- **Phase 11:** `StarSystem.Validate` — aggregating, never-throws
  validator (17 error rules + 3 warnings, stable kebab-case ids,
  cascade suppression, actionable messages); `LoadFromJson` refuses
  error-laden files with ALL errors in one exception; `FlightOrbitContext`
  + `SystemDisplay` in Demo.Common; **Demo.Phase11** authoring sandbox
  (edit source-tree `system.json`, press R; B toggles the broken file).
- **Phase 12:** physical-form atmospheres — `surfacePressure` /
  `temperature` / `species` derived at load to the Phase 7 exponential
  profile via `AtmosphereDerivation` (ideal gas law, R = 8.314462618,
  11-gas IUPAC preset table, author mass wins); public additions exactly
  `AtmosphereSpecies` + `CelestialBody.AtmosphereSpecies`; 4 new
  validator rules; **Venera** in Demo.Phase11 with a derived-readout
  panel line.

Evidence artifacts (measured, published, linked from the queue entries):
Phase 11 <https://claude.ai/code/artifact/a8d84d68-e76e-4b9c-924e-915b3d98cd55>,
Phase 12 <https://claude.ai/code/artifact/3460dcc0-1a34-487a-9549-9ed5cebcbffa>.

## 2. How we have been working (ratified by repetition — NOT in CLAUDE.md)

Everything from HANDOFF-PHASE-10.md §2 still stands verbatim (one
workflow at a time; agents pinned opus/sonnet never default; the 3-opus-
finder + sonnet-refuter-per-finding review shape, worktree-isolated,
refute-by-default, cap the fan-out AND log-then-hand-work the drops;
Noah runs UAT himself with unmistakable steps; bugs become tests first;
mutation-verify with exact inverse edits, never `git checkout`; measured
evidence, published; no SciPy — stdlib generators in `tools/`; no binary
assets). Phases 11 and 12 added, each now twice-repeated and effectively
standing:

- **The full round shape:** scope ruling (ask Noah, option-style
  questions work well) → interface proposal in `docs/PROPOSAL-*.md`,
  decisions numbered, STOP for ratify-or-veto → implementation plan
  (`docs/superpowers/plans/`) → subagent-driven execution, fresh
  implementer per task + task review per task, fix loops with scoped
  re-reviews → whole-branch review (opus) → ONE fix wave → ONE
  adversarial review workflow → fixes red-first + mutation-verified →
  evidence artifact → queue entry listing every post-ratification
  decision → Noah's verdict → record the PASS.
- **Engine.Sim is compile-time sealed from its tests** — Noah's explicit
  ruling: NO `InternalsVisibleTo`, tests reach internals only by
  reflection (the pattern is all over `SystemValidationTests.cs` /
  `AtmosphereDerivationTests.cs`). Do not re-add it.
- **Work happens directly on main** (CLAUDE.md's "green on main" contract;
  every phase 0–12 was built there). No worktrees for the mainline;
  refuters/fix-agents use their own worktrees.
- **Review-forced changes to ratified artifacts are legal but loud:**
  amend the design record in place with an italic amendment note, list
  the amendment in the queue entry for ratify-or-veto (precedents:
  Phase 11's `body-null` rule; Phase 12's SO2 correction, which Noah
  countersigned).
- **Post-ratification decisions accumulate in the queue entry**, not in
  chat: every implementation-time ruling gets a numbered line there.

## 3. Standing rulings a fresh session must not re-litigate

- Ratified decision tables: PROPOSAL-PHASE-11 §13 (12 decisions) and
  PROPOSAL-PHASE-12 §11 (12 decisions), plus each queue entry's
  post-ratification lists. Flag before changing ANY of them.
- Exact-double comparisons, no epsilon — with exactly two documented
  exceptions: the 1e-9 parabolic band (PRECISION §11, reused §41) and
  the 1e-9 species-sum band (§42). Never silently normalize author input.
- Rule ids are API. The broken-file corpus facts pin EXACT sets/counts
  (currently 21 error lines / 20 distinct rules / 6 warnings) — touching
  `system-broken.json` or adding a rule means updating the corpus facts,
  the file header, AND the demo's on-screen acceptance text together.
- Two equivalent mutants are DOCUMENTED, not gaps: the sum-band `>` vs
  `>=` (§42's Sterbenz/grid argument — sum-errors can never equal
  double(1e-9) exactly) and soi-exceeds-parent's `IsPositiveInfinity`
  guard (x + s > +∞ is false either way).
- Species are system-definition data: `AtmosphereSpecies` is null after
  save/load BY DESIGN (Phase 12 decision 11). Saves stay v6.
- Orbit context in flight scenes = vessel + SOI parent + parent's
  children, one master toggle (which also hides the vessel's own conic —
  ruled compliant). Demo.Phase11 prefers the SOURCE-TREE system.json when
  run from the repo and prints the resolved path.

## 4. Open questions parked for Noah (no code shipped either way)

- Should `LoadFromJsonFile` name the file in its error text?
  (Invariant 9 — completed-phase message behavior; the demo mitigates by
  printing the resolved path.)
- Aggregation asymmetry: `species-invalid` emits one line per problem;
  `atmosphere-physical-invalid` aggregates P₀+T into one. Ruling either
  way is a one-line change.

## 5. Traps already hit — do not re-learn these

- **The validator lives in `StarSystemValidator.WalkBody`** — one
  recursive walk, per-body rule order fixed (§5 tables), `ParentContext`
  nulls drive cascade suppression, sibling summaries returned upward for
  the overlap warning. The physical-atmosphere block short-circuits
  form-conflict → species → sum → physical → derived-flow-through.
- **The loader/validator derivation orchestration is deliberately
  duplicated** (StarSystem.BuildAtmosphere vs validator step 4) — parked
  with rulings. The loader path is BIT-pinned; the validator path is
  MESSAGE-pinned (exact derived-value strings in the underflow facts).
  If you restructure it, those are the pins you must keep alive.
- **JSON null elements**: `children:[null]` → `body-null`; `species:[null]`
  → `species-invalid`. Both were NRE crashes found by reviews. Any NEW
  array in the schema needs the same guard + fact on day one.
- **System.Text.Json non-nullable DTO doubles read missing fields as
  0.0**; the Phase 12 nullable refactor preserved legacy semantics via
  `?? 0.0` — if you make more DTO fields nullable, prove legacy
  bit-identity the same way.
- **The plan's decimal literals lie**: 0.78+0.21+0.01 ≠ 0.02896998-style
  hand-typed sums. Reference values come ONLY from the committed
  generators' repr output (`tools/gen_atmosphere_reference.py` footer).
  Band-edge fixtures use BitDecrement/BitIncrement grid search, never
  naive decimal arithmetic (the naive form lands on the ILLEGAL side).
- **Demo corpus files are Content-linked into Engine.Sim.Tests** —
  editing `demos/Demo.Phase11/system*.json` changes test outcomes.
  Venera's authored inputs ARE the venus-like reference case; keep them
  in sync or the bit-parity evidence breaks.
- **HomeBody rule** in Phase11App: first body (pre-order) whose parent
  isn't the root — new PLANETS are placement-safe, new MOONS placed
  before Luna in document order would steal Wayfarer's home.
- Phase 10-era traps still apply (Vessel mutators internal, chokepoint
  only, `PhysicsState` growth touches atomic staging — see
  HANDOFF-PHASE-10.md §4.6).

## 6. Orientation for a fresh session

```
dotnet test                                   # 653 green, per-project if flaky
dotnet run --project demos/Demo.Phase11       # the authoring sandbox: R reload, B broken file
dotnet run --project demos/Demo.Phase4        # modes, burns, auto-switching
```

- `CLAUDE.md` — the contract. `docs/HANDOFF-PHASE-10.md` §2/§4.6 — the
  older working agreements and attitude-phase traps, still live.
- `docs/REVIEW-QUEUE.md` — newest first; Phases 12 and 11 entries carry
  every ratified decision and both evidence links.
- `PRECISION.md` §41–§42 — the two newest numerical records.
- `ARCHITECTURE-NOTES.md` — tail entries for Phases 11–12.
- Memory (assistant-side) points here; the working agreements in §2 are
  the part written down nowhere else except HANDOFF-PHASE-10.md.
