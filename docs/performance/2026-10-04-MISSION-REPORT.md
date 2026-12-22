# Landing and first mission completion — 2026-10-04

All remaining bounded sandbox milestones are implemented: deployed/retracted
landing supports, finite-size contact, hard-landing damage, pressure-dependent
engines, first orbital-return mission and persistent objective/debrief state.
Noah delegated interface decisions and waived the visual gate for this work.

## Validation

- Release solution build passes. The final incremental build reports zero
  warnings/errors; rebuilding engine/test sources also surfaces existing XML,
  nullability and analyzer warnings. No new landing/mission file warnings found.
- Full in-process xUnit run: **1,196 passed, zero failed, three existing reference
  generators skipped**. No infrastructure errors.
- Three separate `Demo.Sandbox --verify` runs pass takeoff, powered continuation,
  unbraked touchdown, authored impact persistence, both staging modes, reloads,
  and the full first mission. [Raw samples](2026-10-04-MISSION-SAMPLES.json).
- Gear tests cover all five size classes, actual fuel-consuming braking,
  deployment/tilted contact, crater reseating, changing COM, landed warp, defensive
  sample ownership and malformed footprint refusal. Tiny airless-world coverage
  verifies the footprint forces physics before impact under warp.
- Save tests cover old v10 engine/v3 sandbox migration, v11/v4 exact round trips,
  active landing-assist continuation, hard-impact wreck persistence, blueprint
  reuse and mission transition reloads. Existing v1/v2 migration tests still pass.
- Engine.Sim contains no `float` token in C# sources. `git diff --check` passes.
  No GSD references found in the source/docs scan.

## Complete flight evidence

The verification pilot uses the same throttle/pitch/staging controls as the UI,
with a real S starter upper stage (three tanks and gear) over an M heavy-lift
booster (two tanks). There is no position injection, free impulse or infinite fuel.
The pilot is a test harness; UI ascent remains manual and landing assist is optional.

| Result | All three runs |
| --- | ---: |
| Mission result | Complete |
| Simulated duration | 1,397.6 s |
| Maximum altitude | 125,586.03 m |
| Axial separations | 1 |
| Remaining propellant | 1,893.30 kg |
| Touchdown speed | 0.99028 m/s |
| Upper-stage ground samples | 52 |
| Game Tick calls | 4,811 |

The flight reaches periapsis >=80 km / apoapsis <=200 km, coasts unpowered for
30 seconds after the asteroid aftermath exists, deorbits, aerobrakes and returns
intact. Saves are restored at every objective transition. Numerical results
match across all runs. Whole mission elapsed headless times: **1.101, 1.273,
1.187 seconds**. These are stopwatch elapsed times, not processor-time counters;
rails coasting and game-level batching mean they are not per-physics-step timings.

## CPU cost with modular craft

The existing 19-part / 18,208-triangle radial test still creates six vessels after
both cuts. Nine 500-tick powered batches across the three runs took **66.36–107.16
ms**, median **69.40 ms**: approximately **0.133–0.214 ms/tick**, median **0.139**.
The earlier radial report's three batches were approximately 63, 63 and 83 ms.
The small samples are consistent with modest overhead, not evidence of a reliable
percentage regression or improvement. Near ground, a craft tests a bounded set
of local samples; away from ground a conservative sphere rejects the work. Model
triangle counts do not enter contact cost. Parts remain one rigid body per craft.

No GPU work was added to physics and no graphics, frame-time, laptop or minimum-
hardware claim is made. This does not replace the earlier 33-run performance
matrix. Further optimization should follow measured gameplay costs.

## Run it

```sh
dotnet run --project demos/Demo.Sandbox -c Release
dotnet run --project demos/Demo.Sandbox -c Release -- --verify
dotnet run --project demos/Demo.Sandbox -c Release -- --verify-mission
```

Choose **First Flight launcher preset**, then **Start First Flight mission**.
L controls gear; the HUD exposes eastward pitch, landing assist and objectives.
See the [roadmap walkthrough](../PLAN-FLIGHT-SANDBOX-AND-PARTS.md).

Remaining limits are explicit: sampled footprints, no suspension or vessel-to-
vessel collisions, coarse whole-craft landing damage, coincident-center stage
separation, and no career economy. Conditional RCS/electric/other specialist
modules await a mission need and their own resource/control contracts.
