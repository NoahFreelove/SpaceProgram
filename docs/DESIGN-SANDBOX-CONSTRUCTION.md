# Sandbox construction and staging — 2026-10-03

Noah approved the two-stage construction flow and delegated part modeling to a
subagent. This implementation uses internal game/application types and existing
engine contracts; no public interface additions or changes require ratification.

## Ownership and representation

`PartInstance(Id, Definition)` identifies an installed part, not just its catalog
family. `CraftLoadout` holds an immutable ordered axial attachment tree: each
part's top connects to the previous part's bottom. The root is the command pod.
Instances retain IDs through split/save/load; IDs cannot occur on two components.
This first builder has at most two stages and one engine per stage. Port sizes,
command placement, stage engine/tank order and finite masses are validated before
launch. Unsupported gear, duplicate IDs and incompatible ports are refused.

`PartDimensions.Height` defines shared axial envelopes in meters. Meshes, port
locations and mass composition all use it. `PartModels.Create` emits local-space
colored sections, uploaded once per distinct definition. Mesh winding, bounds,
normals and triangle budgets are tested across all 39 catalog parts. Model
geometry is presentation only and never becomes per-part physical bodies.

## Fuel, balance and control

The existing engine integrator is authoritative for Vessel mass depletion.
Game-side fuel is mass minus connected dry mass. With a booster attached, the
full upper-stage fuel is additionally reserved. Burn batches stop before they
can consume this reserve. Tanks fill top-to-bottom in accounting order, meaning
burns drain the bottom active tank first. One engine group maps to the one active
stage engine; the top engine is dormant until separation.

Mass properties approximate each module and its remaining fuel as a uniform
cylinder at its installed center. `MassProperties.Combine` folds them in stable
part order. Recompute after each Advance that consumes mass and after staging;
keep integrated mass bits rather than replacing mass with a differently rounded
sum. Inertia/COM are held during an engine Advance batch (up to the physics warp
limit). Assisted burn-direction control remains; this is not yet a gimbal/SAS
or structural-flexibility model.

## Separation and persistence

`SandboxSession.Stage` validates the split, enters physics through the existing
controller if necessary, and calls `SimulationModeController.Separate`. A 2 m/s
relative spring velocity points backward along the craft's axis. The engine
weights the impulses by component mass; the upper stage and dropped section
retain total mass and linear momentum. The separator belongs to the booster.
The upper stage receives its new mass tensor, drag area and exhaust velocity;
both engines are cut, warp resets to 1×, and the player ignites the next engine.
Landed and active-window staging are intentionally unavailable.

The existing separation contract puts both centers at the same position at the
split tick; finite-size position offsets and angular-momentum redistribution
are not added here. Models can briefly overlap while the spring separates the
centers. Existing ground contact also treats a vessel as a point; rendering
adds cosmetic clearance near the ground, not new collision physics. Both are
explicit limits for the future finite-size craft-contact work.

Flight save v2 wraps unchanged engine save v10 and stores active/detached part
instances and stage count. It validates engine and dry/wet mass bounds, reserved
fuel and exclusive instance ownership before replacing the live session.
Sandbox v1 saves migrate into single-stage instance lists. Blueprint v1 stores
only the design; it never stores fuel already burned or flight state.

Regression checks cover port/adaptor composition, stable blueprint identities,
reserved fuel, changing COM, early-separation mass/momentum and unused booster
fuel, command boundaries, refusal on the pad, exact continuation before/after
staging, legacy migration and corrupt instance ownership. `--verify` additionally
runs the launch–separate–ignite–reload path and validates part meshes headlessly.


## Radial successor — 2026-10-03

The preceding axial design remains the migration reference. The approved
PROPOSAL-RADIAL-CONSTRUCTION.md supersedes its internal-only, one-engine and
sandbox-v2 limits. Game.Craft now compiles an immutable attachment tree and
explicit engine feeds; the sandbox translates per-tick plans into mounted
Engine.Sim thrusters. LegacyAxial remains solely for old blueprint/save inputs.
Side groups do not crossfeed. Fuel and assisted guidance update once per engine
tick, so warp batch grouping no longer changes the guided burn result.
Separation planning compiles every component before engine mutation. Radial
components use canonical local mount frames; their orientation/spin is changed
into that frame when the engine creates them. Root-containing core ownership,
linear momentum and explicit resource ownership are preserved.
