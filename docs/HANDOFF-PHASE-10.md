# HANDOFF — Phase 10: attitude dynamics & multi-part mass properties

Written 2026-07-25 at commit `1c60986`, to hand this phase to a fresh
session. Read CLAUDE.md first — it is the contract and it wins over
everything here. This document covers what a new session cannot infer
from the repo: where things stand, how we have been working, and what I
already learned while scoping this phase.

> **STATUS 2026-07-28: Phase 10 is SHIPPED and UAT-PASSED.** §3–§4 below
> are the *scoping* notes that preceded it and are kept only as the
> record of how the phase was framed; the phase as built is described in
> `docs/PROPOSAL-PHASE-10-ATTITUDE.md` (design record, §16 amendments),
> `PRECISION.md` §39–§40, and the Phase 10 entry in
> `docs/REVIEW-QUEUE.md`. **§2 (how we work) and §5 (what is still open)
> remain live** — §2 in particular is the part not written down anywhere
> else. `dotnet test` is now **508 green** (Core 82, Platform 80,
> Rendering 118, Sim 228 + 2 skipped generators).

---

## 1. Where the project stands

All contract phases 0–9b are shipped and UAT-passed. Phase 6 (the
"irritation-driven quality of life" phase, scoped round by round by Noah)
has closed seven rounds:

| Round | What | Status |
|---|---|---|
| 1 | mode-transition QoL | passed |
| 2 | physics warp cap 100× | passed |
| 3 | analytic anti-aliased orbit lines | passed |
| 4 | glTF mesh loading | passed |
| 5 | image textures | passed |
| 6 | audio playback | passed |
| 7 | automatic rails↔physics switching | passed 2026-07-25 |

*(Phase 10 — attitude dynamics & mass properties — followed, and passed
2026-07-28. Phase 6 remains open for further Noah-scoped rounds.)*

`dotnet test` at the repo root: **421 green** (Core 46, Platform 80,
Rendering 118, Sim 181) *as of this writing — 508 after Phase 10*. Main
is clean; every round ends with a REVIEW-QUEUE entry, an evidence
artifact, and Noah's verdict.

The last untouched Phase 6 contract candidate is **input rebinding**.
Also still open, and smaller than it looks (see §5): orbit visibility
rules in the flight-side demos plus loader validation for hand-authored
systems.

---

## 2. How we have been working (ratified by repetition, not in CLAUDE.md)

These are Noah's standing instructions from earlier sessions. They are
not optional.

- **Workflows: at most ONE in flight at a time.** Every agent pinned to
  **opus or sonnet — never fable/default.** The ratified review shape is
  3 opus finders (contract / numerics / test-honesty) plus one
  high-effort sonnet refuter per deduped finding, each worktree-isolated,
  refuter instructed to *refute* and to default to refuted when
  uncertain. Cap the verify fan-out and **log what you dropped** — then
  work the dropped ones by hand rather than letting them vanish.
- **Noah runs the UAT himself**, and asks that the UAT steps be made
  unmistakably clear in the closing message and the queue entry.
- **Rhythm per round**: scope ruling → design record in `docs/PROPOSAL-*.md`
  → implementation → acceptance pins → ONE adversarial review → fixes
  red-first → measured evidence artifact → REVIEW-QUEUE entry listing
  every decision for ratify-or-veto → Noah's verdict → record the PASS
  and mark the decisions ratified.
- **Bugs become tests first** (contract), and every fix gets
  mutation-verified: apply the mutant, run the targeted suite, restore
  with the exact **inverse edit** — *never* `git checkout <file>` to undo
  a temporary mutation — then confirm the file is byte-identical.
- **Evidence is measured, not described.** Round 6 captured the demo's
  real audio through OpenAL Soft's wave backend and checked it against
  theory; round 7 drove the real controller headlessly and printed
  round-trip doubles. Artifacts are published to claude.ai and linked
  from the queue entry.
- **This machine has no SciPy.** Reference values come from stdlib-only
  Python in `tools/`, with the generator committed and the provenance
  named in the test's comment.
- **The repo carries no binary assets** — demos synthesize what they need
  at first run (textures, sounds, sample .glb).

---

## 3. What Noah asked for, and why this phase exists

Noah's words (2026-07-25): *"Proper spaceship building simulator would be
a next milestone."* The builder itself is **his** — CLAUDE.md reserves
parts, staging and flight UI for the game and permanently excludes an
editor GUI. What the engine owes him is the physics that makes a builder
mean anything, and that physics does not exist yet:

> **Vessels are point masses with a commanded thrust direction.** There
> is no attitude state, no angular velocity, no inertia tensor, no
> torque. Where you mount an engine cannot change how the craft flies,
> because the craft has no orientation to change.

He picked this over the system-authoring slice, choosing the option that
said explicitly: *interface proposal first, for approval, before any
implementation.*

---

## 4. Phase 10 scope, as I would propose it

**The first deliverable is `docs/PROPOSAL-PHASE-10-ATTITUDE.md`: the
public interfaces as C# definitions with XML doc comments, plus the
decisions and acceptance criteria. Stop there and wait for Noah's
approval — the contract's "interface first" rule applies to phases, and
he chose the option that spelled that out. Do not implement first.**

What I believe belongs in it:

### 4.1 The engine/game boundary that keeps this in scope

The engine must NOT learn what a "part" is. It needs three things:

1. **Aggregate mass properties** — mass, centre of mass (body-fixed), and
   the inertia tensor about that centre. The game composes its part tree
   and hands the aggregate over. Provide a composition helper (mass +
   offset + local tensor → aggregate, via the parallel-axis theorem) so
   every game does not re-derive it, but the engine stores only the
   result.
2. **Force application points** — thrusters as (body-fixed position,
   body-fixed direction, newtons). Force is the sum; torque is
   `Σ (r − com) × F`.
3. **A control torque input** — what RCS and reaction wheels produce,
   commanded in the body frame and clamped to a per-vessel maximum.

That keeps staging, fuel flow, part catalogues and the editor on Noah's
side of the line, exactly where CLAUDE.md puts them.

### 4.2 New math in Engine.Core

There is no 3×3 matrix type. Attitude needs one for the inertia tensor
(symmetric, needs an inverse for `ω̇ = I⁻¹(τ − ω × Iω)`). Either add
`Mat3d` or a purpose-built symmetric `InertiaTensor` — I lean to the
latter: it can guarantee symmetry and positive-definiteness by
construction, and it keeps `Mat3d`'s general-purpose surface from
appearing speculatively (Invariant 10). `QuatD` already has what
integration needs (`FromAxisAngle`, `Rotate`, `Normalized`, Hamilton
`operator *` — note the convention comment in the file).

### 4.3 The dynamics

Body-frame angular velocity with a body-frame tensor gives Euler's
equations in their standard form, `I·ω̇ = τ − ω × (I·ω)`, with the
tensor constant unless mass properties change. Quaternion kinematics:
`q̇ = ½ · q ⊗ (0, ω_body)`. Both go into the existing RK4 alongside
position/velocity/mass, so one integrator advances the whole state and
determinism is unchanged. Renormalize the quaternion once per step and
pin the drift.

### 4.4 Decisions the proposal must settle (my leanings, not rulings)

1. **`Vessel.ThrustDirection` today is a direction in the parent
   inertial frame.** With attitude, thrust should be body-fixed and the
   world direction derived from orientation. That is a semantic change to
   a completed-phase API, so Invariant 9 says propose it, do not just do
   it. My leaning: keep the existing single-vector path working exactly
   as it does (it is what Demo.Phase4 and the maneuver executor use) and
   ADD the thruster list as the attitude-aware path, with a documented
   rule for what happens when both are set. Flag it prominently.
2. **Attitude on rails.** Rails is analytic; torque-free rotation of an
   asymmetric body is not. My leaning: orientation is frozen while on
   rails and angular velocity is preserved across the transition, which
   is honest and cheap — and say so out loud rather than pretending the
   engine tumbles a rails vessel correctly.
3. **Aerodynamic torque.** Drag is currently a point force. With
   attitude, a centre of pressure offset from the CoM is what makes a
   capsule fly retrograde and a rocket flip — this is the single most
   game-visible consequence of the phase. It may be worth including a
   CoP offset; if it is deferred, say why, because "re-entry orientation"
   is exactly what a builder-driven game will ask for next.
4. **Save schema v5 → v6** (orientation, angular velocity, mass
   properties, thrusters). Older versions are rejected without migration
   — the standing rule.
5. **Warp.** Attitude only advances in PHYSICS, which is already
   warp-capped at 100×. Nothing new, but state it.

### 4.5 Acceptance criteria I would propose

- (a) Torque-free symmetric body: ω is constant and orientation advances
  at exactly ω — checkable analytically.
- (b) Torque-free ASYMMETRIC body: ‖L‖ and rotational energy conserved to
  a documented tolerance over a documented interval, and the
  intermediate-axis (Dzhanibekov) flip reproduced — the classic
  discriminator that catches a wrong Euler equation.
- (c) Mass composition: two point masses on a rod match a hand-computed
  tensor; the parallel-axis theorem is pinned against an offline
  reference (stdlib Python in `tools/`, no SciPy).
- (d) Thrust through the CoM produces zero torque to machine precision;
  thrust offset by a known arm produces exactly `r × F`.
- (e) Mass depletion moves the CoM and the tensor consistently.
- (f) Determinism (same inputs → bit-identical) and a save/load round
  trip that is byte-identical.
- (g) The quaternion stays unit to a documented tolerance over an hour of
  simulated time.

### 4.6 Traps I already hit while scoping

- `Vessel`'s mutators are `internal` on purpose: every state change goes
  through `SimulationModeController` (Invariant 7). Attitude must follow
  the same rule — do not add public setters, and do not add test-only
  mutators to the engine (I tried; it is the wrong answer).
- Phase 8's `SetMassProperties` already exists on the controller and is
  policy-free (increases allowed for refuel). Extend that path rather
  than inventing a second one.
- Round 7 added `Vessel.ModeIsEngineManaged` and automatic switching.
  Any new physics state must survive that: engine-initiated rails↔physics
  transitions now happen without a keypress, so attitude has to be
  well-defined on both sides of them.
- `PhysicsIntegrator.Step` has two overloads and a `PhysicsState` record
  of (Position, Velocity, Mass). Growing that record touches the atomic
  staging logic in `SimulationModeController.StepBy` — read the
  `staged`/`landedAtTick`/`exitAtTick` block before changing it; it has
  invariants about committing only whole chunks.

---

## 5. Also still open (not this phase)

*(Updated 2026-07-28, after the Phase 10 PASS. The first two items are
unchanged and still the standing candidates; the third is what Phase 10
itself put on the table.)*

- **System authoring slice** (Noah's #1, partially done already):
  `StarSystem.LoadFromJson` already builds arbitrary hierarchies, and
  Phase 3's map view already draws every body's orbit. The remainder is
  orbit visibility rules in the flight-side demos, loader validation with
  actionable messages for hand-written systems (moon outside its parent's
  SOI, radius above periapsis, e ≥ 1, μ ≤ 0), and optional per-body
  display fields. Caveat: patched conics assume a single root, so a true
  binary star is a different conversation.
- **Input rebinding** — the last untouched Phase 6 candidate.
- **What Phase 10 deliberately left out**, from §12 of its design record,
  ordered by how likely a builder-driven game is to ask for it:
  attitude-dependent drag AREA (decision 3 bought the centre of pressure
  and the retrograde-seeking capsule, but drag magnitude still ignores
  which way the craft is pointing); aerodynamic damping derivatives (the
  capsule's swing is undamped by construction — it oscillates forever);
  rails-mode rotation (orientation is frozen on rails, honestly and by
  ruling); gimbal actuation models. Permanently out either way: part
  trees, docking/joints, any multi-body constraint solver, SAS/autopilot
  (a game builds those on `ControlTorque`), per-part drag or heating.

---

## 6. Orientation for a fresh session

```
dotnet test                                  # 421 green, ~4 s
dotnet run --project demos/Demo.Phase4       # modes, burns, audio, auto-switching
dotnet run --project demos/Demo.Phase8       # staging / mass properties
```

- `CLAUDE.md` — the contract. Invariants 1, 2, 6, 7, 9, 10 all bear on
  this phase.
- `PRECISION.md` — every numerical decision, newest last (§38 is round 7).
- `ARCHITECTURE-NOTES.md` — 5–15 lines per phase: what exists and the one
  or two things to understand.
- `docs/REVIEW-QUEUE.md` — newest entry first; each records what shipped,
  what the review found, and the decisions Noah ratified.
- `docs/PROPOSAL-*.md` — design records; read
  `PROPOSAL-VESSEL-LIFECYCLE.md` (Phase 8) before touching mass
  properties, and `PROPOSAL-AUTO-MODE-SWITCHING.md` (round 7) for how the
  mode chokepoint behaves now.
- `tools/` — stdlib-only reference generators, committed alongside the
  tests that embed their output.
