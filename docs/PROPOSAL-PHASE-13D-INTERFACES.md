# Phase 13d — event authoring and intruder interfaces

Proposed and **approved by Noah on 2026-09-30**, including save v10.
Implementation, tests and runnable demo are available; interactive acceptance
is pending. The fixed vocabulary and scope remain
[Phase 13 §§11,14,18,19](PROPOSAL-PHASE-13-PLANETARY-EVENTS.md).
This document defines the missing API, lifecycle, save, and effect contracts
so implementation can follow the standing interface-first rule. No packages,
interpreter, expressions, plugin assemblies, GR, or new rendering pipeline.

## Public API

```csharp
namespace Engine.Sim;

/// <summary>Immutable validated events.json definition. Validation reads
/// the supplied system but never mutates it or schedules anything.</summary>
public sealed class EventScenario
{
    /// <summary>Stable event identities in document order.</summary>
    public IReadOnlyList<string> EventIds { get; }
    /// <summary>Canonical definition included in saves; restored worlds
    /// do not depend on an external file still containing the same text.</summary>
    public string DefinitionJson { get; }
    /// <summary>Aggregates issues using existing severity/rule/message
    /// types. BodyPath carries an events/id/field location for these issues.</summary>
    public static SystemValidationReport Validate(string json, StarSystem system);
    /// <summary>Returns a definition or throws InvalidDataException with
    /// the aggregate error report. Warnings do not block loading.</summary>
    public static EventScenario LoadFromJson(string json, StarSystem system);
}

/// <summary>One-shot event lifecycle; Failed and Skipped are terminal.</summary>
public enum ScenarioEventPhase { Armed, Running, Resolved, Skipped, Failed }

/// <summary>Read-only event status. StartedTick is the trigger boundary;
/// FinishedTick is the resolution/skip/failure boundary. Rule is a stable
/// diagnostic identifier or null. Detail explains any refusal.</summary>
public readonly record struct ScenarioEventState(
    string Id, ScenarioEventPhase Phase, SimTime? StartedTick,
    SimTime? FinishedTick, string? Rule, string? Detail);

/// <summary>Owned by BodyStateController; progression occurs only through
/// the simulation clock. Callers cannot manually fire or mutate events.</summary>
public sealed class ScenarioEventController
{
    /// <summary>Validated immutable source, also used for reload identity.</summary>
    public EventScenario Scenario { get; }
    /// <summary>Current states in source document order.</summary>
    public IReadOnlyList<ScenarioEventState> States { get; }
    /// <summary>Emitted after the world settles. Notifications report state;
    /// the engine does not choose vessel destruction or game objectives.</summary>
    public event Action<ScenarioEventState>? StateChanged;
}

// Additive BodyStateController members:
/// <summary>The installed event runtime, or null for a world without one.</summary>
public ScenarioEventController? Events { get; }
/// <summary>Revalidates and installs one definition on this controller.
/// Refuses a second installation or an already active external window.
/// Invalid installation leaves the world and scheduler unchanged.</summary>
public ScenarioEventController InstallEvents(EventScenario scenario);

// Additive BodyTransaction member:
/// <summary>Stages removal of an entire field owned by this controller.
/// Used when a disk is converted into a moon, or its parent is removed.
/// Cancels the field's predictions only when the transaction commits.
/// Failure leaves its particles, identities and predictions unchanged.</summary>
public void RemoveDebrisField(DebrisField field);

/// <summary>Pure gravity diagnostics; no gameplay damage policy.</summary>
public static class GravityDiagnostics
{
    /// <summary>Radial acceleration difference across a one-metre baseline,
    /// 2*mu/r^3 in m/s². Finite mu >= 0 and finite distance > 0 required;
    /// nonfinite results are refused. This is a Newtonian diagnostic.</summary>
    public static double TidalGradient(double gravitationalParameter, double distanceMeters);
}
```

No existing signatures change. `SaveGame.Load(...).BodyController.Events`
exposes the restored runtime. The new transaction operation is necessary:
the current API forbids removing a body owning any debris field and cannot
atomically consume a disk when adding a moon. No per-particle public mutator
or arbitrary field reparenting is proposed.

## Trigger and lifecycle semantics

- An event has a nonempty unique `id`, either one `trigger` object or a
  nonempty `triggers` array, and nonempty `effects`. Both trigger spellings
  together are an error. All events are one-shot; there are no loops.
- **AND means latched prerequisites:** each trigger records its first
  satisfying tick; the event starts when all have latched. Proximity does
  not have to remain true while waiting for another prerequisite. This is
  an explicit choice where §14 did not specify persistence; it permits
  deterministic save/reload of compound triggers without adding grammar.
- `atTime.seconds` uses absolute simulation time and the first tick at or
  after it. `afterEvent` means the referenced event's **Resolved** tick plus
  a nonnegative delay, rounded upward; Failed/Skipped do not count as success.
- `onProximity` uses body-centre distance; `onVesselProximity` uses vessel
  position versus target centre. Equality counts. Conservative interval
  bounds and subdivision locate first entry, including a pass wholly
  between endpoints; the enclosing tick latches the trigger. An uncertain
  interval subdivides or refuses at a documented work cap, never silently
  skips a possible trigger. Rails use analytic positions, windows use
  read-only dense prediction, integrated vessels use their settled segment.
- `onImpact` latches a celestial-body contact, vessel touchdown, or debris
  surface impact on the named body. Vessel–debris hits are not body impacts.
  Existing public events are reused; missing debris-surface notification
  can remain an internal controller callback, not another public event API.
- Same-tick processing follows document order, with bounded dependency
  closure. Mark terminal state before notification; throwing handlers do
  not replay an effect. The existing one-way BSC→SMC ownership direction
  is preserved through registered internal sources/callbacks.
- Body names are checked against existing bodies and explicitly named
  outputs of predecessor events. A runtime target removed by an earlier
  event produces a recorded `Skipped` state (`event-target-unavailable`),
  rather than acting on a stale object or silently vanishing.
- A body-changing event blocked by an active window remains ready until
  that window resolves, then revalidates. No concurrent windows or implicit
  participant expansion. A failed transaction becomes `Failed`, records its
  rule/detail, and does not partially apply its resolution or retry each tick.

## Effect contracts and atomic boundaries

Every parameter is a named scalar, vector, fixed object, or body-name list;
unknown properties are errors. Numeric values are finite SI, except the
existing example's `impactLatitude`/`impactLongitude` degree fields, which
convert once at JSON import. No arithmetic strings or dynamic lookups.

| Effect | Required intent and representation |
| --- | --- |
| `spawnImpactor` | Named vessel, target, positive mass/radius, approach speed, impact latitude/longitude, and start altitude. It is a physical incoming vessel, with game-owned survival policy. Radius supplies collision geometry, not celestial gravity. Explicit optional drag area; no inferred atmosphere destruction. |
| `spawnIntruder` | Named body, parent, positive mu/radius, parent-relative position/velocity, and `mode: soi|nbody`. `nbody` also names the participants and bounded window options. Normal body/transaction validation applies. An optional fixed resolution block supplies the window's eventual outcome. |
| `promoteNBody` | Explicit existing participant names and optional NBodyWindowOptions. Opens the approved single window. Remaining resolution effects run at first participant contact or the authored maximum lifetime. No additional scripting callback. |
| `disrupt` | Target, named fragment outputs, fragment fractions/directions, debris particle count and seed; uses DisruptionPlanner's existing conservation correction. Scalar legacy `fragments` generates stable event-id/index names. Invalid geometry/limits fail validation, never exceed existing body/debris caps. |
| `addCrater` | Target and the existing Crater fields, including a unit body-fixed direction. Same cap and bounds as direct API. |
| `setAtmosphere` | Target and the existing fixed atmosphere-model fields, or null to remove it; staged in the existing transaction. |
| `spawnDebris` | Named field output plus existing DebrisFieldSpec numbers and parent name. Event-id→field-id binding is persisted for later formMoon references. |
| `formMoon` | Named source field, output body name, and positive density. Computes surviving disk mass, angular momentum and barycentre at resolution. Ring leaves the field; Moon consumes the field atomically and creates the body; Escape keeps the existing particles for their ordinary escape/removal policy and reports the outcome. No extra mass is created. Degenerate/unrepresentable outcomes fail explicitly. |
| `removeBody` | Existing target; uses normal removal/orphaning and hierarchy validation. Its optional `removeDebrisFields` lists named field outputs to consume in the same transaction. Every field owned by the target must be explicitly included; no hidden deletion. |

Immediate body effects are one BodyTransaction, not sequential public
mutations. A `promoteNBody` event separates its trigger/promotion from its
resolution transaction, matching the three-act design; the sample
`promoteNBody`→`disrupt` means **disrupt at window resolution**, not remove
the participant immediately after promotion. The event remains Running
and persists its owning window id until that transaction completes.

`spawnImpactor` is its own event because vessel registration is not a body
transaction. Mixing it with structural effects is rejected with
`event-incompatible-effects`; compose two events through `afterEvent`.
`spawnIntruder` uses preflight of the prospective hierarchy/window before
publishing either, then defers notifications until both are installed.
An ordinary `soi` intruder may share a body transaction; `nbody` spawn is
the only other window-opening effect, and at most one opener is permitted.
The fixed resolution object contains the same body-effect vocabulary,
excluding window openers and spawnImpactor; it is not a new language.

For `formMoon`, the new moon's mu is G times **remaining** particle mass;
radius comes from mass/density. Orbit plane comes from angular momentum,
phase from the disk barycentre (deterministic orthogonal fallback if it is
at the origin), and circular radius from MoonFormation.Resolve. Validate the
resulting body/hierarchy before consuming any particles. This is analytic
accretion, not particle self-gravity. Author the delay with `afterEvent`.

## Validation and bounded work

Preserve all six §14.3 ids: `event-unknown-trigger`, `event-unknown-body`,
`event-unknown-effect`, `event-duplicate-id`, `event-circular-dependency`,
`event-impossible-proximity`. Report all independent errors together.
The impossible-proximity rule only rejects **proved** disjoint reachable
ranges (e.g. separated finite radial hulls around the same parent).
Uncertain eccentric/n-body cases are not rejected as impossible.

Additional stable ids cover syntax/schema, invalid numbers/units, unknown
parameters, missing dependencies/outputs, incompatible effects, limits,
and `intruder-mass-exceeds-root` (warning). Existing body/n-body rule ids
remain visible for invalid hierarchies, root participation and scope.
Precise parameter/rule tables and one regression per rule ship with 13d.

Initial hard authoring limits: 256 events, 8 triggers and 32 effects per
event, bounded file size 1 MiB. Existing 32 window-body, 2,048 debris and
1e8-second window limits remain. Dependency cycles are errors, including
zero-delay cycles. No wall-clock-dependent pruning, accuracy, or ordering.

## Persistence, demo, and acceptance

**Save v10** will include the canonical definition, per-trigger latched
ticks, event states, bound window/field/body outputs, deterministic seed
state, and pending exact ticks. v9 is rejected under the established
no-migration policy. Rebuild internal scheduler handles in stable order;
callbacks and external file paths are never serialized. A mid-window
restore reconnects the event runtime before an event can fire. Invalid
event/window ownership or missing output bindings reject the save.

Demo.Phase13d owns file I/O: R builds a fresh candidate world and scenario,
then swaps only after both validate; B selects a deliberately broken file.
It includes an interceptable asteroid with warning, an intruder/black-hole
escape encounter, tidal-gradient/capture readouts, and persistent aftermath.
Black-hole radius is authored or derived as 2*mu/c² at import; interaction
is the existing Newtonian surface/contact model. The game interprets
touchdown/capture and tidal numbers; the engine does not kill the vessel.

Acceptance: aggregate every validation-rule pin; exact-tick and swept
trigger cases; compound/dependency save continuation; event refusal
atomicity; window ownership and resolution; conserved mass through moon
formation; byte-identical repeat runs; v10 round trip with pending and
running events; graphics-independent outcomes. Repeat the performance
matrix, retaining cold spikes and unresolved >50 ms frames. Rendering
remains the existing scalable scene/UI and bounded cosmetic path.
