# Authored encounters (Phase 13d)

Run `dotnet run -c Release --project demos/Demo.Phase13d`.
Edit `demos/Demo.Phase13d/events.json` and press R to reload it. In a
standalone build, the demo uses the copy beside the binary instead.
B tries the deliberately broken example. Both construct a candidate world
first. Failed validation preserves the current world. Reload starts a new
scenario; it does not patch events into a running encounter.

The asteroid launches at 10 seconds. I stages Ranger on an intercept course;
the range readout shows the approach. W toggles Ranger's prograde burn.
The intruder starts at 60 seconds and its window ends at 360 seconds.
Its outlined marker indicates an otherwise subpixel black hole, not its
physical radius. E toggles automatic encounter framing; T toggles ship focus.
RMB/wheel moves the camera, comma/period
change requested warp, `/` resets it to 1x, Space pauses, and F5/F9 save/load `phase13d-save.json`.
Collision damage, asteroid deflection and ship destruction are game policy;
this demo exercises interception geometry, gravity, escape burns and aftermath.
The HUD distinguishes requested warp, ticks actually advanced per update and
current limits. Physics vessels cap at 100x; an active encounter can lower
this further through adaptive integration. Full analytic warp returns when
safe coasting vessels return to rails after the window. The demo ship starts
with 500 kg dry mass and 500 kg fuel. Burns stop before consuming dry mass
(or on landing), and the clock keeps running. Fuel and the warp-limit reason
are displayed. The separate Phase13c demo retains its configurable impact
glare and hazards.

## Definition

```json
{"events":[
  {"id":"scar","trigger":{"type":"atTime","seconds":5},"effects":[
    {"type":"addCrater","target":"Terra","direction":[-1,0,0],
     "radiusMeters":1000,"depthMeters":100,"rimHeightMeters":20}
  ]}
]}
```

Use either `trigger` or a `triggers` array. Multiple triggers are latched AND
prerequisites, not conditions that must remain true simultaneously. IDs are
unique, case-sensitive strings. One-shot events run in document order with
same-tick dependency closure. No loops, expressions or external callbacks
are authored in JSON. Comments and trailing commas are accepted.

| Trigger | Required fields | Meaning |
| --- | --- | --- |
| `atTime` | `seconds` | Absolute simulation time, enclosing tick |
| `afterEvent` | `eventId`, `delaySeconds` | Resolved predecessor plus nonnegative delay |
| `onProximity` | `bodyA`, `bodyB`, `distanceMeters` | Centre-to-centre threshold, equality included |
| `onVesselProximity` | `target`, `distanceMeters` | Any vessel versus body centre |
| `onImpact` | `target` | Body contact, vessel touchdown or debris surface impact. Optional `impactor`: only the rock of that name, so a landing craft does not count |
| `onFlag` | `flag` | The game raised this flag (`ScenarioEventController.SetFlag`) |

All distances, masses, speeds, gravitational parameters, times and vectors
are finite SI values. Vectors are `[x,y,z]` in the engine's Y-up frame.
Impactor `impactLatitude` and `impactLongitude` are the legacy degree fields;
they convert once on spawn. Body references must already exist or name a
predecessor output through `afterEvent`. An n-body intruder may name itself
as a participant and in its own resolution. A missing runtime target or a
failed/skipped prerequisite records `Skipped`, not an endless retry.

| Effect | Required fields | Optional fields/defaults |
| --- | --- | --- |
| `spawnImpactor` | `target`, `massKg`, `radiusMeters`, `approachSpeed`, `impactLatitude`, `impactLongitude` | `name`: event ID + `-impactor`; `startAltitude`: target radius; `dragArea`: 0; `entryAngleDegrees` (5 to 85) with `headingDegrees` |
| `spawnIntruder` | `name`, `parent`, `mu`, `mode` (`soi`/`nbody`), `position` and `velocity` or an `encounter`; `radiusMeters` unless `blackHole:true` | `blackHole`: false; `bodies` required for nbody; `options`, `resolution` |
| `promoteNBody` | `bodies` | `options`, `resolution`, `aim` |
| `collide` | — | Only in a `resolution`. `debrisParticles` (8 to 2048): 640; `seed` |
| `disrupt` | `target`, `fragments`, `debrisParticles`, `seed` | `bandHalfWidthFraction`: 0.3; `settled`: false |
| `addCrater` | `target`, unit `direction`, `radiusMeters`, `depthMeters`, `rimHeightMeters` | `impactor` instead of `direction`; the sizes may then be left out |
| `nudgeBody` | `target`, `deltaV` `[prograde, normal, radial]` | — |
| `setAtmosphere` | `target`, `atmosphere` | Atmosphere is null or `{seaLevelDensity,scaleHeight,topAltitude,composition?}` |
| `spawnDebris` | `name`, `parent`, `particleCount`, `totalMassKg`, `minPeriapsis`, `maxApoapsis`, `maxInclination`, `meanParticleRadius` | `seed`: derived from master seed/event ID; `dragArea`: 0 |
| `formMoon` | `sourceField`, `name`, `density` | Source is a named predecessor field |
| `removeBody` | `target` | `removeDebrisFields`: named predecessor fields to consume atomically; `onlyIfUnbound`: false |

An event may also carry `unlessFlag`: when the flag has been raised by the time the event
is due, it is `Skipped` with `event-flag-suppressed`. `expiresWith` names another event;
once that one has finished, an event still waiting for its triggers is `Skipped` with
`event-expired` instead of staying armed for ever.

**Rocks that hit where they are aimed.** With `entryAngleDegrees` and `headingDegrees` (0
north, 90 east) the impactor arrives at `approachSpeed`, relative to the ground, along that
path, planet rotation included. Without them it falls straight down as before. The path
ignores drag, so leave `dragArea` at 0. Pair it with a crater that reads the real impact:

```json
{"id":"rock","trigger":{"type":"atTime","seconds":9700},"effects":[{"type":"spawnImpactor",
  "name":"Rock","target":"Terra","massKg":2.2e9,"radiusMeters":56,"approachSpeed":6000,
  "impactLatitude":5,"impactLongitude":-134.76,"startAltitude":300000,
  "entryAngleDegrees":25,"headingDegrees":339}]},
{"id":"scar","triggers":[{"type":"afterEvent","eventId":"rock","delaySeconds":0},
  {"type":"onImpact","target":"Terra","impactor":"Rock"}],
 "effects":[{"type":"addCrater","target":"Terra","impactor":"Rock"}]}
```

A crater made by an impactor takes its size from mass and impact speed unless given one,
and removes the spent rock. `impactLongitude` has the opposite sign to the map longitude.

**Intruders that keep an appointment.** `encounter` replaces `position` and `velocity` and
is worked out when the event fires, so the same file works on any date:
`{body, afterSeconds, missDistance, semiMajorAxis}` with optional `approachAngleDegrees`
(from the line to the star; positive overtakes, negative meets head-on),
`inclinationDegrees` and, for a moon, `phaseDegrees` (wait until the moon is this far round
from the point farthest from the star). `parent` must be the root.

`settled:true` on `disrupt` puts the ring where the debris would circularise and tilts it
evenly about the moon's own orbit. Use it for a moon that is not on a round orbit.

`fragments` is an integer 0–32 or an array of
`{name,fraction,direction}`. Fractions are positive and sum below one; the
remainder becomes debris. The integer form assigns half the mass equally
among fragments (zero assigns all mass to debris) and deterministic ring
directions. Directions set initial offsets; the weighted centre is removed.
Generated names are `event-id-fragment-0`, etc. Conservation correction can
refuse unsuitable seeded geometry rather than publish negative masses.

Options are `relativeTolerance` (1e-10),
`absolutePositionToleranceMeters` (1e-3),
`absoluteVelocityToleranceMetersPerSecond` (1e-6), and
`maxWindowSimSeconds` (1e8). Only one window may be active. Other events
remain ready until it resolves. Immediate body effects form one transaction.
A window opener starts `Running`; its other effects plus
`resolution:{"effects":[...]}` execute at contact or deadline. Resolution
cannot open another window or spawn a vessel. `spawnImpactor` must stand
alone in its event. `soi` intruders can share an ordinary body transaction.

`formMoon` consumes the surviving field only for the Moon outcome. Ring
and Escape retain particles and report the outcome in `Detail`. This is
analytic disk resolution, not self-gravitating particles. Black-hole capture
radius defaults to `2*mu/c²`; forces and capture remain Newtonian.

## Worlds that collide

`promoteNBody` with an `aim` sends one of its bodies into another:

```json
{"id":"luna-falls","trigger":{"type":"atTime","seconds":75600},"effects":[
  {"type":"promoteNBody","bodies":["Terra","Luna"],
   "aim":{"body":"Luna","at":"Terra","afterSeconds":20600,"impactParameter":0.65}}]}
```

| `aim` | |
| --- | --- |
| `body`, `at` | Both among the `bodies`. `body` must go round `at`, or both round the same third body |
| `afterSeconds` | 60 to 1e8. From now until they touch, within 1 %. If the way there in that time leads through their planet, up to twice as long |
| `impactParameter` | 0 to 0.97: the sine of the angle at which they meet. 0 is head on, 1 would be a touch. A flat hit (0.5 to 0.7) leaves a ring |

The push itself is not explained: something in your story has to do it. The planet of two moons belongs into `bodies` too.

What the contact does is not for the author to say. It follows from the masses, the speed and the angle: one world with a ring, one
with a basin in it, a graze after which both go on, or rubble. Very fast ones (a short `afterSeconds` over a long way) leave nothing of
either, and what their planet cannot hold goes round the sun. The rules and their sources are in PRECISION.md, section 91. `collide` in the
`resolution` only sets the number of pieces and the seed; without it the same thing happens. Any two worlds that touch in a window collide,
aimed or not, unless the `resolution` of that event says itself what becomes of one of the two (`disrupt`, `removeBody`, `nudgeBody`).

Afterwards:

- The larger world keeps its name, with another mass, orbit, spin, and radius if it melted. The smaller one is gone, except after a graze.
- Moons of a lost world go on round whoever holds them, or are lost too.
- A melted world has new ground: no craters, sea, named places or known biomes. It cools within some weeks, and until then it burns what comes near.
- Craft on either world are lost if it melts or breaks up. Whoever stands far from the blow has until the front comes round.
- `atTime` events that need a world which is gone are `Skipped`, as ever.

**What one sees** follows from the same record, so there is nothing to describe: the falling moon cracks open, the flash, the curtain of
rock, the fire round the globe, and new ground that cools. Only how a melted world looks in the end is yours. Write `planets/<id>-remade`
for one world, or replace `planets/new-ground` for all that have none of their own; both are ordinary looks (see MODDING.md). The air of
the old world stays over it and is thick with dust for a few weeks, unless the new look has an `atmosphere` itself.

**The light** at the place depends on the hour. A set that is composed for one evening says `onTheCalendar` (see below), or it happens at
night for half of all players. Give two worlds that both go round the sun a date of their own (`atTime`) rather than a trigger that comes as
a surprise: their way takes a second or two to find, and with a date the game has found it before anybody waits for it.

A way that cannot be found makes the event `Failed` with `collision-no-course` and leaves everything as it was. The star itself cannot be hit, and systems with a
pair of suns refuse windows altogether.

**In a career**, a melted home world is the end of all launches. The game says so once and refuses new flights with the reason. It does not stop you from
writing that story; tell players that it is one. The flags `lost.<Body>` and `remade.<Body>` and the signal `worldsCollided` are there to react to it.

## Adding events to a running world

`BodyStateController.AddEvents(scenario)` installs a definition, or appends it to the one
already there. Event ids and output names must be new; the combined definition is validated
as a whole and refusal changes nothing. It is refused during an n-body window. `atTime` is
absolute in the engine. In the game, `WorldEventSet.Build(system, startSeconds)` shifts it
and `FlightSession.AddEvents(id)` counts from now. A set in `content/<pack>/events` adds:

- `headlines`: event id to `{"text", "stopWarp"}`, raised as `WorldEvent` or, for craters,
  `BodyImpact` flight events
- `localTime`: count from the start of a day at the launch site
- `onTheCalendar`: count from the first day of the calendar as long as those dates are still
  ahead, and from now after that. For something composed for one evening: the worlds stand
  where you put them, whatever hour the flight began at
- `world`: the system it was written for

Flags are saved and never lowered. Saves without flags are byte-identical to before.

## Validation and persistence

Limits: 1 MiB JSON, depth 32, 256 events, 8 triggers and 32 effects per event,
32 window participants, 2,048 live debris particles, and 1e8 seconds per
window. Unknown properties, duplicate properties and dependency cycles fail
validation. Existing hierarchy, transaction, crater and n-body limits apply
again at execution. Refused effects record `Failed` without partial mutation.
A failed window resolution remains available for explicit game policy;
further integration refuses until the window is resolved. The game sets
`BodyStateController.GivesUpHopelessWindows`: a window nobody has resolved by
the next advance, or one the solver cannot carry further, then ends with its
event as `Failed`. Its bodies stay on the paths they are on, or return to the
orbits they had before when the hierarchy cannot hold those. A window opened
by code rather than by an event is never given up.

Numbers have ceilings as well as floors: dates 1e13 s, speeds 1e9 m/s,
positions 1e20 m, sizes 1e12 m, masses and `mu` 1e35. Window tolerances may
not go below 1e-13 (relative), 1e-6 m and 1e-9 m/s, where rounding is larger
than the error asked for. A system holds at most 500 bodies, counting those
that events add.

Stable validation rules include `event-syntax`, `event-schema`, `event-limit`,
`event-invalid-number`, `event-unknown-parameter`, `event-unknown-trigger`,
`event-unknown-effect`, `event-unknown-body`, `event-duplicate-id`,
`event-duplicate-output`, `event-missing-dependency`, `event-missing-output`,
`event-circular-dependency`, `event-incompatible-effects`, and
`event-impossible-proximity`. The last only rejects proved disjoint finite
orbital radial ranges. Window scope preserves `nbody-root-participant` and
`nbody-duplicate-body`. `intruder-mass-exceeds-root` is a warning about the
fixed-root approximation. Runtime refusals include `event-effect-refused`,
`event-resolution-refused`, `event-window-abandoned`,
`event-target-unavailable` and `event-proximity-work-limit`: the moment of an
`onProximity` or `onVesselProximity` trigger could not be worked out, because
the distance asked for is the one the bodies keep. Only that event fails.

Save v10 embeds definitions, original authoring hierarchy, latched ticks,
states, field identities and window ownership; body outputs retain their
authored names in the saved hierarchy. It needs no external event file.
v9 saves are rejected under the project's no-migration policy. Notifications
run after state publication; a throwing observer never replays a mutation.

## Reproduction

```sh
dotnet test SpaceProgram.slnx -c Release
dotnet run -c Release --project demos/Demo.Phase13d -- --verify docs/performance/phase13d-events.json
dotnet run -c Release --project demos/Demo.Phase13d -- --snapshot 200 /tmp/13d-low.png
dotnet run -c Release --project demos/Demo.Phase13d -- --snapshot-high 200 /tmp/13d-high.png
```

Snapshots also write `.save.json` alongside the image, allowing exact
comparison across graphics quality. `--verify` checks pending/running and
resolved saves, repeat runs at requested 1/100/1,000,000 warp, the authored
flyby distance, and a staged interception within 100 metres. Its warm tick
timings and cold maximum are diagnostics, not frame-rate guarantees.
