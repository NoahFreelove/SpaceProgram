# PROPOSAL — Automatic mode switching (Phase 6 round 7)

**Status: scoped by Noah 2026-07-25 ("Automatically switch between physics
and non physics mode so the user doesn't have to press P, it should be like
KSP based on altitude from sea level (varies by planet)"), chosen over the
system-authoring slice and over the Phase 10 attitude proposal.
Implemented same session under the standing delegation; decisions logged in
docs/REVIEW-QUEUE.md for ratify-or-veto.**

## Why this is small

Phase 7 already does the hard half. A rails orbit that dips below a body's
atmosphere top schedules an **exact-tick** forced switch to PHYSICS, and it
survives 1e6× warp because the crossing is solved analytically
(`TrajectoryPredictor.NextAtmosphereEntry` → `SimEventScheduler`). This round
generalizes that from "the atmosphere top" to "a per-body altitude", adds the
return trip, and makes thrust imply physics.

## The two triggers

**Altitude.** Each body gets a `physicsAltitude` — the altitude above its
datum sphere below which a vessel must be integrated. Above it, rails.
Measured from `Radius`, the same reference the atmosphere already uses (a
body's `seaLevelAltitude` is Phase 9b's *ocean* surface, not the datum).

**Thrust.** A rails vessel with non-zero thrust switches to PHYSICS at that
tick. Rails is an analytic conic; it cannot represent a burn, so asking for
one is asking for physics. This is the trigger that actually removes the P
press — the altitude rule alone would still leave you pressing it to burn in
a 400 km orbit.

## Defaults, so a hand-written system needs no new field

```
physicsAltitude = atmosphere.topAltitude            (if the body has air)
                = DefaultPhysicsAltitudeFraction × radius   (if it does not)
```

with `DefaultPhysicsAltitudeFraction = 0.02`. It is scale-free, which suits
an engine spanning 10⁶–10¹² m, and it lands close to the physical answer
where one exists: Terra's 2% is 127 km against a 140 km atmosphere top. For
the airless bodies in the demo system it gives Luna 34.7 km and Hermia
48.8 km — a landing approach, which is what the mode is for. Any body can
override it in JSON.

## Hysteresis, or it chatters

One threshold would flip a grazing orbit every few ticks. Two:

- **enter** PHYSICS at `r ≤ Radius + physicsAltitude`
- **return** to RAILS at `r ≥ Radius + physicsAltitude × 1.1`

The 10% band is a constant, not a knob (Invariant 10).

## Returning to rails needs more than altitude

Auto-exit fires only when ALL hold:

1. `r ≥ PhysicsExitRadius`,
2. thrust is zero — a burning vessel stays integrated,
3. the vessel is outside the atmosphere (Phase 7 already refuses otherwise),
4. the state recovers to a conic (the parabolic band throws; skip and retry
   next tick rather than crash),
5. the vessel is in PHYSICS, not LANDED — takeoff stays deliberate.

## Amended after implementation (2026-07-25)

Two things in this document were written before the code existed and did
not survive contact with it. Both are corrected here rather than quietly:

1. **Mode authority — the round's largest design decision — is missing
   below.** The design as proposed returned every coasting physics vessel
   to rails, which broke six existing tests and would have made
   `SwitchToPhysics` useless. `Vessel.ModeIsEngineManaged` records who owns
   the mode: an explicit `SwitchToPhysics` means the caller does and the
   engine will not take it back.
2. **"Nothing new to save" was wrong.** Authority must survive a reload
   (otherwise a deliberately-flown vessel comes back engine-managed), and
   review wf_a03022bb found the save also had to carry the resolved
   `physicsAltitude` and the policy flag itself. The schema went v4 → v5.
   Acceptance (f) below is amended accordingly: save→load→save stays
   byte-identical, but there IS a schema change.

## The manual override problem, solved without state

With auto on, a manual `SwitchToRails` below the threshold would be undone on
the next tick. The obvious fix — remember that the user asked — is state, and
state means the save schema. Instead the operation is simply **refused**
while auto-switching is enabled, naming the altitude, exactly as Phase 7
already refuses rails inside an atmosphere. Stateless: nothing new to save,
nothing to diverge across save/load, and the demo can still disable the
policy if it wants the old behaviour.

## Public API (all additive — Invariant 9)

```csharp
// Engine.Sim.CelestialBody
public double PhysicsAltitude { get; }        // m above the datum sphere
public double PhysicsEntryRadius { get; }     // Radius + PhysicsAltitude
public double PhysicsExitRadius { get; }      // entry × 1.1
public const double DefaultPhysicsAltitudeFraction = 0.02;
public const double PhysicsExitMargin = 1.1;

// Engine.Sim.TrajectoryPredictor — NextAtmosphereEntry keeps its signature
// and delegates; its hard-won FP boundary guards move in here untouched.
public static SimTime? NextRadiusCrossing(
    CelestialBody parent, in OrbitalElements elements,
    SimClock clock, SimTime startTick, double radius);

// Engine.Sim.SimulationModeController
public bool AutoModeSwitching { get; set; }   // default TRUE
```

JSON gains one optional per-body field: `"physicsAltitude": 140000.0`.

## What changes for existing demos

Auto-switching defaults ON, so ratified demos change behaviour: any vessel
that dips below a body's physics altitude now enters PHYSICS on its own, and
thrust commanded on rails switches instead of being ignored. Phase 4's demo
still needs P at its 400 km start (that is above Terra's threshold) until it
burns. Every demo keeps P as an override in the direction auto allows.

Consequence worth stating: forced entry applies to EVERY registered vessel,
not just a focused one — that is Phase 7's existing uniform rule, and it
means a background vessel whose periapsis dips low will cap warp at 100×
until it leaves. The escape hatch is the existing `Remove()`.

## Acceptance

- (a) Entry happens at the **same tick** at 1× and at 1e6× warp.
- (b) A grazing orbit does not chatter: one entry per pass, and the exit
  happens on the way out, not on the way in.
- (c) Rails → auto-entry → auto-exit with zero thrust reproduces the
  original elements to 1e-9 relative (the Phase 4 acceptance, now driven by
  the engine rather than by a keypress).
- (d) Thrust on a rails vessel switches at exactly the tick the thrust
  appears.
- (e) Per-body thresholds: a JSON override and the default rule are both
  pinned, on an atmospheric and an airless body.
- (f) Determinism: a scripted scenario run twice is bit-identical, and
  save→load→save stays byte-identical. *(Amended: there IS a schema
  change, v4 → v5 — see above.)*
- (g) LANDED is untouched; manual rails inside the band is refused by name;
  disabling the policy restores the old behaviour exactly.

## Open decisions for Noah

- Auto-switching ON by default (it changes ratified demos).
- The 2%-of-radius default and the 10% hysteresis band.
- Thrust-implies-physics as a second trigger.
- Refusing manual rails inside the band instead of remembering the override.
