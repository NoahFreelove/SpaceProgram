# Radial construction and engine groups — interface proposal

Date: 2026-10-03. Status: approved by Noah and implemented. The contracts
below are the approved design record. Implementation and headless verification
are complete; graphical acceptance remains Noah's.

## Recommended playable scope

Add two or four identical side boosters around the existing axial core, with
radial separators. Choose booster size, engine and tank count; attach the
symmetric set to a core tank. Each side branch has its own tanks and engine.
The core and side engines can burn together. Grouped staging detaches all side
boosters, then the existing axial stage can separate later. No asparagus
crossfeed, arbitrary asymmetric layouts or per-part physical joints in this slice.

One connected rocket remains one Vessel. Two/four detached side boosters create
two/four additional Vessels. The maximum tree remains 64 parts. Existing models
are reused; a small radial separator/bracket model joins the catalog. No new
rendering dependencies, textures or global simulation precision changes.

## Boundary

Introduce `Game.Craft`, referencing **Engine.Core only**. It owns validated craft
definitions, attachment resolution, tank accounting, engine groups and pure
separation plans. The sandbox owns the bridge to existing Engine.Sim and renderer
APIs. Engine libraries must not reference Game.Craft. Keep implementation helpers
internal; expose only the domain contracts below. This promotes the existing
internal catalog/blueprint foundation into a reusable game layer for this game.

Promote the existing PartSize, PartKind, EngineRole and PartDefinition contracts
without changing current enum values or fields. Add `RadialDecoupler` as a new
PartKind value at the end; old IDs and authored values retain their meanings.
Catalog height/socket metadata stays game-owned. No public Engine.Core,
Engine.Sim, Engine.Platform or Engine.Rendering interface change is proposed.

## Proposed public contracts

These are API shapes for review, not source files or a compiled implementation.
All accepted collections are defensively copied. Returned collections are
read-only snapshots; identifiers use ordinal comparison and deterministic order.
All coordinates are local to the craft/part, in double-precision SI units.

```csharp
using System.Collections.Generic;
using Engine.Core;
namespace Game.Craft;

/// <summary>Named stack or radial socket on a part's physical envelope.</summary>
public enum AttachmentSocket { Top, Bottom, Radial0, Radial90, Radial180, Radial270 }

/// <summary>A child socket joined to a parent socket; the compiler derives the pose.</summary>
public sealed record PartAttachment(
    string ParentInstanceId, AttachmentSocket ParentSocket, AttachmentSocket ChildSocket);

/// <summary>Stable installed identity, catalog identity and optional parent; only the root has no parent.</summary>
public sealed record PartInstanceDefinition(
    string Id, string DefinitionId, PartAttachment? Attachment);

/// <summary>Engines controlled together; each engine has exactly one explicitly ordered tank supply.</summary>
public sealed record EngineFeedDefinition(string EngineInstanceId, IReadOnlyList<string> TankInstanceIds);

/// <summary>A throttle/arming group. No tank may belong to two engine feeds in this first slice.</summary>
public sealed record EngineGroupDefinition(string Id, IReadOnlyList<EngineFeedDefinition> Feeds);

/// <summary>A tick-boundary cut of named separator connections; arms groups without automatically igniting them.</summary>
public sealed record StageDefinition(
    string Id, IReadOnlyList<string> SeparatorInstanceIds, IReadOnlyList<string> ArmEngineGroupIds);

/// <summary>Versioned design with embedded used catalog definitions; edits to the catalog cannot retune saved designs.</summary>
public sealed record CraftBlueprint(
    int Version, IReadOnlyList<PartDefinition> Definitions,
    IReadOnlyList<PartInstanceDefinition> Parts,
    IReadOnlyList<EngineGroupDefinition> EngineGroups,
    IReadOnlyList<StageDefinition> Stages);

/// <summary>Resolved part-local to craft-local transform, independent of rendering.</summary>
public readonly record struct PartPose(string InstanceId, Vec3d Position, QuatD Orientation);

/// <summary>Propellant remaining in one installed tank, kilograms.</summary>
public readonly record struct TankFuel(string InstanceId, double MassKg);

/// <summary>Arming and throttle [0,1] of a defined engine group.</summary>
public readonly record struct EngineGroupState(string Id, bool Armed, double Throttle);

/// <summary>Saved game-owned resource/control state for one connected component.</summary>
public sealed record CraftState(
    IReadOnlyList<TankFuel> Tanks, IReadOnlyList<EngineGroupState> Engines, int NextStage);

/// <summary>One engine's body-frame force application and propellant rate for the next tick.</summary>
public readonly record struct EngineOutput(
    string EngineInstanceId, Vec3d Position, Vec3d Direction,
    double MaxThrustNewtons, double ExhaustVelocity, double Throttle);

/// <summary>Validated resource debit and engine outputs for exactly one fixed simulation tick.</summary>
public sealed record BurnPlan(
    IReadOnlyList<EngineOutput> Engines, CraftState AfterTick);

/// <summary>A connected subtree after cuts; the root-containing component remains player-controlled.</summary>
public sealed record SeparatedComponent(
    CraftBlueprint Blueprint, CraftState State, MassProperties Properties,
    bool IsPlayerComponent, Vec3d OutwardDirection);

/// <summary>Validated whole-tree operation with all resulting components prepared before any engine mutation.</summary>
public sealed record SeparationPlan(IReadOnlyList<SeparatedComponent> Components);
```

The concrete compiler/runtime facade is proposed with this surface (method
bodies deliberately omitted in this design document):

```csharp
public sealed class CraftAssembly
{
    /// <summary>Validates and copies a blueprint; throws InvalidDataException with the offending identity on failure.</summary>
    public static CraftAssembly Compile(CraftBlueprint blueprint);

    /// <summary>Validated source definition, in canonical stable part order.</summary>
    public CraftBlueprint Blueprint { get; }

    /// <summary>Cached resolved poses, reused until the topology changes.</summary>
    public IReadOnlyList<PartPose> Poses { get; }

    /// <summary>Full tanks, stage zero and initial groups armed at zero throttle.</summary>
    public CraftState CreateInitialState();

    /// <summary>Validates state ownership, tank bounds and group/stage identities.</summary>
    public void ValidateState(CraftState state);

    /// <summary>Combines current fuel, dry mass, centers and inertia in stable part order.</summary>
    public MassProperties ComputeMass(CraftState state);

    /// <summary>Pure plan; caps individual engine throttle at fuel available for one tick and never borrows across feeds.</summary>
    public BurnPlan PlanBurn(CraftState state, double fixedDeltaTime);

    /// <summary>Pure validated cut plan for the next stage; does not mutate the simulation.</summary>
    public SeparationPlan PlanSeparation(CraftState state);
}
```

`PartDefinition` retains its current shape: Id, Name, Kind, Top, Bottom,
DryMassKg, FuelKg, Role, ThrustNewtons and ExhaustVelocity. Definitions and socket
rules resolve the part poses; the caller cannot supply arbitrary transforms
that silently bypass connection validation. Facade entry points validate their
inputs and return new state rather than mutating caller-owned collections.

## Attachment and resource rules

- Exactly one command root, a connected acyclic tree, unique instance IDs and
  one child per occupied socket. Stack sizes match; adapters bridge sizes.
- Radial sockets exist on supported core tanks. A radial separator joins the
  tank to its side branch. Two opposite or four evenly spaced branches share
  size, length, mass and engine specification. Core tank height must accommodate
  the mounts; branch cylinders must clear the core and one another.
- Branch engine axes remain parallel to the core. Validate the symmetric set
  at compile time. Arbitrary rolled/canted parts are outside this first builder.
- Every active engine has exactly one feed, and tanks are owned by one feed.
  Feed lists drain in explicit order. Grouping links throttle, not plumbing.
  Core and side engines may have different exhaust velocities.
- Track per-tank fuel explicitly: aggregate vessel mass alone can no longer
  identify which branch burned it. Inactive upper-stage feeds retain their fuel.
- Each burning physics tick prepares its plan, runs the existing controller for
  one tick, and commits resource debits only if that tick advanced. The bridge
  uses mounted Thrusters and each thruster's own exhaust velocity. Cut the legacy
  ThrustNewtons path before mounting; no duplicate mass depletion.
- Reconcile only floating-point summation residuals against engine mass, in a
  fixed feed/tank order. A material discrepancy is an error, not free refueling.
  Tests establish and document the final bound before shipping.
- Coast retains the existing fast rails/batched path. Only fueled physics work
  needs per-tick resource updates; parts never become independent physics bodies.

## Separation and save decisions

Prepare the entire graph cut, output definitions, names, resource states and
mass tensors before touching the engine. Grouped radial staging is ordered by
stable separator identity. Map desired symmetric 2 m/s outward component
velocities into successive existing Separate calls, accounting for the updated
remainder mass/velocity so sequential order does not add a spurious core kick.
Retain the engine's coincident-center split policy for this slice; finite-size
separation positions/contact are a separate engine proposal. Unmount engines
before splitting, then remount each component's actual surviving engines. Dropped
boosters are disarmed; player throttle resets to zero as in axial staging.

No exception after partial mutation may be treated as a successful stage. Test
late-component validation failures before mutation; keep all deterministic
validation in the pure plan. Existing landed/active-window stage refusals remain.

Blueprint v2 and sandbox save v3 carry graph connectivity, explicit fuel, engine
groups and stage state. Migrate axial blueprint v1 and sandbox v1/v2 into explicit
stack connections, feed lists and stage steps. Preserve IDs, remaining fuel,
control state and the already-separated component set. Engine save v10 remains
unchanged. Require canonical new-save round trips and exact continuation after
migration; legacy bytes need not remain identical across the version upgrade.

## Acceptance and implementation order after approval

1. Implement pure graph validation/poses and migrations, retaining every axial
   regression. Refuse cycles, duplicate/unknown IDs, occupied sockets, mismatched
   sizes, intersecting side envelopes and ambiguous/overlapping fuel feeds.
2. Add deterministic multiple-engine burn plans and the existing-thruster bridge.
   Verify per-engine depletion with unequal exhaust velocities, exhausted-branch
   cutoff, reserved upper fuel and moving COM/inertia. Compare 1×/100× requests
   under the same fixed-tick input schedule.
3. Add grouped cuts. Verify component partition, fuel/dry-mass conservation,
   linear momentum, symmetry, stable identities and failure-before-mutation.
4. Add builder controls for zero/two/four side boosters and reuse cached models.
   Include blueprint save/load and mid-burn/pre-/post-separation flight saves.
5. Run a central two-stage rocket with four boosters from launch through radial
   and axial staging. Save/reload at every boundary. Record part/mesh counts,
   connected vessel counts and CPU costs; do not claim GPU/min-spec results
   without corresponding graphical measurements. Noah performs visual acceptance.

Approval received: the scoped symmetric radial slice, the public Game.Craft
contracts above, and blueprint v2 / sandbox v3 migrations. Functional landing
supports, finite-size ground contact and damage stay next on the roadmap.
