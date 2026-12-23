# Scripts

You can write programs for the computer of your craft, and mods can bring some. They are written in Lua, and all you need is a text editor.

There are two kinds, and they speak the same language:

- **Programs** are started by hand, on the **Computer** page of a flight (F6, or the last pages of the drawer with a pad). Four come with the game:
  one flies into orbit, one carries out a planned burn, and two come down again. The rest are yours to write.
- **Scripts of a mod** can also run by themselves in every flight. That is how a mod tells a story.

A script flies the way you do: with the throttle, the stick, the stages and the map. It cannot move a craft, fill a tank or
change an orbit by wishing for it. And **a hand on the stick always wins**.

- [Your first program](#your-first-program)
- [Flying by program](#flying-by-program)
- [Time](#time)
- [Everything a script can read](#everything-a-script-can-read)
- [Everything a script can do](#everything-a-script-can-do)
- [Scripts in a mod](#scripts-in-a-mod)
- [The language](#the-language)
- [What there is](#what-there-is)
- [What is different from Lua](#what-is-different-from-lua)
- [How much a script may use](#how-much-a-script-may-use)
- [Saving](#saving)
- [When something goes wrong](#when-something-goes-wrong)
- [Fast scripts](#fast-scripts)
- [For us: how the walls are built](#for-us-how-the-walls-are-built)

## Your first program

Put this into a file called `hop.lua` in `~/.local/share/SpaceProgram/programs`. The Computer page shows the folder.

```lua
-- Up to a thousand metres, and home by parachute.
ship.point(85, 90)
ship.throttle(1)
ship.stage()
wait_until(function() return flight.altitude > 1000 end)
ship.throttle(0)
wait_until(function() return flight.vertical_speed < 0 end)
while craft.stages > 0 do ship.stage() wait(2) end
wait_until(function() return flight.landed end)
print("Home again after", math.floor(flight.time), "seconds")
```

Take First Light or any other stock rocket with a parachute to the pad, open the Computer page, press **Look again**, and **Start** beside *hop*.

What it says, line by line: point the nose 85 degrees above the horizon, towards 90 on the compass, which is east. Full throttle. Light the engine.
Wait until we are above 1,000 metres. Throttle off. Wait until we are falling. Then fire every stage there is, two seconds
apart, until only the capsule is left; the last stage is the parachute. Wait for the ground, and say so.

What `print` says is on the Computer page, under the name of the program. The first comment in a file is its description there. Change the file, press
Start again, and the new text runs. **Make a copy** puts one of the game's own programs into your folder, so that you can take it apart.

## Flying by program

This one hovers. It asks ten times a second how fast it ought to rise, and pushes a little more or less than its own weight:

```lua
-- Hovers fifty metres above the ground for half a minute, then comes down gently.
ship.hold("up")
ship.stage()
local stop = flight.time + 30
while flight.time < stop or not flight.landed do
  local climb = (50 - flight.height) / 5                 -- how fast we want to rise, in m/s
  if flight.time > stop then climb = -2 end
  local push = 1 + (climb - flight.vertical_speed) / 5   -- 1 is just enough to carry us
  ship.throttle(push * craft.weight / craft.max_thrust)
  wait(0.1)
end
ship.throttle(0)
```

- **Whoever touches the stick has the craft.** Moving the stick, the throttle or the stability system takes the controls from a program at once,
  and the screen says so. The program then waits. **Go on** on its page gives them back, with the throttle and the nose as it had them.
  Gear, lamps, stages and warp do not take over; you can help with those.
- **That goes for all of them.** No script gets the controls again before you press Go on or start one, however many there are and whichever mod they come from.
  One that let go of the controls less than a minute ago counts as flying.
- **A warp that you stop stays stopped.** From then on `ship.warp_to` gives false until the moment it was heading for. A script does not warp past your own warp or past an appointment either.
- **While a program flies**, its name stands beside the speed.
- **It follows the same rules as you.** Without crew, charge or whatever else a craft needs to obey, commands do nothing until it obeys again. A stage that you could not fire now, it cannot fire either.
  Every `ship` command gives `true`, or `false` and the reason: `local ok, why = ship.stage()`.
- **Only one program flies at a time.** Others can run beside it and watch.
- **When a program ends or fails**, it lets go: the throttle stays where it is and the nose stays where it points.
- **A program belongs to the craft it was started on.** When you fly another craft, or come back later, it waits until you press Go on.
- **Two ways down.** Both begin in a low orbit. *Landing with engines* is for worlds with little air or none, such as Luna and Rust. It looks for level ground, goes there if the tanks
  allow it, and opens parachutes if there are any. *Landing with parachutes* is for thick air, as on Terra. It leaves everything but the capsule behind, so start it when you need nothing else any more;
  it takes the ground as it comes, and the water.
- **Water.** Coming down on a sea is a landing too. From the first touch `flight.landed` is true, `flight.situation` is `"splashed"` and `flight.height` is 0. The craft sinks in and may roll over;
  after 40 seconds at the latest it lies still, and time can run fast again. Over water `ground.look` gives `nil`, so ask `if slope then` before you reckon with it. A frozen sea is ground like any other.
- **The ground can be looked at**, up to 5 km from the craft: `local slope, rise = ground.look(100, 0)` is the place 100 m to the east. The landing panel shows the same slope, and where it is too steep ahead,
  a green ring lies on the nearest level place. Most landers stand on 7 degrees; tall ones fall over.
- **Stages run dry.** In that moment `craft.max_thrust` is 0, and dividing by it gives infinity. The throttle takes that as "all the way"; in your
  own sums, look at `craft.stage_spent` first. The game's own programs show how.

## Time

`wait(seconds)` is how a script lets time pass. Without it a script does its work in one moment and is over.

- The clock of the game has ticks of 0.02 seconds. A wait ends at its very tick, at any warp: `wait(3600)` is an hour and not a tick more, also at a million times.
- The shortest wait is 0.1 seconds. That is often enough to fly by, because the stability system works at every tick in between.
- At high warp a script that waits only briefly gets fewer turns: at most ten in each step of the game. At 10x and below nothing changes; at 1,000x it is asked every two seconds.
- `flight.time` counts from the start of the flight, `flight.clock` for the whole world. `ship.plan` and `ship.warp_to` want the clock.
- Readings are those of the moment of your turn. They change only while you wait.

`on` calls a function whenever something happens, while the rest of the program goes on; `wait_for` stands still until it does:

```lua
on("stageSeparated", function(what) print("A stage is gone at", math.floor(flight.altitude), "m") end)
local what = wait_for("liftoff", 600)
if what then print("Up we go, after", what.time, "seconds") else print("Nobody has launched us") end
```

## Everything a script can read

These tables can only be read. All of it is in metres, seconds, kilograms and newtons; angles are in degrees, because the
instruments show them so. `math.sin` and its relatives want radians: `math.sin(math.rad(flight.pitch))`. What does not exist just now is nil,
such as `target.distance` without a target or `orbit.apoapsis` on the ground.

<!-- readings: written by ScriptGuideTests -->
| `flight` | | |
| --- | --- | --- |
| `flight.time` | s | since the start of the flight |
| `flight.clock` | s | the clock of the whole world, for `ship.plan` and `ship.warp_to` |
| `flight.altitude` | m | above sea level |
| `flight.height` | m | from the lowest part of the craft down to the ground or the water; 0 for one that swims |
| `flight.vertical_speed` | m/s | upwards; less than 0 on the way down |
| `flight.horizontal_speed` | m/s | over the ground |
| `flight.speed_east` | m/s | over the ground; less than 0 towards the west |
| `flight.speed_north` | m/s | over the ground; less than 0 towards the south |
| `flight.surface_speed` | m/s | past the ground and the air, in all directions together |
| `flight.orbital_speed` | m/s | as orbits count it, without the turning of the world |
| `flight.pitch` | degrees | of the nose above the horizon: 90 is straight up |
| `flight.heading` | degrees | of the nose on the compass: 0 is north, 90 is east |
| `flight.climb_angle` | degrees | of the way it is going over the ground, above the horizon |
| `flight.roll` | degrees | about the long axis |
| `flight.latitude` | degrees | north of the equator |
| `flight.longitude` | degrees | east |
| `flight.situation` | text | prelaunch, landed, splashed (in the water), flying, suborbital, orbiting or escaping |
| `flight.landed` | true or false | standing on the ground, lying on another craft or in the water. A craft that has just come down on water rolls about for some seconds |
| `flight.pressure` |  | of the air; 1 is Terra at sea level |
| `flight.air_density` | kg/m3 |  |
| `flight.dynamic_pressure` | Pa | the push of the air |
| `flight.mach` |  | times the speed of sound |
| `flight.angle_of_attack` | degrees | between the nose and the way through the air |
| `flight.g_force` | g | what somebody aboard feels |
| `flight.sunlight` |  | 1 in full sun at home, 0 in the shadow |
| `flight.warp` |  | how many times faster time goes |

| `orbit` | | |
| --- | --- | --- |
| `orbit.apoapsis` | m | highest point above sea level; `math.huge` on the way out of here |
| `orbit.periapsis` | m | lowest point above sea level; less than 0 when the way leads into the ground |
| `orbit.time_to_apoapsis` | s |  |
| `orbit.time_to_periapsis` | s |  |
| `orbit.period` | s | once round |
| `orbit.eccentricity` |  | 0 is a circle; 1 and more does not come back |
| `orbit.inclination` | degrees | against the equator |

| `craft` | | |
| --- | --- | --- |
| `craft.name` | text |  |
| `craft.mass` | kg |  |
| `craft.weight` | N | what the world here pulls it down with; `craft.weight / craft.max_thrust` is the throttle that carries it |
| `craft.throttle` | 0 to 1 |  |
| `craft.thrust` | N | of the engines now |
| `craft.max_thrust` | N | of the engines at full throttle, at this height |
| `craft.max_acceleration` | m/s2 | what full throttle would give, without gravity |
| `craft.delta_v` | m/s | what all stages have left |
| `craft.stage_delta_v` | m/s | what the burning stage has left |
| `craft.stage_burn_time` | s | how long the burning stage lasts at full throttle |
| `craft.stages` |  | how often `ship.stage` can still be called |
| `craft.stage_spent` | true or false | time for `ship.stage`: no engine is lit yet, or those that are have burned out, and there are more to come |
| `craft.next_stage` | text | what `ship.stage` would do: ignition, separate, release, jettison or parachutes; none if there is no other |
| `craft.fuel` | kg | in all tanks |
| `craft.stage_fuel` | kg | for the engines of the burning stage |
| `craft.monopropellant` | kg | for the small thrusters |
| `craft.charge` | 0 to 1 | of the batteries |
| `craft.stress` |  | on the joints; at 1 something breaks |
| `craft.heat` |  | of the hottest part; at 1 it is lost |
| `craft.has_lights` | true or false | there are lamps on it |
| `craft.lights` | true or false | they are on |
| `craft.seats` |  | for people |
| `craft.gear_down` | true or false |  |
| `craft.parachutes` |  | still packed |
| `craft.parachutes_open` |  |  |
| `craft.parachute_state` | text | what would become of a packed one here: waiting in thin air, safe, risky or unsafe; none if there is none |
| `craft.damaged` | true or false | something has been lost already |
| `craft.has_control` | true or false | somebody or something aboard obeys |
| `craft.connected` | true or false | an antenna reaches home |

| `body` | | |
| --- | --- | --- |
| `body.name` | text | of the world whose pull counts here |
| `body.radius` | m | up to sea level |
| `body.mu` | m3/s2 | strength of its pull: a circle at the distance r from the middle takes the speed `math.sqrt(body.mu / r)` |
| `body.gravity` | m/s2 | here |
| `body.air_height` | m | where the air ends; 0 without any |
| `body.air_density` | kg/m3 | at sea level; 0 without any |
| `body.day` | s | once round itself; `math.huge` if it does not turn |

| `target` | | |
| --- | --- | --- |
| `target.name` | text | of the craft or world that is targeted |
| `target.distance` | m |  |
| `target.closing_speed` | m/s | less than 0 when it gets further away |
| `target.closest_distance` | m | how near the two come if nobody does anything |
| `target.time_to_closest` | s |  |

| `burn` | | |
| --- | --- | --- |
| `burn.delta_v` | m/s | what is left of the next planned burn |
| `burn.duration` | s | at full throttle; `math.huge` if the fuel does not last |
| `burn.time_to_ignition` | s | so that the middle of the burn falls on its moment |
| `burn.time_to_node` | s | until that moment |

| `career` | | |
| --- | --- | --- |
| `career.here` | true or false | this flight belongs to a career |
| `career.pilot` | text | the name of whoever flies this craft; nil if nobody is aboard |
| `career.days` |  | since it began |
| `career.funds` |  |  |
| `career.science` |  |  |
| `career.reputation` |  |  |
<!-- end -->

## Everything a script can do

*Needs* is what the entry of a mod's script has to ask for; see [below](#scripts-in-a-mod). Your own programs may fly and speak.

<!-- commands: written by ScriptGuideTests -->
| | What it does | Needs |
| --- | --- | --- |
| `wait(seconds)` | Does nothing for so long. The game goes on. |  |
| `wait_until(function, seconds)` | Waits until the function gives true. Gives false if the seconds are over before that; they can be left out. |  |
| `wait_for(event, seconds)` | Waits for something to happen, and gives what is known about it: a table with `name`, `time`, `subject`, `text`, `amount` and `body`. Nil if the seconds are over before that. |  |
| `on(event, function)` | Calls the function each time this happens, with the same table. The program goes on in the meantime. |  |
| `ground.look(east, north)` | Looks at the ground so many metres east and north of the place right below the craft. Gives its slope in degrees, as the landing panel shows it, how many metres higher it is there, and its latitude and longitude. Nil over water, and more than 5 km from the craft. Four looks fill a turn. |  |
| `ship.throttle(share)` | 0 is off, 1 is full, and the lever stops there. | Fly |
| `ship.point(pitch, heading)` | Turns the nose there and keeps it there, as the world turns below: degrees above the horizon, and on the compass. | Fly |
| `ship.hold(direction)` | Turns the nose there and keeps it there: one of the directions below. | Fly |
| `ship.steer(pitch, yaw, roll)` | Moves the stick and leaves it there, from -1 to 1 each. `ship.steer(0, 0, 0)` lets go of it. | Fly |
| `ship.stage()` | Fires the next stage. | Fly |
| `ship.gear(down)` | Landing legs out, or in. Once a second at most. | Fly |
| `ship.lights(on)` | The lamps on the outside. | Fly |
| `ship.thrusters(on)` | The small ones that turn and shift the craft. | Fly |
| `ship.panels(open)` | Solar panels that fold. Once a second at most. | Fly |
| `ship.parachutes()` | Lets go of all that are packed. | Fly |
| `ship.plan(clock, prograde, normal, up)` | Plans a burn for a moment of `flight.clock`: m/s along the way, across it and away from the world. | Fly |
| `ship.clear_plan()` | Forgets all planned burns. | Fly |
| `ship.warp_to(clock)` | Lets time run faster until then, and slows down in time. | Fly |
| `ship.let_go()` | Gives the controls back to the pilot, with the throttle and the nose as they are. | Fly |
| `say(who, text)` | Somebody speaks on the radio: one of the people in `characters`, or any other name. Gives the seconds until it has been said, or false if there is too much to say already. | Speak |
| `career.note(name, value)` | Writes something down in the career: true, false, a number or a text. The flag is called `your-mod.name`, and missions, conversations and texts can wait for it. Gives false outside of a career. | Career |
| `career.flag(name)` | Reads any flag of the career as a text, those of the game included. Nil if it is not there. |  |
| `world.tell(flag)` | Tells the events in `events` that something has happened: those with this `onFlag` begin. Gives false if nothing in this world waits for it. | Events |

Directions for `ship.hold`: `attitude`, `prograde`, `retrograde`, `surface_prograde`, `surface_retrograde`, `normal`, `antinormal`, `up`, `down`, `burn`, `target`, `away_from_target`. *Up* is away from the world, *surface* counts the speed over the ground, and *burn* is the next planned one.

Events for `on` and `wait_for`, explained in [the modding guide](MODDING.md#triggers): `ignition`, `shutdown`, `flameout`, `stageSeparated`, `liftoff`, `touchdown`, `damaged`, `destroyed`, `gearDeployed`, `gearRetracted`, `parachuteDeployed`, `overheating`, `reentry`, `space`, `enteredBody`, `orbit`, `impact`, `worldEvent`, `maneuverComplete`, `science`, `partFailed`, `splashdown`, `chuteTorn`, `powerLost`, `powerRestored`, `stageActivated`, `craftSwitched`, `tippedOver`, `structuralFailure`, `fairingJettisoned`, `panelsDeployed`, `panelsRetracted`, `monopropellantGone`, `overstressed`, `collision`, `portsCaught`, `docked`, `undocked`, `storesMoved`, `blast`, `worldsClosing`, `worldsCollided`, `missionAccepted`, `missionCompleted`, `missionFailed`, `objectiveMet`.

They come every time, except `orbit`, which comes once for each craft. Two are known to scripts alone: `craftSwitched`, when you fly another craft from now on, and `monopropellantGone`.
<!-- end -->

## Scripts in a mod

A script of a mod is an entry in `scripts/` and a `.lua` file beside it:

```json
{
  "id": "night-shift",
  "name": "The night shift",
  "description": "Somebody keeps you company on the dark side.",
  "starts": "EachFlight",
  "may": ["Speak", "Career"]
}
```

| | |
| --- | --- |
| `file` | The `.lua` file in `scripts/`. If left out, it is the `id` with `.lua` |
| `starts` | `ByHand`: a program for the Computer page. `EachFlight`: runs by itself in every flight; a mod has one of these at most |
| `may` | What it does besides reading: `Fly`, `Speak`, `Career`, `Events` |

**The player reads `may` before switching the mod on**, in plain words, on the Mods screen. A call to anything that is not there ends the script with
a message that says what to add.

**A story is a script that mostly waits.** It is written in the order in which it happens:

```lua
wait_until(function() return flight.situation == "orbiting" and flight.sunlight == 0 end)
wait(60)
if not career.flag("night-shift.said-hello") then
  wait(say("okafor", "It is dark where you are. We have left a lamp on.") or 0)
  career.note("said-hello", true)
end
```

- **From flight to flight.** In a career, a script that runs in every flight goes on where it was when the last one ended. Between flights it stands still.
- **`storage` or `career.note`?** Variables are the script's own, and gone when it is started again; only what is in [`storage`](#saving) stays. What the story must not forget, and what missions, conversations and
  events should know, belongs in `career.note`. The flag is called after the mod: `career.note("heard", true)` in the mod `knocking` sets `knocking.heard`.
  A note is called by letters, digits, `-` and `_`. The game keeps notes of its own that begin with `lost.`, `found.` and `seen.`, so a mod with one of these ids cannot write any.
- **The people of the game** may speak for you: `okafor`, `varga` and the others in `characters`. What scripts say waits until those of the game have finished,
  and never keeps them from saying anything. While there is an alarm, scripts are silent. Lines that belong together and must not be interrupted are
  a conversation in `dialogue/` that waits for a note.
- **Money, science and reputation** come from the missions and events of your mod, which can wait for such a flag. A script cannot hand them out.
- **More than one file.** `require "guidance"` reads `scripts/guidance.lua` of the same mod.

`examples/mods/knocking` is a complete mod: a story told in flight, a mission that waits for it, and a craft for it.

## The language

If you know Lua 5.4, you know this language. If you do not, the first half of
[Programming in Lua](https://www.lua.org/pil/) is a friendly start, and the [manual](https://www.lua.org/manual/5.4/) has the rest.

```lua
-- A small controller: how much to push, given how wrong we are.
local function controller(p, d)
  local last
  return function(wrong, dt)
    local change = last and (wrong - last) / dt or 0
    last = wrong
    return math.min(1, math.max(-1, p * wrong + d * change))
  end
end

local steer = controller(0.8, 0.2)
print(steer(0.5, 0.02))                   --> 0.4
print(steer(0.4, 0.02))                   --> -0.68

local stages = {"Booster", "Upper stage", "Kettle"}
for i, name in ipairs(stages) do
  print(("%d. %-12s|"):format(i, name))   --> 1. Booster     |
end                                       --> 2. Upper stage |
                                          --> 3. Kettle      |
```

## What there is

The whole language of Lua 5.4 except variables marked `<close>`: local variables and functions, functions inside functions, any number of
arguments and results, tables, metatables, `goto`, `<const>`, whole numbers and fractions as two kinds of number, bit operators,
and coroutines.

| | |
| --- | --- |
| Basics | `assert` `error` `getmetatable` `ipairs` `next` `pairs` `pcall` `print` `rawequal` `rawget` `rawlen` `rawset` `require` `select` `setmetatable` `tonumber` `tostring` `type` `xpcall` |
| `string` | `byte` `char` `find` `format` `gmatch` `gsub` `len` `lower` `match` `rep` `reverse` `sub` `upper` |
| `table` | `concat` `insert` `move` `pack` `remove` `sort` `unpack` |
| `math` | `abs` `acos` `asin` `atan` `ceil` `cos` `deg` `exp` `floor` `fmod` `log` `max` `min` `modf` `rad` `random` `randomseed` `sin` `sqrt` `tan` `tointeger` `type` `ult`, and `pi` `huge` `maxinteger` `mininteger` |
| `utf8` | `char` `charpattern` `codepoint` `codes` `len` `offset` |
| `coroutine` | `close` `create` `isyieldable` `resume` `running` `status` `wrap` `yield` |
| Metamethods | `__index` `__newindex` `__call` `__tostring` `__name` `__len` `__concat` `__eq` `__lt` `__le` `__pairs` `__metatable`, and all of arithmetic and the bit operators |

**There is no way out.** `io`, `os`, `package`, `debug`, `load`, `loadstring`, `loadfile`, `dofile`, `collectgarbage` and `string.dump` do not
exist. A script cannot open a file, reach the network, start a program, read the clock of the computer, or see another mod's variables.

`require "name"` loads another file of your own mod, once. Names are made of letters, digits, `_` and `-`, with `.` or `/` between them.
In a program of your own, write the name out: every file that is named in this way is read when you press Start. `require("part" .. n)` works in mods only.

## What is different from Lua

**The same everywhere.** A script gives the same result in every run and on every computer, whatever its processor, system or language.

- `pairs` goes through a table in the order in which the keys were added; the list part, `1` to `#t`, comes first. You may rely on it.
  A key that is removed and added again may return to its old place or go to the end.
- `math.random` gets its seed from the game. `math.randomseed(n)` works; without a number it does nothing.
- `tostring` of a table or function shows a running number and not an address.
- `math.sin` and its relatives are our own, right to within two units of the last digit.
- `nan` is written `nan`, never `-nan`.

**Left out or narrower.**

- `<close>` is refused. `__gc`, `__mode` and `__close` in a metatable do nothing.
- `string.pack`, `string.unpack` and `string.packsize` do not exist. `string.format` has no `%a`; `%q` writes fractions as decimals.
- `ipairs`, like everything in `table`, wants a table. `math.max` and `math.min` compare numbers only.
- Files cannot be compiled beforehand. Scripts are text.

**A little better.**

- `table.sort` leaves equal entries in their order. A comparison that contradicts itself gives some order and never an error. An entry
  that is nil is refused.
- Error messages are written for people; see [below](#when-something-goes-wrong). Do not compare their words in a script. The place in
  front, `ascent.lua:14: `, is as in Lua.

```lua
local parts = {}
parts.tank = 3 parts.engine = 1 parts.kettle = 2
for name, count in pairs(parts) do print(name, count) end
--> tank	3
--> engine	1
--> kettle	2
```

## How much a script may use

Everything is counted. The count depends on the script alone, never on the speed of the computer. No script can hold up the clock of the game.

| | Limit | What happens |
| --- | --- | --- |
| Work in one turn | 4,000 instructions for all scripts together | Nothing is lost: it goes on in the next tick, at the very next instruction |
| Work in one step of the game | 12,000 for all scripts together, in equal shares. Each turn counts as 100 besides, for reading the instruments | It goes on in the next step. A step is 0.02 seconds for you, however fast time runs |
| Memory | 2 MB for each script | The script is stopped. `pcall` does not catch this |
| Coroutines | 64 unfinished at a time | The same |
| One text | 64 KB | An error like any other |
| Functions inside each other | 2,000 deep | An error like any other |
| Values on the stack | 50,000, for instance from `table.unpack` | An error like any other |
| One search with a pattern | 1,000,000 steps | An error like any other |
| Source text | 256 K characters in all files, 128 KB in one | The script does not load |
| Programs on one craft | 8 at a time | The ninth does not start |
| Talk | 10 lines in a minute for each script, and 6 that wait, for all scripts together. A minute is one of yours, however fast time runs | `say` gives false, and the log of the script says so |
| Brackets, blocks and sums inside each other | 180 deep | The script does not load |
| Local variables and values in between | 250 in one function | The script does not load |

Work is counted in instructions. `x = a + b * 2` is two of them. Calling a function is one, and one more for the
function and for each value it is given; what `math.sin` does is eight. What takes longer counts as more: joining, searching and sorting are charged by the length of what they work on, tables by how much they grow,
an error by five hundred. An error that you do not catch costs a little more, for finding good words and the right line.

Memory is what your variables hold: an entry of a list takes 16 bytes, any other entry of a table 44, a text 72 and its length, an empty
table 120. Tables keep some room to grow. What you no longer use costs nothing in the long run, and you never have to clean up.

## Saving

A game can be saved while a script is in the middle of something, and loading goes on at exactly the same point: variables, tables,
functions, coroutines and all. There is nothing to do for this. The text of your own programs is in the save too, so a flight goes on the same after you have changed the file.
That goes for every file it names after `require`, whether it has asked for it yet or not.

**A save from somebody else** brings its programs along as well, and yours go along when you give a save away. A program that is not known on your computer
stands still, with everything it was doing kept, until you press Start on the Computer page. Known are programs of the game and of mods in use, files in your
folder with the very same text, and whatever you have started here before. For the last, the game keeps a list of fingerprints beside your saves, in
`known-programs`. Nothing in a save says on which computer it was made.

Two cases need your help. When a new version of your mod has a different script, the old one cannot go on in the middle. And a script that
stopped with an error, or that the player stopped, can only be started again. A script that runs in every flight then starts from its
beginning, and of all its variables only the global table `storage` still has what was in it. So keep there what has to survive:

```lua
storage.flights = (storage.flights or 0) + 1
storage.best = storage.best or {altitude = 0}
print(storage.flights, storage.best.altitude)   --> 1	0
```

`storage` is always there and begins empty. It may hold numbers, texts, `true`, `false` and tables of these. Functions and coroutines in it
are dropped when the script begins again, because they belong to the one before; metatables too. If it was the storage that made your script fail,
the player can also start it from nothing. A program that is started by hand always begins with an empty one.

## When something goes wrong

The script stops, the flight goes on, and one line on the screen says which and why. The rest is on the Computer page. It stays stopped after loading, until you start it again.

A message says where, what, and how the script got there:

```text
ascent.lua, line 5: 'ship.altitude' is nil, so it cannot be compared with a number
    5 | if ship.altitude > 1000 then print(stage) end
How it got there:
    ascent.lua, line 5, in check
    ascent.lua, line 8, in a function from line 8
    lib, line 3, in lib.each
    ascent.lua, line 8, in the main part
```

Names that nearly fit are suggested (`'math.flor' is nil, so it cannot be called. Did you mean 'math.floor'?`), and habits from other
languages are recognised (`Lua has no '+='; write 'x = x + ...'`).

`pcall`, `xpcall` and `error` work as in Lua:

```lua
local ok, why = pcall(function() local speed return speed + 1 end)
print(ok)                        --> false
print((why:gsub("^.-: ", "")))   --> 'speed' is nil, so it cannot be used with '+'
```

## Fast scripts

A guidance step of a hundred instructions takes well under a millionth of a second, so most scripts never need to think about this. If yours does:

- Keep what you use often in local variables, outside the function: `local sin = math.sin`.
- Make tables once and fill them again, and do not make a new one in every step.
- Collect texts in a table and join them with `table.concat` at the end. Joining in a loop copies everything each time.
- Write `1000.0` where the other number is a fraction anyway. It saves a conversion.

---

## For us: how the walls are built

The code is `src/Game.Scripting`, an interpreter of our own in ordinary C#. Why it is not WebAssembly is in
[the proposal](PROPOSAL-SAFE-MODS.md#decision-of-2026-12-23-an-interpreter-of-our-own).

**What a script can touch.** A value of a script is nil, true, false, a number, or an object of one of six small classes of ours: text, table,
function, function in C#, captured variable, coroutine. There is no kind of value for anything else of .NET, so there is nothing to find a way out through. The game
hands over named functions and tables that can only be read (`ScriptHost`), and that is all there is.

**What the engine can touch.** The project refers to no other project and no package, `unsafe` is off, and `ScriptWallTests` reads
the compiled assembly and compares every type of .NET it uses with a short list. Files, network, processes, threads, the clock and reflection are not on it.
So the worst a mistake in the interpreter can do is a wrong value or an exception, which ends that script, or bad counting. Bad counting is the one to
watch: it could make the game slow or large.

**It cannot fill the stack.** .NET cannot catch that, so it has to be impossible. Calls in a script, metamethods, `pcall`, the functions given to `sort`
and `gsub`, `tostring` and coroutines are entries in a list on the heap; `Execute` is a loop and never calls itself. What calls back into a script is itself
written in Lua (`Library.Source.cs`). Only the parser, the compiler and the pattern matcher are recursive. They stop at 180 and 200 levels, which takes
about 300 KB at worst, and at every level they ask .NET whether enough is left. A caller with less than some 450 KB free may get an `InsufficientExecutionStackException`; no thread of the game is
near that. The first run of a piece of code needs far more stack than later ones, so tests of this have to pass alone, in a process of their own.

**It cannot run for ever.** `Meter` counts every instruction, and everything longer than one is charged by its size, before it is done or in small portions. One operation may go
beyond the budget, but its size is bounded by the limits, and what it took too much is paid first in the next run. A run that
begins with more debt than budget does nothing at all. What happens after the script has stopped is charged too: the words for its mistake, and the look through its memory that found it too large. A script can cause
those at every event. No budget error can be caught, because `Unwind` does not
offer it to `pcall`. With `goesOn` the script stands still instead and the next run begins with the very next instruction.

**It cannot fill the memory.** The bytes of every object are added up before the object is made, and nothing is ever subtracted. When the sum has grown by enough
(a quarter of the limit, or what was there), the engine goes through everything the script can still reach and starts again from that sum. This follows exactly the references that
.NET follows, so garbage is forgotten, and nothing that is still held is. Between two looks the sum can reach twice the limit, never more. What the game makes for a script
in between is never refused; the script finds out at its next step. It does not ask .NET how much memory is in use: the answer
would be different every time. `EverythingIsCountedInFull` holds the count against what .NET really handed out, for every kind of thing a script can make.

**It cannot be made slow by collisions.** The hash of a text is the same everywhere, so somebody can look for texts that collide. After eight steps through a row of them every further step is
charged, and the order of `pairs` does not depend on the hash.

**Saves are not trusted.** `Save` writes objects, never instructions: the program is compiled from the mod's text again and compared by a fingerprint. `Restore` checks every number
against what is there, counts what it makes like the script's own memory, and throws `ScriptSaveException` for whatever does not fit.
A save longer than four times the memory limit is not even begun. What fits and still makes no sense
ends the script with an error later.

**The short way.** `RunSimple` does sums, jumps and fields that are there; it leaves everything else to `Execute`. A test runs programs with and without it and compares
results, counts and saves byte for byte.

**What it takes of a frame.** A step of the game has 20 ms. The numbers in *How much a script may use* and *Time* were chosen by measuring steps on a desktop computer of 2021 (Core i7-11700K), without scripts 0.01 to 0.03 ms:

| | At 1x | At 10x under power | At 100x and above |
| --- | --- | --- | --- |
| A script that only waits or steers | 0.01 ms | 0.05 to 0.2 ms | 0.05 to 0.1 ms |
| Eight that never rest | 0.05 ms | 0.1 ms | 0.15 ms |
| The same with a craft of 180 parts and sixty stages | 0.4 ms | 0.45 ms | 0.15 ms |
| Eight that do nothing but the slowest thing there is, powers of odd numbers | 0.25 ms | 0.7 ms | 0.7 ms |

So the worst is a twenty-fifth of a step, and a computer four times as slow still has more than four fifths for the world. These are typical steps. About one in a hundred takes one to three milliseconds, when the memory of full scripts is counted.
The share is counted and never timed, because a flight has to come out the same on every computer. Ten turns for each step is what lets a script fly at 10x exactly as at 1x. What the stages can do is
remembered until something about them changes, and while flying it is worked out once in a step; before that, one patient script took 5 ms of a step with the tallest rockets.

**Where it is connected.** `GameInterface` has every reading and command, and the tables on this page are written from it. `FlightComputer` gives the turns and decides who has the controls. `FlightSession` cuts a coast
short where a wait ends. A script writes to the same `Controls` as the pilot and calls the same methods as the keys; it never sees a position, an orbit or a mode.

**For whoever connects more of it to the game**

- One `ScriptMachine` for each mod. `Load` compiles a text; a `ScriptTask` runs a function of it. Several tasks of one machine share its variables: one for the main part, one for each kind of event.
- Register functions with `ScriptHost.Function(name, cost, body, parameters)`. Arguments are checked before the body runs, numbers are never nan or infinite, and a wrong one gives a message that names the parameter. Give a cost that fits the work.
- A `WaitingFunction` may call `Wait(note)`. The task stands still until `Answer`; the note, such as the tick at which to go on, is in the save.
- An exception in a body of ours is our mistake: it comes out of `Run`, and the script is stopped. To refuse something, throw `call.Fail("...")`.
- A machine belongs to one thread at a time. Several machines may run on several threads with one `ScriptHost`, if the bodies of its functions can bear that.
- Never give a value of one machine to another. Both would count it, each with the other's marks, and one of them may leave it out.
- An error costs at least 500 of the budget, so give an event some thousands even if it does little. A task that fails with `ScriptErrorKind.Memory` will most likely fail at every event from then on: after a few times, switch the mod off and say so.
- `print` may come 20,000 times in a million instructions, and `require` asks `findModule` again every time the module was not there. Keep only the last lines of the first, and answer the second from a list rather than from the disk.
- Restoring can take a tenth of a second, and a save of a full script has some ten megabytes. Neither counts against a budget, and neither does `Load`.

**How it was checked.** Seven programs in `tests/Game.Tests/Scripts` print the same as Lua 5.4.8 does. During development 18,000 random programs and some 100,000 random expressions were compared with
Lua 5.4.8; what differed was one of the differences above, the sign of a nan, or Lua giving up earlier because `pcall` and coroutines inside each other fill its stack at 200. That comparison is
not part of the tests, because it needs Lua. `ScriptTricks` holds about 150 hostile scripts and source texts. `ScriptFuzzTests` damages source texts, compiled instructions and saves;
`SCRIPT_FUZZ=50` makes it fifty times as thorough.

On 23 December 2026 the engine was attacked on purpose. `ScriptAttackTests` holds what was found, all of it repaired: no way out and no crash, but about twenty kinds of work that were
charged too little, the worst 165,000 ns for one unit, memory that was not counted, and made-up saves that caused exceptions in the game. Beside them
about 240,000 random programs were run whole, in pieces and through saves, 1.3 million damaged source texts and almost four million made-up saves were loaded, and 56,000 random patterns, formats and numbers were compared with Lua 5.3.

**Speed**, on one core of a Core i7-11700K: 100 to 500 million instructions a second, sums and loops at the upper end, function calls and new tables at the lower. An empty call from the game
takes about 45 ns and makes no garbage; neither does a script that only calculates. Five scripts of 3,200 instructions each, 50 times a simulated second at 10x warp, take 0.45 ms of a frame
at 60 frames a second; with 140 instructions each it is 0.03 ms.

**What is still weak.** The first second of a script is slower, until .NET has compiled the interpreter thoroughly. The list used while going through the memory is not counted itself; it is bounded by the number of
objects. A budget says how much work a call may do, not how many milliseconds: one unit takes between one and some
fifty nanoseconds, six in the middle of 194 kinds of work that were measured. The slowest known are powers with unlucky numbers and writing out numbers of three hundred digits. So a million units are up to a twentieth of a second, and more on a slower or
busy computer. Uncounted, but small: 0.04 ms for each event of a task that once returned 49,000 values.
