# Flight sandbox and modular parts

Approved scope, 2026-10-02: first join the existing flight systems into one
sandbox, then establish a standard parts set with size classes and specialized
engines. Implementation complete through the first playable mission on 2026-10-04. Noah delegated the remaining interface decisions and waived the visual gate while away. This follows the completed CPU optimization implementation. Existing
visual/minimum-hardware performance acceptance remains separate.

## 1. Unified flight sandbox — accepted 2026-10-03 after startup fix

Run from the repository root:

```sh
dotnet run --project demos/Demo.Sandbox -c Release
```

- Orbit, Surface, and Landing starts in the same Sun–Terra–Luna system.
  Surface starts already landed; Landing starts 500 m above ground.
- Assisted prograde, retrograde, radial and normal burns; throttle and fuel
  cutoff; atmosphere, touchdown, takeoff and engine-owned warp restrictions.
- Map/flight toggle, independently retained camera distances, body/vessel
  focus, osculating orbit and periapsis/apoapsis readouts.
- Authored asteroid arrival begins at T+120 s. Its impact leaves persistent
  terrain. The event does not stop simulation time.
- F5/F9 disk saves include the world, event progression, controls and the
  active craft's part specifications. Failed loads retain the existing world.

| Control | Action |
| --- | --- |
| M | Map / flight |
| W / S | Throttle up / down by 10% |
| X | Cut thrust and request rails when safe |
| G | Separate booster; raise throttle to ignite the upper stage |
| L | Deploy / retract landing gear |
| Space | Pause / resume |
| , / . | Lower / raise requested warp |
| / | Reset requested warp to 1× |
| F5 / F9 | Save / load `sandbox-save.json` in the working directory |
| Right-drag / wheel | Orbit camera / zoom |

HUD buttons select burn direction, a new flight, size/engine presets, map focus,
impact-site view and rendering quality. New flight explicitly replaces the
current session. Save first if you want to keep it. Changing preset selections
only affects the next new flight.

Acceptance walk-through:

1. Surface start with an S starter engine; increase throttle and lift off.
   Toggle map while climbing, then cut/coast and inspect the changed orbit.
2. Save while burning; advance, reload and continue. Fuel, engine, warp,
   event progression and flight/map selection should return to their saved state.
3. Use Landing for touchdown practice: select radial out and throttle to slow
   the descent. Deploy gear with L and use landing assist, or brake manually. Hard landings damage or wreck the craft and disable its engines.
4. Orbit start; warp past T+120, select View impact site, inspect the crater,
   save/reload, and keep advancing. Confirm `/` restores 1×.
5. Try XS through XL and starter/vacuum/heavy-lift presets. Verify larger craft
   render at larger scale and the engine's performance affects flight.

Headless verification:

```sh
dotnet run --project demos/Demo.Sandbox -c Release -- --verify
```

This checks takeoff, powered save continuation, touchdown, impact persistence
and continued time. Final Release solution build succeeds without warnings;
the final validation results are recorded in the completion section below. The xUnit suite additionally covers input boundaries,
corrupt-load preservation, dry-mass cutoff and part validation. Graphical
startup could not connect to the Wayland display in the implementation session;
no screenshot, frame-rate or visual acceptance is claimed.

## 2. Modular vessel foundation — axial/radial construction and engine groups implemented

The editable `demos/Demo.Sandbox/parts.json` catalog has stable IDs and 44
validated definitions. Dimensions and balance values are initial defaults:

| Class | Stack diameter | Intended scale |
| --- | --- | --- |
| XS | 0.625 m | Probes and small craft |
| S | 1.25 m | Beginner rockets |
| M | 2.5 m | Medium launch vehicles |
| L | 3.75 m | Heavy vehicles |
| XL | 5 m | Massive vehicles |

Each class has a command pod, fuel tank, starter engine, vacuum engine,
heavy-lift engine, separator and landing-support definition. Four adapters
connect neighboring classes; five radial separator definitions provide side mounts. Size controls connection compatibility; role
controls engine behavior. Vacuum engines trade thrust for efficiency;
heavy-lift engines trade efficiency and mass for thrust. There is no automatic
"larger = better at everything" rule. Thrust and exhaust velocity interpolate from vacuum to authored sea-level factors. The isothermal atmosphere density supplies the pressure proxy; the actual engine force and fuel debit use the same interpolated values.

The sandbox now flies one- or two-stage axial craft. The Assembly / new flight
panel chooses each stage's size, engine role and one to four tanks. It inserts
matching separators and adapters, displays connected parts and liftoff
thrust/weight, and saves/loads blueprints in `sandbox-craft.json`. A wider
booster is supported; a narrower booster is refused in this first builder.

Part-instance IDs survive blueprint saves, flight saves and separation. A
connected stack remains **one** simulated Vessel. Its dry mass, propellant,
center of mass and inertia come from the connected parts. Only the bottom
stage's tanks feed its engine; upper-stage fuel stays reserved. The bottom
active tank drains first. Each engine has its own feed; engine groups share throttle without sharing fuel.

Press **G** in flight to separate. The separator stays with the discarded
booster, including any unused fuel. The booster becomes a second Vessel;
the player keeps controlling the upper stage. Throttle resets to zero, so
raise it to ignite the upper engine. There is no automatic staging. Landed
separation and staging during an active n-body encounter are refused.

The subagent-produced procedural models replace cubes: windowed capsules,
banded cylindrical tanks, hollow starter/vacuum bells, four-bell heavy-lift
clusters, separator rings and tapered adapters. Every class uses its nominal
diameter and shared port heights. Meshes are cached by part definition and
reused until the flight is replaced. Landing gear is attachable above the command stage engine, survives staging, and has deployed/retracted models matched to its four support points.

Sandbox save **v4** embeds graph connectivity, engine groups, per-tank fuel, gear state, damage, guidance controls and mission progression alongside engine save v11. Sandbox v1/v2/v3, engine v10 and blueprint v1 migrate on load. Blueprint v2 is separate from flight state; catalog edits
affect new designs without retuning existing saves.
See [construction/staging design](DESIGN-SANDBOX-CONSTRUCTION.md) for ownership,
resource and numerical rules. The approved Game.Craft domain API is now public; it references Core only.
The ground-contact addition is recorded in [landing and mission decisions](DESIGN-LANDING-AND-MISSION.md).

Construction walk-through (Noah accepted axial/radial combinations; further visual testing optional):

1. Open Assembly / new flight, keep Two stages checked, choose an S vacuum
   upper engine and S heavy-lift booster, one tank each; select Surface.
2. Raise throttle, climb, and use map/flight to inspect the modeled stack.
   The upper tank stays full while the booster burns.
3. Save, press G, raise throttle. Verify the upper engine lights and the booster
   moves away. Reload and repeat; stage count, parts and fuel should restore.
4. Try early separation while booster fuel remains. Save/reload after staging
   and confirm the booster remains present with the same remaining fuel.
5. Choose a larger booster; inspect the automatically connected adapters and
   distinct engine models. Save/load the blueprint before launching it.

Current validation: clean Release solution build, expanded `--verify` launch /
separate / upper-burn / reload check, and full headless suite. This environment
still cannot connect to Wayland; no graphical frame-rate or screenshot evidence
is claimed for the new builder/models.

### Radial booster controls and acceptance

In Assembly / new flight, choose Side boosters: None, Two opposite or Four
symmetric. Choose side size, engine and tank count; side size must not exceed
the core mount tank. The core and side engines burn together, each from its
own feed. Upper-stage propellant remains reserved. G first separates the whole
side set; increase throttle to resume the core burn. G next separates the axial
booster. All stages, including unused fuel in dropped boosters, survive reload.

Try S core stages with one S vacuum upper tank, two S starter lower tanks and
four XS heavy-lift side boosters with one tank each. Save while burning, stage
radially, reload and repeat, then stage axially. Model instances use cached
resolved poses, including radial bracket orientation and mount clearance.

`--verify` now executes this 19-part craft through both cuts and reloads. It
reports 18,208 submitted model triangles for the assembled design and six
vessels after both cuts. Three measured 500-tick burn batches took approximately
63, 63 and 83 ms in this environment (about 0.13–0.17 ms per simulated tick).
These are small headless CPU samples, not a GPU or minimum-hardware claim.
See [recorded sample](performance/2026-10-03-RADIAL-REPORT.md).

## 3. Landing and propulsion — implemented 2026-10-04

- Builder checkbox: **Upper-stage landing gear**. A four-foot support ring sits
  above the engine. L toggles it. It remains with the upper stage after separation.
- Every craft uses a bounded hull footprint. Terrain contact accounts for the
  vessel's orientation and current center of mass; the old renderer lift is gone.
  Deployment, landed attitude/COM changes and new craters reseat the same footprint.
- Upright supported landings up to 8 m/s remain intact; 8–20 m/s damage the craft;
  faster impacts wreck it. Hull contact tolerates only 2 m/s, with a 6 m/s wreck
  threshold. Damaged/wrecked craft cannot thrust or stage; start a new flight.
  These are initial game balance thresholds, not material engineering limits.
- **Landing assist** brakes against ground-relative velocity with real engine
  force and fuel. It forces 1× and cuts out at touchdown. Deploy gear first and
  keep enough fuel. It cannot rescue an underpowered or fuel-empty vehicle.
- Engines have authored vacuum/sea-level performance. Starter retains 88%, vacuum
  45%, heavy-lift 95% of rated vacuum thrust/exhaust at Terra sea level. Old saved
  definitions without curves retain their old constant performance.

This is finite-size sampled ground contact, not suspension or mesh collision.
Connected parts remain one rigid body. Separation still uses the existing
coincident-center impulse contract, and vessels do not collide with each other.

## 4. First playable mission — implemented 2026-10-04

In Assembly / new flight select **First Flight launcher preset**, then **Start
First Flight mission**. The preset is an S starter upper stage with three tanks
and gear, over an M heavy-lift booster with two tanks. Other designs are allowed.

1. Launch from Terra. Use **East / pitch** and the pitch slider: 90° points up,
   0° along the east horizon. Gradually pitch east as altitude increases.
2. Stage with G when the booster empties, then raise throttle again. Aim for
   periapsis >=80 km and apoapsis <=200 km; burn near the horizon at apoapsis to
   raise periapsis. The mission HUD shows the current objective.
3. Cut thrust and coast in that orbit for 30 simulated seconds. Warp is available.
   The authored asteroid arrives at T+120 s and produces a persistent crater;
   the mission waits for its aftermath before advancing. **View impact site**
   lets you inspect it, but camera direction does not gate progression.
4. Burn retrograde to lower periapsis into the atmosphere (around 15 km in the
   verified flight). Coast through atmospheric braking. Near 8 km on that
   preset's descent, enable landing assist with gear deployed. A different
   craft or approach may require earlier braking.
5. Return intact to Terra. The saved debrief records touchdown speed, remaining
   fuel and elapsed time. Hard landing produces a failure debrief. Saves preserve
   each objective transition and guidance state, and completed results remain
   historical if you later take off again.

`--verify` includes a complete flight using real burns, separation, atmospheric
braking and powered touchdown. `--verify-mission` prints its objective transitions.
The verification pilot is a test harness; the UI provides manual pitch and landing
assist, not automatic ascent. No teleportation or unlimited fuel is used.

## Completion and scope

All three remaining bounded milestones are implemented. The Release solution builds and 1,196 tests pass (three existing reference generators skipped). Final numerical results
and CPU measurements: [2026-10-04 report](performance/2026-10-04-MISSION-REPORT.md).
No visual sign-off is needed to continue, as requested; no new graphical or
minimum-hardware performance claim is made.

Conditional future modules (RCS, dedicated landing engines, electric propulsion)
remain future work until a mission needs their resource/control contracts.
Arbitrary asymmetric construction, crossfeed, per-part damage breakup, suspension,
career economy, general editors and scripting are outside this milestone.
