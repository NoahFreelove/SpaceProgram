# Vessel Lifecycle & Mass Properties — engine support for staging and burning up (PROPOSAL v1)

Status: **ACCEPTED as Phase 8 — implemented 2026-07-13.** Noah ruled on
all four open questions directly, each as recommended (approve; peaks
IN with save v3; SetMassProperties policy-free; momentum-conserving
split); the names drew no veto. This document is now the design record;
numerics in PRECISION.md §28–§29, decisions log in REVIEW-QUEUE.md.
Original proposal text below, unchanged.

## Why now

Noah has signaled the game direction: staging and burning-up rules. Both
are GAME features — the contract puts parts, staging, and destruction
policy game-side, permanently, and this proposal does not move that
line. But the game cannot build either on the current engine surface:

- A staging event sheds mass, may swap engines (vₑ), and produces a
  spent stage the player can watch deorbit. Today the engine has no way
  to change a vessel's mass outside integration, no way to change vₑ at
  all (get-only, ctor-fixed), and no way to create a vessel mid-run
  from another vessel's state.
- A burning-up rule is: sample q / heat-flux proxy (exists since
  Phase 7), decide destruction (game policy), then REMOVE the vessel.
  `Register` has no inverse — vessels are immortal.

So the true engine gap is vessel **lifecycle** (spawn-by-separation,
removal) plus **mass-property mutation**, all through the Invariant-7
chokepoint. This proposal adds exactly that and nothing else: no part
trees, no attachment graphs, no vessel rotation dynamics, no docking,
no engine-side destruction policy.

## What already exists and is NOT touched

- `AtmospherePhysics.DynamicPressure` / `HeatFluxProxy` (§24) — the
  pure readouts a burning-up rule samples.
- Policy-free touchdown: LANDED + `TouchdownSpeed` + `Touchdown` event.
- `Vessel.DragArea` — already game-settable (staging changes it today).
- Propellant accounting stays game-side (ratified stance): `MassKg`
  remains the single mass scalar, the integrator's ṁ = −T/vₑ does burn
  bookkeeping, demos/game enforce their own propellant floor. Staging
  does NOT add engine-side fuel tanks — per-stage propellant is game
  bookkeeping that lands in `SetMassProperties` calls.
- Multi-vessel physics: `StepBy` already integrates every physics-mode
  vessel; separation leans on that, no new integration machinery.

## Proposed chokepoint operations (SimulationModeController)

```csharp
/// <summary>Splits a PHYSICS-mode vessel: a new debris/stage vessel is
/// created at the source's exact position, registered, and left in
/// PHYSICS mode; the source keeps integrating with the remaining mass.
/// The relative separation velocity (debris minus remainder, parent-
/// inertial frame, Vec3d.Zero allowed) is applied as a mass-weighted,
/// momentum-conserving split — see below. Tick-boundary operation like
/// every chokepoint call. Throws: source unregistered / not PHYSICS /
/// debrisMassKg outside (0, source.MassKg) / non-finite input.</summary>
public Vessel Separate(
    Vessel source, string debrisName, double debrisMassKg,
    in Vec3d relativeSeparationVelocity,
    double debrisDragArea = 0.0, double debrisExhaustVelocity = 3000.0);

/// <summary>Sets a vessel's mass (and optionally vₑ) outright — the
/// primitive behind stage jettison without tracked debris, engine
/// swaps, and any future game-side refuel. Any mode, tick-boundary,
/// validated finite and > 0. Policy-free: the engine does not enforce
/// monotonic decrease (open question 3).</summary>
public void SetMassProperties(Vessel vessel, double massKg,
    double? exhaustVelocity = null);

/// <summary>Unregisters a vessel: cancels its engine-scheduled
/// transition event. Outstanding maneuver events for it stay queued
/// and fire as no-ops — this requires a NEW registration guard in
/// ExecuteManeuver (adversarial review wf_ada46826-c17: the existing
/// skip is MODE-based, so a vessel removed while on rails would
/// otherwise execute the burn and re-arm a zombie transition event
/// for an unregistered vessel). The handle still sets Fired, matching
/// the rails-only skip's observable semantics; acceptance (d) pins
/// the behavior. Legal from event/Touchdown callbacks (those run
/// between integration chunks). The engine NEVER calls this itself —
/// destruction is a game rule.</summary>
public void Remove(Vessel vessel);
```

`Vessel.ExhaustVelocity` becomes internally mutable; its public surface
(`get`-only) is unchanged, so Invariant 9 is an addition, not a change.

### Separation math (deterministic, test-pinned)

With source mass m, debris mass m_d, remainder m_r = m − m_d (exact by
construction), source velocity v, and caller-supplied relative
separation velocity Δv (debris minus remainder):

- debris: v_d = v + Δv·(m_r/m)
- remainder: v_r = v − Δv·(m_d/m)

so m_d·v_d + m_r·v_r = m·v — total momentum conserved to FP64
rounding; a spring pushes both ways. Positions stay coincident at the
separation tick (a meters-scale offset would be arbitrary policy at
engine scale; the Δv separates them from the next tick on). With
Δv = 0 the two trajectories coincide until the game acts — accepted.

### Debris construction detail

The `Vessel` ctor demands rails elements whose μ matches the parent —
and a physics-mode source's stored `Orbit` can be stale across SOI
reparenting (μ mismatch → throw). The controller therefore builds the
debris with a deterministic circular placeholder (a = |r|, e = 0,
angles 0, current epoch, parent μ) and immediately `EnterPhysics` with
the real split state. The placeholder is never read in PHYSICS mode
(same as every physics vessel's `Orbit` today) and round-trips through
saves byte-identically.

## Peak reentry readouts (recommended IN — open question 2)

The burning-up rule wants *peak* heating, but game code samples per
rendered frame while physics runs up to 4 warp-multiples of dt per
tick — the true maximum can fall between frames. Same argument that
put `TouchdownSpeed` in the engine (the game cannot observe the exact
instant), so:

```csharp
// Vessel — updated per RK4 substep while in PHYSICS inside an
// atmosphere (independent of DragArea, mirroring the uniform
// forced-entry rule); zeroed on EnterPhysics; frozen on mode exit
// for post-mortem reads.
public double PeakDynamicPressure { get; }   // Pa
public double PeakHeatFluxProxy { get; }     // √ρ·v³ proxy units (§24)
```

Consequence: two new persisted fields ⇒ **save schema v3**, v2 rejected
without migration (same rule and rationale as v1→v2 — no shipped saves).
If Noah strikes the peaks, the schema stays v2 and nothing else in this
proposal touches the save format.

## Gameplay consequence to weigh (existing rule, new likelihood)

ANY physics-mode vessel clamps global warp to 4×. A jettisoned stage on
a reentry trajectory force-switches to PHYSICS at its atmosphere-entry
tick and stays there until touchdown — during that whole coast the
player cannot warp past 4× even with their active vessel on rails.
Mitigations are game-side and cheap: `Remove` debris via the burning-up
rule, or shed mass without tracking (`SetMassProperties` instead of
`Separate`). Flagged rather than "fixed": per-vessel warp or background
debris simplification is real scope and speculative today. Related to
the parked warp-cap question in REVIEW-QUEUE.

## Acceptance (headless-numeric, all test-pinned)

(a) momentum: m·v = m_d·v_d + m_r·v_r to 1e-12 relative; positions
    bit-identical at the separation tick; m_r = m − m_d bit-exact;
(b) determinism: a scripted run (launch, Separate, SetMassProperties,
    Remove at fixed ticks) is bit-identical across two HeadlessLoop
    executions (Invariant 6);
(c) Remove cancels the removed vessel's pending atmosphere-entry/SOI
    event, and warp un-clamps when it was the only physics vessel;
(d) a maneuver scheduled for a later-removed vessel fires as a no-op
    (world unchanged, handle Fired);
(e) save→load→save byte-identical with live debris and frozen peaks
    (schema v3);
(f) peak tracking: max-q value and altitude on a reference reentry
    match an embedded offline integration to 1e-6 relative (source
    noted in the test, Phase 7 style); zeroed on physics entry, frozen
    after exit;
(g) debris independently propagates: SwitchToRails on the debris above
    the atmosphere yields FromStateVectors elements of ITS state, and
    subsequent source burns don't perturb it.

## Demo.Phase8 sketch

Two-stage ascent from Terra's surface with the Phase 7 NEXT-line
pattern: takeoff (LANDED → PHYSICS), booster burn, **Separate** at
cutoff, upper stage circularizes and goes rails; the spent booster
coasts to its forced atmosphere entry, the pane shows its live q /
heat proxy and running peaks, and a demo-side burning-up rule
(threshold on the heat proxy) **Remove**s it mid-reentry with a log
line — or it survives to touchdown on a shallow entry. Warp visibly
un-clamps the moment the booster is gone.

## Out of scope (unchanged from the contract)

Part trees and attachment graphs; vessel attitude dynamics/torque;
per-part drag or heating; docking/joining (future scope of its own);
rails-mode separation (additive amendment if a need ever shows —
PHYSICS-only covers staging, which happens under thrust); thermal
simulation; any engine-side destruction threshold.

## Open questions for Noah

1. Approve as Phase 8? (Recommend yes as new sim scope — it is not
   Phase 6 QoL. Phase 6 round 2 stays open for irritations.)
2. Peak readouts + save v3: in or out? (Recommend in — Touchdown
   precedent; frame sampling misses between-frame peaks at 4× warp.)
3. `SetMassProperties` allowing increases (policy-free, enables future
   refuel — recommended) vs enforced monotonic decrease?
4. Momentum-conserving split (recommended) vs kicking only the debris?
5. Names — `Separate` / `SetMassProperties` / `Remove` — veto freely.
