# Modding

Everything in the game that is not a rule of physics is data in `content/`. The base game is
itself a content pack called `core`, so a mod can do anything `core` does, in the same way.
Mods are JSON, assets, and [scripts](SCRIPTING.md) in Lua, which can do what their mod has asked the player for and nothing else.

- [Quick start](#quick-start)
- [How packs work](#how-packs-work)
- [Tutorial: Homing Pigeons](#tutorial-homing-pigeons)
- [Building things: parts, crafts](#building-things)
- [The career: missions, dialogue, tech, science, crew and money](#the-career)
- [Worlds: systems, looks, ground, events](#worlds)
- [Scripts](#scripts)
- [Sound, music, hints and credits](#sound-music-hints-and-credits)
- [Word lists](#word-lists)

## Quick start

```sh
mkdir -p ~/.local/share/SpaceProgram/mods
cp -r examples/mods/tea-trolley ~/.local/share/SpaceProgram/mods/
```

Start the game and open **Mods**. The Tea Trolley is there, and off, as every new mod is. Switch it on and
start the game again. In a career, research Catering and there is an urn in the hangar.

Three complete mods to copy from:

| | Shows |
| --- | --- |
| `examples/mods/tea-trolley` | Two parts, a tech node, an experiment, a character with a voice, a mission, a contract, dialogue, a stock craft, credits, additions to lists of the core texts |
| `examples/mods/second-moon` | A world event that adds a moon, its look and regions, two missions, a merge patch on the core rules, an addition to the epilogue |
| `examples/mods/knocking` | A script: a story told in flight, that waits for the dark and listens to the lamps; a mission that waits for the script, and a craft for it |

## How packs work

### Where they live

Mods go in `$XDG_DATA_HOME/SpaceProgram/mods`, which is `~/.local/share/SpaceProgram/mods` unless
you have changed it. Each folder there with a `pack.json` is one mod, and so is each `.zip` (see
[Sharing a mod](#sharing-a-mod)). While working on a mod, keep
it wherever you like and start the game with `--mods <dir>`, where `<dir>` is the folder that
*contains* your mod's folder. The option may be given more than once. Mods named this way are on without
being asked about.

```
my-mod/
  pack.json
  parts/anything.json        category folder; file names and subfolders are yours to choose
  missions/first.json
  scripts/story.json         what the player reads about a script
  scripts/story.lua          the script
  assets/sounds/ui.click.wav files other than JSON
```

A JSON file holds one object with an `id`, or a list of them. Comments and trailing commas are
allowed. Property names are camelCase. Ids are case-sensitive and unique within a category, so give
yours a prefix if the word is a common one. They are made of letters, digits, `.`, `-` and `_`, and at
most 100 of those. Everything is SI: metres, seconds, kilograms, newtons,
joules, watts, kelvin, radians. The exceptions are latitudes, longitudes and inclinations, which are
in degrees, and anything with `days` in its name, which counts Terra days of six hours.

### pack.json

```json
{
  "id": "my-mod",
  "name": "My Mod",
  "version": "1.0.0",
  "author": "You",
  "description": "Shown on the Mods screen.",
  "dependencies": ["core"],
  "loadAfter": ["tea-trolley"]
}
```

`id`, `name` and `version` are required. `core` is the base game's id and nobody else's, and of two mods with
the same id only the first folder or file in the alphabet is used. `dependencies` must be installed and switched on,
or this mod is not loaded.
`loadAfter` only matters if that mod happens to be there. `format` is 1 and may be left out.

If you need a mod from a certain version on, say so in `dependencies`. Give its name as well: the player reads that when
the mod is not there, and only you know it then.

```json
"dependencies": [ "tea-trolley", { "id": "better-capsules", "from": "2.4", "name": "Better Capsules" } ]
```

`from` is the oldest version that will do, and there is no way to ask for a newest one. Versions are compared number by number,
so 1.10 is newer than 1.9, and 2.0 is the same as 2. What follows the numbers does not count: "2.0-beta" is 2.0. To ask for a certain version
of the game, use the id `core`. The Mods screen shows what is missing, and offers to switch on what is there.

### Load order and overriding

`core` loads first, then mods in dependency order, then alphabetically by id. Later packs win:

| You write | What happens |
| --- | --- |
| an `id` that is new | It is added |
| an `id` that exists | Yours replaces it completely |
| `"$patch": true` | Only the properties you give change. Objects merge at every level, `null` deletes a property |
| `"$remove": true` | The entry is gone |

Prefer `$patch` to replacing: two mods can patch different properties of one entry and both work.

```json
// parts/cheaper-capsule.json
{ "id": "command-S", "$patch": true, "cost": 1900, "wheel": { "watts": 250 } }
```

A list written in a patch replaces the whole list, and with it whatever other mods put there. To work
on a list and leave the rest of it alone, give an object of edits in its place. Any number of mods can
do this to the same list.

| Edit | What it does |
| --- | --- |
| `"$append": [ ... ]` | Adds to the end. If there was no list, there is now |
| `"$prepend": [ ... ]` | Adds to the front, for lists where the first match wins |
| `"$items": { "key": { ... } }` | Patches single items. The key is an item's `id`, or its `name`, or its `label` |
| `"$remove": [ "key" ]` | Takes items out, by the same key, or by value in a list of words |

```json
// systems/sol.json: a planet beyond the last one, and a second moon for Terra
{ "id": "sol", "$patch": true, "root": { "children": {
  "$append": [ { "name": "Crouton", "mu": 1e9, "radius": 40000,
    "orbit": { "a": 1.9e11, "e": 0.01, "i": 0.1, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 2, "epoch": 0 } } ],
  "$items": { "Terra": { "children": { "$append": [ { "name": "Sock", "mu": 4e7, "radius": 11000,
    "orbit": { "a": 4.5e6, "e": 0, "i": 0.2, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 1, "epoch": 0 } } ] } } }
} } }
```

They are done in the order removals, items, front, end. Naming an item that is not there is an error,
so a mod finds out when the thing it was changing has gone.

Files in `assets` replace each other by path: `assets/sounds/ui.click.wav` in your mod is used
instead of the core sound with that id.

Some things the game cannot start without: `systems/sol`, `campaign/meridian`, `missions/first-hop` and the
parts `command-S`, `tank-S`, `gear-S`, `starter-S`, `decoupler-S`, `adapter-S-M`, `tank-M` and `heavy-M`. You
may patch or replace them, but not remove them, and a change that leaves one of them unusable is undone.

When two mods in use change the same entry, or bring the same asset, the Mods screen says so under both of them, with the
names of the things and which mod wins. A player sees the same about a mod before switching it on. That is information and not an
error: with `$patch` they often get along.

### Switching mods on and off

The Mods screen has a switch for each mod, and says what is in it. That is worked out from the files, not from what
the mod says about itself. What you switch takes effect the next time the game starts, because everything is loaded
once, at the beginning. **Restart now** on the same screen does that at once, with the options the game was started with. It is there
whenever the next start would be different, so also after you changed a file of a mod you are working on. If a save asked for a mod
and you came from there, the game goes back to that save by itself.

- **A new mod is off** until the player switches it on. The main menu mentions it once.
- **A mod that has changed** since it was switched on is off again. The screen says "Changed since you switched it on" and has
  one button to accept it as it is now. That is what a player sees after putting a newer version in the place of the old one.
- **A mod you are writing** changes all the time. Switch on "I am working on this one" beside it, and the game stops
  asking. The mark belongs to that folder: a copy somewhere else is asked about as usual, and a `.zip` has no such mark.

`--no-mods` leaves every mod out for one run.
When the game was started with mods and never got as far as the main menu, the next start leaves them out by
itself, says so, and offers the switches. The start after that tries them again.

### Sharing a mod

Pack the mod's folder as an ordinary `.zip`. The player puts that file into the mods folder as it is. It does not matter whether
`pack.json` is at the top of the archive or inside one folder. One archive holds one mod.

```sh
cd examples/mods && zip -r tea-trolley.zip tea-trolley
SpaceProgram --check-content tea-trolley.zip
```

The game reads the files straight out of the archive and never unpacks it to disk. It refuses an archive as a whole when a
name in it leads somewhere else (`..`, a path from the root, a drive letter, control characters), when two files have the same name (large
and small letters count as the same), when it is locked with a password or cut into parts, or when it is damaged. Links in it are ignored. The Mods screen
names the file and says why.

`--check-content` also prints the mod's **fingerprint**: a SHA-256 over the names and contents of its files. It is the same for
the folder and for the `.zip`, on every computer, whatever the folder is called and whenever it was copied. This is what
the game compares to see that a mod has changed. Put it beside your download if you like, so that people can tell that they have
the mod you made.

### Mods and saves

Flights, craft and careers remember which mods they were made with: id, version and fingerprint. When one of them is
missing, off or different, the game says which and asks whether to go on or to go back.

- **Going on without a mod** works as long as nothing essential is from it. A flight in a solar system that your mod adds
  cannot go on without it, and the player is told so. Craft that are flying keep the parts they were built with.
- **What belongs to a missing mod is kept.** Its missions and contracts are put aside and come back with it. The time in between does not
  count against their deadlines, except where a mission hangs on a date of the world. Parts stay in the drawing of a craft.
- **A mod may change a career for good.** Before one does so for the first time, the game keeps a copy of the career. It is
  among the earlier saves, as "Before The Tea Trolley", and is never cleared away.
- A mod with nothing but sounds, music, hints, credits, ready-made craft or the looks of planets changes nothing that is saved. Nobody is asked
  about it and no copy is made.

If you rename an id between two versions, saves that use the old one treat it as missing. So keep ids.

### When something is wrong

A mistake in a mod does not stop the game. The broken file or entry is skipped, everything else loads,
and the problem is listed on the Mods screen and printed to the terminal:

```
[my-mod] /home/you/.local/share/SpaceProgram/mods/my-mod/missions/first.json:
  up-and-over: objectives[0]: unknown property "mn" (did you mean "min"?).
```

Unknown properties are errors on purpose, so a typo is never silently ignored. When your entry
replaces or patches one that was there before and the result is refused, the version before yours stays
in use, and the message says whose that is.

Once everything is loaded, the game starts the flight behind the menu, a launch from the pad and the
first months of a career without showing them. If that fails, it takes back the change that causes it,
or leaves out the mod that does. Sounds and recordings are made after the menu appears, so their
problems reach the Mods screen a moment later.

If a mod makes the game fail later on, in the middle of a flight, the player is taken to a page with ways on, and a report
is written to `~/.local/share/SpaceProgram/crash-reports`. It names the mods in use and their versions, so ask for it when
somebody tells you that your mod broke their game.

An event whose encounter cannot be calculated is given up during the flight, and the clock goes on.

Fonts are the one thing a mod cannot bring: the library that reads them trusts whatever is in the file.

What the game reports at the start is whatever it had to leave out. To also find what is merely
pointless (a line for a flag nobody sets, a tech node that unlocks no part, a picture nothing uses), run
the full check. It loads every mod in the folder you name (or one mod, as a folder or a `.zip`, or your own mods folder if you
name none), makes every sound, prints what it finds file by file, and exits with 1 if there was anything:

```sh
SpaceProgram --check-content examples/mods
```

### Limits

Links are not followed, and only ordinary files are read. Every number has a largest value, far above
what the base game uses, and the message names it when you pass it. These are the ones worth knowing
before you start:

| What | At most |
| --- | --- |
| One mod | 5,000 files and folders, 8 folders deep, 4,000 entries |
| A `.zip` | 288 MiB; a file larger than 1 MiB may be packed 200 times smaller, and no more |
| JSON | 1 MiB a file, 16 MiB a mod, 50,000 values in one entry |
| Assets | 32 MiB a file, 256 MiB a mod |
| A script | 128 KB a file, and [more](SCRIPTING.md#how-much-a-script-may-use) |
| Lists and texts | 10,000 items, 20,000 characters |
| A part | 200 m in any direction, 10,000 t dry, 100,000 t of fuel |
| A craft | 500 parts, 200 stages |
| A system | 500 bodies, 100 launch sites |
| An event set | 256 events |
| A family of strays | 100,000 bodies, 20 belts, 50 kinds |
| A sound | 30 seconds, 8 variants, 16 layers; a layer has 1,000 repeats, 64 partials and 16 filters |
| A recording | 10 minutes, 8,000 to 192,000 samples a second |
| All sounds of a mod | 256 MiB once made |
| A piece of music | 512 bars of chords, 32 parts, 1,000 phrases |

## Tutorial: Homing Pigeons

One instrument, one experiment, one mission, one opinion. Make a folder `pigeons` in your mods
folder with this `pack.json`:

```json
{ "id": "pigeons", "name": "Homing Pigeons", "version": "1.0.0", "author": "You" }
```

**1. A part.** Every part has a `kind`, the diameters of its two ends and a dry mass. What it can do
comes from its capability blocks. `science` makes it an instrument and names the experiment it runs.

```json
// parts/loft.json
{
  "id": "pigeon-loft", "name": "Pigeon Loft", "manufacturer": "Halden Instruments", "cost": 220,
  "description": "Two birds, one box, a small door. The birds know the way home. The box does not.",
  "kind": "Science", "top": "XS", "bottom": "XS", "dryMassKg": 12,
  "lengthMeters": 0.35, "depthMeters": 0.2, "science": { "experiment": "pigeons" }
}
```

Start the game now and the loft is on the Science shelf. A part that no tech node unlocks is
available from the first day.

**2. An experiment.** `results` is tried from top to bottom and the first entry that fits the place
is used, so put the particular ones first and end with one that fits anywhere.

```json
// science/pigeons.json
{
  "id": "pigeons", "name": "Homing Trial", "baseValue": 5, "transmit": 0.2, "perBiome": false,
  "description": "Open the door. Time how long it takes them to come back.",
  "results": [
    { "body": "Terra", "situation": "lowAir", "text": ["Eleven minutes. One of them stopped for lunch."] },
    { "body": "Terra", "situation": "highAir", "text": ["They looked at the open door, and then at us."] },
    { "text": ["The birds have declined to leave."] }
  ]
}
```

**3. Something to do with it.** `sequence` makes the order matter: reach the height, then run the
experiment, then land.

```json
// missions/pigeons.json
{
  "id": "homing-trial", "title": "Homing Trial", "kind": "Program", "act": 1, "order": 25, "giver": "halloran",
  "requires": { "missions": ["first-hop"] },
  "summary": "Take two pigeons for a ride.",
  "briefing": [ "They always find their way home. I'd like to know from how high." ],
  "debrief": [ "Both back before you were. I've put them in the paper as co-authors." ],
  "reward": { "funds": 1800, "science": 3, "reputation": 1 },
  "objectives": [
    { "type": "sequence", "of": [
      { "type": "altitude", "min": 3000, "body": "Terra" },
      { "type": "science", "experiment": "pigeons", "body": "Terra" },
      { "type": "return" }
    ] }
  ],
  "estimate": { "deltaV": 900, "hint": "Keep it slow. They are not strapped in." }
}
```

You do not have to write the checklist. The game words it from the objectives; add `"text"` to an
objective to say it your way.

**4. Somebody's opinion.** Dialogue waits for something to happen (`on`), checks whether it applies
(`when`), and then says one of the lines in `say`.

```json
// dialogue/pigeons.json
[
  { "id": "pigeons-released", "on": "science", "when": { "subject": "pigeons" }, "speaker": "varga", "priority": 2, "cooldown": 300,
    "say": [ "Who is paying for the seed?", "Good! Now it is quieter in there." ] }
]
```

**5. Try it.** Start the game with your mods folder, begin a career, fly First Hop, accept Homing
Trial. If something does not appear, look at the Mods screen first and run the content check second.

## Building things

### `parts`

Required: `id`, `name`, `kind`, `top` and `bottom` (`XS` 0.625 m, `S` 1.25 m, `M` 2.5 m, `L` 3.75 m,
`XL` 5 m across), `dryMassKg`. Only an `Adapter` may have two different ends.

| `kind` | Also needs |
| --- | --- |
| `Command` | nothing; `command` for crew or idle power |
| `Tank` | `fuelKg` |
| `Engine` | `role` (`Starter`, `Vacuum`, `HeavyLift`), `thrustNewtons`, `exhaustVelocity` |
| `SolidBooster` | `fuelKg`, `thrustNewtons`, `exhaustVelocity` |
| `Parachute`, `Fins`, `Fairing`, `LandingLeg`, `DockingPort` | `parachute`, `fin`, `fairing`, `leg`, `docking` |
| `Decoupler`, `RadialDecoupler`, `Adapter`, `LandingGear`, `NoseCone`, `HeatShield`, `Rcs`, `ReactionWheel`, `Battery`, `SolarPanel`, `Light`, `Antenna`, `Science`, `Structural` | nothing; the matching block is what makes it work |

What a decoupler lets go is debris, unless it can be flown by itself: with something in it that gives
control, it goes on as a craft of its own, with the history of the whole, and stays in the career.

`kind` decides what the part looks like and where it goes. The blocks below decide what it does, and
apart from `command` and `docking`, any part may have any of them.

| Property | Meaning |
| --- | --- |
| `description`, `manufacturer`, `cost` | Catalogue card. Without a `cost` the career prices the part by mass |
| `category` | Shelf, if not the usual one: `Command Tanks Engines Staging Aerodynamics Control Power Recovery Science Structure` |
| `mount` | `Stack`, `Side` or `Either`, if not usual for the kind |
| `lengthMeters`, `depthMeters`, `foldedDepthMeters` | Size along the stack; how far a side part sticks out, open and folded |
| `topDrag`, `bottomDrag`, `maxTemperatureK`, `impactSpeed` | Drag coefficients of the bare ends; limits before it burns or breaks |
| `seaLevelThrustFactor`, `seaLevelExhaustFactor` | Engines: share of the vacuum figure left at sea level, above 0 and up to 1 |
| `monopropellantKg`, `chargeJoules`, `generatorWatts` | Thruster fuel, battery, constant power |
| `command` | `crew`, `idleWatts`. No crew means a probe core, dead without charge |
| `wheel` | `torqueNewtonMeters`, `watts` |
| `rcs` | `thrustNewtons`, `exhaustVelocity` |
| `parachute` | `dragArea`, `reefedArea`, `fullAltitude`, `minPressure` (atm), `maxReefedPressure`, `maxFullPressure` (Pa) |
| `ablator` | `massKg`, `joulesPerKg`, `temperatureK` |
| `fin` | `areaSquareMeters`, `spanMeters`, `controlRadians`, `liftSlope` |
| `solar` | `watts` at Terra, `tracking`, `deployable`, `maxDynamicPressure` |
| `light`, `antenna` | `rangeMeters`, `watts`; a light also `color`. An antenna that does not reach home still works through another craft of ours within its range that does, so a small probe can talk by way of its mother ship |
| `science` | `experiment`, `watts`, `singleUse` |
| `leg` | `reachMeters`, `dropMeters` |
| `docking` | `reachMeters`, how near the faces must come; `captureSpeed` in m/s, 0.6 if you leave it out. Ports hold on to ports of the same size. In a stack the free end is the door, on a side it faces outwards |
| `fairing` | `lengthMeters`, `shellMassKg`, `radiusMeters` |

```json
// parts/examples.json
[
  { "id": "guide-tank-S", "name": "Guide Tank", "kind": "Tank", "top": "S", "bottom": "S", "dryMassKg": 120, "fuelKg": 1100, "cost": 380 },
  { "id": "guide-engine-S", "name": "Guide Engine", "kind": "Engine", "role": "Vacuum", "top": "S", "bottom": "S", "dryMassKg": 150,
    "thrustNewtons": 21000, "exhaustVelocity": 3350, "seaLevelThrustFactor": 0.35, "seaLevelExhaustFactor": 0.35, "cost": 900 }
]
```

The core tech tree unlocks parts by kind, role and size, so an ordinary part finds its own place in
it. An S vacuum engine turns up with the other S vacuum engines.

### `crafts`

Stock vehicles, in the format the hangar saves (`$XDG_DATA_HOME/SpaceProgram/crafts`), so the easy
way to make one is to build it and copy the file.

```json
// crafts/guide-hopper.json
{
  "id": "guide-hopper", "name": "Guide Hopper", "author": "You", "description": "Up, and with luck, down.",
  "parts": [
    { "id": "pod", "part": "command-XS" },
    { "id": "chute", "part": "chute-XS", "parent": "pod", "at": "Top" },
    { "id": "motor", "part": "solid-XS", "parent": "pod" },
    { "id": "fins", "part": "fin-XS", "parent": "motor", "at": "Side", "angle": 45, "height": 0.25, "symmetry": 4 }
  ]
}
```

`id` names the node inside the craft and `part` the catalogue entry. The one node without a `parent`
is the root. `at` is `Bottom` (default), `Top` or `Side`. Side parts take an `angle` in degrees, a
`height` above the parent's bottom in metres, and a `symmetry` count that copies the node and
everything on it. `stages` is an optional list of lists of node ids, first press first; leave it out
for automatic staging.

## The career

Five words turn up everywhere, so they come first.

- **Condition**: "when does this apply". An object; everything in it must hold. See [Conditions](#conditions).
- **Action**: "what does the story do now". See [Actions](#actions).
- **Reward**: `{ "funds": 0, "science": 0, "reputation": 0 }`, each optional.
- **Flag**: a named fact. Missions set them and conditions read them. An unset flag equals `false`.
- **Selector**: picks parts by what their JSON says. `{ "is": { "kind": "Tank", "size": ["M", "L"] }, "not": { "id": "tank-M" } }`.
  Any property of a part can be used. `size` is the wider of its two ends, and a list means any of these.

### `missions`

| Property | Meaning |
| --- | --- |
| `title`, `giver`, `briefing` | Required. `giver` is a character id, `briefing` a list of paragraphs |
| `summary`, `debrief` | One line for the list; paragraphs shown at the end |
| `kind` | `Story`, `Program` (default) or `Contract` |
| `act`, `order` | Offered from this act on; position in the list |
| `requires` | Condition for the offer |
| `objectives` | What to do. All of them, in any order |
| `bonus` | List of `{ "objective": ..., "reward": ..., "actions": [ ... ] }`. The actions are run when the mission is paid, if the bonus was met |
| `fail` | Objectives that end the attempt if they ever come true |
| `cost` | Crowns the client, or the plan, wants up front. It cannot be accepted without them |
| `advance`, `reward`, `penalty` | Paid on accepting, on completing; taken on failing |
| `onAccept`, `onComplete`, `onFail` | Lists of actions |
| `choices` | Instead of objectives: a decision, with no flying |
| `estimate` | `{ "deltaV", "crew", "hint" }`, shown before building |
| `deadlineDays` | From acceptance. Failing a deadline fails the mission |
| `clock`, `opensDays` | `clock` is an event set; then `deadlineDays` counts from the day that set began, and with `opensDays` the mission is not offered before that day |
| `completeWhen` | A condition instead of objectives: the mission completes when the world makes it true, flown or not |
| `variants` | Other words or other terms because of something decided earlier, see below |
| `acrossFlights` | Progress adds up over several flights. Otherwise each craft starts afresh |
| `place` | It belongs to this other system, by the id in `systems/`; see [Leaving for another star](#campaign) |
| `autoAccept`, `hidden`, `repeatable` | Starts itself; only offered after `unlockMission`; may be done again |

A mission about a body is only offered while that body exists. Core missions about Luna are
withdrawn if something happens to Luna.

A failed attempt at a story or program mission costs nothing but the rocket, and the mission stays
accepted. A contract that fails, or any mission that misses its deadline, takes its `penalty` and runs
`onFail`. Contracts are then gone. Anything else is offered again, unless `onFail` cancels it.

**Decisions.** Each choice needs an `id`, a `label`, a `text`, its `actions` and a `result` shown
afterwards. With `when`, a choice can be locked, and `locked` says why.

A choice may also name a `speaker`, for decisions where each answer is somebody's idea.

```json
// missions/guide-choice.json
{
  "id": "guide-name-the-goat", "title": "Name the Goat", "act": 1, "giver": "okafor", "requires": { "missions": ["first-hop"] },
  "briefing": [ "There is a goat on the crawlerway. It has been there since Tuesday, and people have started to ask me what it is called." ],
  "choices": [
    { "id": "goat-desmond", "label": "Desmond", "text": "After the farmer.", "actions": [ { "type": "setFlag", "name": "guide-goat", "value": "Desmond" } ],
      "result": "The farmer has been told. He is quiet, and then he asks you to say it again." },
    { "id": "goat-no", "label": "It is a goat", "text": "It does not need a name.", "actions": [ { "type": "addReputation", "amount": -1 } ],
      "result": "Someone has painted 'It' on the trough." }
  ]
}
```

**What comes of a decision.** A decision is worth having if somebody who took the other side of it can
tell, later. `variants` does that for a mission: a list of `{ "when": condition, ... }`, of which the
first whose condition holds applies, for as long as it does. It may replace `summary`, `briefing`,
`debrief`, `advance`, `reward`, `estimate`, `cost`, `opensDays` and `deadlineDays`, and `also` adds
paragraphs to the end of the briefing. Whatever it leaves out stays as it was. The objectives are the
same for everybody.

An answer can be paid for in crowns or in science. Give the choice a `when` that asks for the sum and
an action that takes it. Science spent like this is taken exactly, whatever policy is in force.
A decision without a date can stay on the board until the player can afford it, so nobody is locked
out by having had a bad month.

```json
// missions/guide-ladder.json
[
  {
    "id": "guide-ladder", "title": "One Ladder", "act": 2, "giver": "varga", "requires": { "missions": ["weather-station"] },
    "briefing": [ "There is one long ladder and two people who want it. The painters would finish the hangar. Halloran would reach the top shelf, where the old plates are." ],
    "choices": [
      { "id": "guide-painters", "label": "The painters", "text": "3,000 crowns, and it is done by the spring.", "when": { "min": { "funds": 3000 } }, "locked": "They want 3,000 crowns.",
        "actions": [ { "type": "addFunds", "amount": -3000 }, { "type": "setFlag", "name": "guide-ladder", "value": "painters" } ], "result": "They have begun with the ceiling." },
      { "id": "guide-shelf", "label": "The shelf", "text": "30 science, by the time somebody has sorted it.", "when": { "min": { "science": 30 } }, "locked": "It would take 30 science to sort.",
        "actions": [ { "type": "addScience", "amount": -30 }, { "type": "setFlag", "name": "guide-ladder", "value": "shelf" } ], "result": "It is all dust up there. She says that it is very good dust." }
    ]
  },
  {
    "id": "guide-old-field", "title": "The Same Stars Again", "act": 2, "giver": "halloran", "requires": { "missions": ["guide-ladder"] },
    "briefing": [ "Somebody photographed one patch of sky a hundred years ago, and I'd like it done again. I don't have the old plate. I know it exists." ],
    "reward": { "funds": 6000, "science": 10 },
    "variants": [
      { "when": { "flags": { "guide-ladder": "shelf" } }, "reward": { "funds": 6000, "science": 40 },
        "briefing": [ "I've got the old plate! It was behind a teapot. If you photograph the same patch again, I can lay one on the other and see what's moved." ] }
    ],
    "objectives": [ { "type": "science", "experiment": "long-exposure", "body": "Terra", "situation": "highSpace" } ],
    "bonus": [ { "objective": { "type": "limit", "cost": 9000 }, "reward": { "funds": 1000 }, "actions": [ { "type": "setFlag", "name": "guide-thrifty" } ] } ]
  }
]
```

**Missions with a date.** An action `startEventsNow` starts an event set at the office, and that day
becomes day 0 for every mission whose `clock` names the set. What the set does then happens whether
or not anybody is flying. `markDate` puts a day on the office calendar and gives conditions and texts
something to count towards. Failing is a branch like any other: give `onFail` something to do.

```json
// missions/guide-comet.json
[
  {
    "id": "guide-comet-comes", "title": "Something with a Tail", "act": 2, "giver": "halloran", "requires": { "missions": ["weather-station"] },
    "briefing": [ "There's a comet. It isn't dangerous, it's just very good looking, and it's only here for a month." ],
    "choices": [ { "id": "guide-comet-yes", "label": "Follow it", "speaker": "halloran", "text": "Put it on the calendar.", "result": "She has drawn a tail on the calendar.", "actions": [
      { "type": "startEventsNow", "id": "guide-pebble" }, { "type": "markDate", "id": "guide-comet", "name": "The comet leaves", "amount": 36 } ] } ]
  },
  {
    "id": "guide-comet-plate", "title": "Hold Still", "act": 2, "giver": "halloran", "requires": { "missions": ["guide-comet-comes"] },
    "clock": "guide-pebble", "opensDays": 6, "deadlineDays": 36, "cost": 2000,
    "briefing": [ "It leaves in {until.guide-comet} days. One long exposure from orbit, please, before it's gone for four hundred years." ],
    "objectives": [ { "type": "science", "experiment": "long-exposure", "body": "Terra", "situation": "highSpace" } ],
    "onFail": [ { "type": "addScience", "amount": 2, "when": { "missions": ["the-long-look"] } } ]
  }
]
```

**Contracts from templates.** A mission with a `vary` block is never offered itself. The contract
office deals copies from it, with different values each time, from the career's own seed. A variable
is a range with `min`, `max` and `step`, or a list of options. `funds`, `science` and `reputation`
beside a range are extra pay per step, and in an option extra pay for that option; an option may have
a `when`. Use a value anywhere as `{name}`, `{name.property}`, or for display `{name:distance}`,
`{name:duration}`, `{name:mass}`, `{name:speed}`. `offerDays` is how long an offer stands and
`weight` how often the template is drawn.

```json
// missions/guide-contract.json
{
  "id": "guide-banner", "title": "A Banner over {town.name}", "kind": "Contract", "act": 1, "giver": "quayle",
  "requires": { "missions": ["first-hop"] }, "offerDays": 30, "deadlineDays": 40,
  "vary": {
    "height": { "min": 2000, "max": 6000, "step": 1000, "funds": 200 },
    "town": [ { "name": "Cold Ashby", "reach": 20000 }, { "name": "Port Sorrow", "reach": 35000, "funds": 500 } ]
  },
  "briefing": [ "I want it at {height:distance}, over {town.name}, where people have money. Smile at the camera on the way past." ],
  "reward": { "funds": 2500 }, "penalty": { "funds": 500 },
  "objectives": [ { "type": "together", "of": [
    { "type": "altitude", "min": "{height}", "body": "Terra" }, { "type": "measure", "field": "downrange", "min": "{town.reach}" } ] } ]
}
```

#### Objectives

Any objective may have a `text` of its own and most take a `body`. Ranges are `min` and `max`; give
one or both.

| `type` | Properties | Done when |
| --- | --- | --- |
| `altitude` | `min`/`max`, `above`: `datum` or `terrain`, `body` | The craft is in the range |
| `speed` | `min`/`max`, `frame`: `surface`, `orbit`, `vertical`, `horizontal`, `body` | Same |
| `mach` | `min`/`max`, `body` | Same |
| `measure` | `field`, `min`/`max`, `body`, `limit` | Any [flight number](#flight-numbers) is in the range. With `"limit": true` it must stay in it to the end |
| `orbit` | `body`; ranges `Periapsis`, `Apoapsis` (m above datum), `Inclination` (degrees), `Eccentricity`, `Period` (s), written `minPeriapsis`, `maxPeriod` and so on | In a closed orbit clear of air and ground |
| `reach` | `body`, `within` (m) | Under that body's gravity; with `within`, that close. For a small moon that is enough by itself, since it holds on to things for a few kilometres only |
| `escape` | `body` | Leaving it for good |
| `land` | `body`, `maxSpeed`, `undamaged`, `place` | On the ground after a flight |
| `return` | `maxSpeed`, `undamaged`, `place` | The same, on the home world |
| `impact` | `body`, `minSpeed`/`maxSpeed` | Arriving hard, on purpose |
| `crew` | `min`/`max` (default at least one), `role`: `pilot`, `engineer`, `scientist` | That many aboard. `"max": 0` means uncrewed |
| `seats` | `min`/`max` | That many seats aboard with nobody in them, for fetching people |
| `carry` | `part`: a selector, `count`, `name` | Those parts are still attached |
| `limit` | any of `cost`, `massKg`, `stages`, `parts`, `seconds` | The craft was no more than that at launch, and took no longer |
| `proximity` | `to`: a craft or body, `minDistance`/`maxDistance`, `maxSpeed` | That near, that slowly |
| `science` | `experiment`, `body`, `situation`, `biome`, `recovered` | Measured on this flight; with `recovered`, brought home |
| `witness` | `event`, or `events` (a set) with `what`: `any`, `impact`, `breakup`, `all`; `body` | See below |
| `event` | `name`: a [flight trigger](#triggers), `count`, `minMagnitude`/`maxMagnitude`, `body` | It happened that often |
| `flag` | `name`, `value` | The flag has that value |
| `all`, `any`, `sequence` | `of`: a list | All of them; one of them; one after another |
| `together` | `of`: a list | All true at the same moment |
| `hold` | `seconds`, `condition`: one objective | It stays true that long without a break |
| `not` | `condition` | It is not true right now |
| `never` | `condition` | It was not true at any point of the flight |

`together`, `hold`, `not` and `never` need things that can be true at a moment. A `sequence` cannot
go inside them, and the game says so if you try.

A `place` is `{ "site": "cape", "radius": 5000 }`, `{ "latitude": 5, "longitude": 134.8, "radius": 20000, "name": "the plain" }`
or `{ "crater": true, "radius": 2000 }` for within that distance of any crater an event has made.

There is one universe, and it does not repeat itself. A `witness` for a named `event`, or for `all`
of a set, is therefore already met if that event is in the past. Put it inside `together`, or give
it a `body`, and the player has to be there when it happens.

```json
// missions/guide-objectives.json
{
  "id": "guide-steady-hands", "title": "Steady Hands", "act": 2, "giver": "adeyemi", "requires": { "missions": ["sideways"] },
  "briefing": [ "I need one strip of coast, photographed level, by something that is not in a hurry." ],
  "reward": { "funds": 9000, "science": 6 },
  "objectives": [
    { "type": "orbit", "body": "Terra", "minInclination": 40, "maxApoapsis": 250000 },
    { "type": "hold", "seconds": 120, "condition": { "type": "measure", "field": "throttle", "max": 0 }, "text": "Two minutes with the engine off" },
    { "type": "science", "experiment": "imaging", "body": "Terra" }
  ],
  "bonus": [ { "objective": { "type": "limit", "cost": 9000 }, "reward": { "funds": 2000 } } ],
  "fail": [ { "type": "impact", "body": "Luna" } ]
}
```

#### Conditions

| Property | Holds when |
| --- | --- |
| `missions`, `notMissions` | All these are completed; none of these is |
| `active` | All these are being worked on |
| `flags` | `{ "name": value }` for each |
| `tech`, `visited` | All these are researched; all these bodies have been reached. One in another system has its system in front: `kitchen:Crumb` |
| `place` | The flight takes place in this other system, by the id in `systems/`. Lines without it are about home and are never said anywhere else |
| `facilities` | All these [standing works](#facilities) are running |
| `min`, `max` | `{ "name": number }` for [quantities](#quantities) |
| `subject`, `body`, `kind`, `aboard`, `crewed` | About what just happened, so for dialogue: what it concerned, where, the kind of mission, who was in the craft, whether anybody was |

Some flags set themselves. `seen.<event id>` is true once that world event has happened,
`lost.<Body>` once that body is gone, `found.<Body>` once an event has added it, and `remade.<Body>` once
a collision has melted its ground. `stranded` is true once nothing can be launched from the home site any more. A mission to
"Luna Minor" that `requires` `{ "flags": { "lost.Luna": true } }` is a perfectly good idea.

#### Actions

| `type` | Properties | |
| --- | --- | --- |
| `setFlag` | `name`, `value` (default `true`) | |
| `addFunds`, `addScience`, `addReputation` | `amount` | May be negative; funds and science stop at zero. The accounts list the money under the mission's title |
| `advanceDays` | `amount` | Time passes at the office |
| `setAct` | `amount` | Never goes back |
| `startEvents` | `id` of an event set | It joins the universe at the next launch and carries on from flight to flight |
| `startEventsNow` | `id` of an event set | The same, but its first day is today |
| `markDate` | `id`, `name`, `amount` | A date that many days from now, on the calendar and in `until.<id>` |
| `openFacility`, `closeFacility` | `id` | Free of charge |
| `unlockTech`, `joinCrew` | `id` | Free of charge |
| `say` | `id` of a dialogue entry | |
| `unlockMission`, `completeMission`, `cancelMission` | `id` | |
| `bringHome` | `id` of a body | Everybody stranded there returns |

Any action takes a `when` condition and is skipped unless it holds at that moment. In `onComplete`,
`magnitude` is the number of bonuses that were met.

### `dialogue`

| Property | Meaning |
| --- | --- |
| `on` | Required. A [trigger](#triggers) |
| `when` | Condition |
| `speaker` and `say` | Alternatives, used in turn so they do not repeat |
| `exchange` | Instead of `say`: a conversation, `[ { "speaker", "text" }, ... ]`, spoken in full |
| `priority` | 0 chatter, 1 remark, 2 important, 3 story. The highest that applies is used; 2 and above always gets through |
| `cooldown` | Seconds before this entry may be used again, 90 unless given |
| `once`, `chance` | Only ever once; a probability from 0 to 1 |

Lines may contain `{vessel}`, `{days}`, `{years}`, `{lost}` (names on the wall), `{flag.<name>}`,
`{until.<date>}` (days left) and any [statistic](#quantities). In lines about a [stray](#strays) there
are also `{stray}` (its name), `{strayAbout}`, `{straySize}` and `{strayCost}`. Keep flight lines to two sentences: the player is busy.

### `characters`

`id`, `name`, `role`; `bio`, `color` (name plate, `#RRGGBB`), `portrait` (a description), `client`
(true for outsiders who commission contracts). A `sounds` entry called `voice.<id>` gives them a
voice. Without one they get the default.

```json
// characters/guide.json
{ "id": "guide-farmer", "name": "Desmond Orchard", "role": "Goats, north boundary", "color": "#8FB26B", "bio": "Has kept a record of every launch since the first, by which goats fell over." }
```

### `tech`

`id`, `name`, `description`, `cost` in science; `requires` (all of them), `unlocks` (a list of
selectors), `column` and `row` for its place on the chart. A part that no node unlocks is available
from the start; a part that several unlock needs only one of them.

```json
// tech/guide.json
{ "id": "guide-odds-and-ends", "name": "Odds and Ends", "cost": 5, "requires": ["workshop"], "column": 1, "row": 7,
  "description": "A drawer.", "unlocks": [ { "is": { "id": ["guide-tank-S", "guide-engine-S"] } } ] }
```

### `science`

| Property | Meaning |
| --- | --- |
| `name`, `description`, `baseValue` | Required. Value of the first result near home |
| `results` | Required. `text` (used in turn), and optionally `body`, `situation`, `biome`; the first that fits |
| `repeat` | Share of the value left each time the same place is measured again, 0.35 unless given |
| `transmit` | Share credited by radio, 0.5 unless given. 0 for things that must be carried home |
| `perBiome` | Whether each kind of [ground](#ground) counts separately (default true) |
| `situations`, `needsCrew`, `instrument` | Where it can be run; whether somebody must be aboard; a selector for an extra part |

A result is worth `baseValue`, times the situation, times the body's `bodyScience` in the campaign
rules. If any part names the experiment in its `science` block, the craft needs one of those parts.
Situations are `landed`, `lowAir` (the bottom quarter of the atmosphere), `highAir`, `lowSpace` (up
to 0.4 radii above the air) and `highSpace`.

### `crew`

People for the crew office: `id`, `name`, `role` (`Pilot`, `Engineer`, `Scientist`), `bio`,
`hireCost`, `level` (0 to 5), `epitaph` for the wall, and a `when` condition. `onStaff` starts them on
the roster, `character` lets them speak, and `essential` people survive anything. Everybody else
lives through a crash at up to the campaign's `crewSurvivalSpeed`; nobody lives through a cabin that
burns away or breaks up at more than that. When the named candidates run out, walk-ins are made up from the texts `recruit-first-names`, `recruit-last-names`
and `recruit-bios`. Several mods can add to those at once:

```json
// texts/recruit-bios.json
{ "id": "recruit-bios", "$patch": true, "passages": { "$append": [ { "text": "Can whistle in two directions." } ] } }
```

```json
// crew/guide.json
{ "id": "guide-orchard", "name": "Desmond Orchard", "role": "Scientist", "hireCost": 7000, "bio": "Would like to see where they go.",
  "epitaph": "Desmond Orchard. The goats still look up.", "when": { "missions": ["guide-name-the-goat"] } }
```

### `strategies`

Standing policies. `name`, `description`, `reputationCost`, the `speaker` who proposes it, a `when`
condition, and multipliers that default to 1: `funds` (contract pay), `science`, `reputation`,
`craftCost`, `recovery`, and `sight`, how far craft see [strays](#strays) (0 to 10).

```json
// strategies/guide.json
{ "id": "guide-goat-watch", "name": "The Goat Watch", "speaker": "okafor", "reputationCost": 3, "science": 1.1, "recovery": 0.95,
  "description": "Observers on every hill, paid in cheese. Science +10%, recovery -5%." }
```

### `facilities`

Standing works: things that are bought once and then cost something every month. A `name`, a
`description`, the `speaker` who proposes it, a `cost`, a monthly `upkeep`, a `when` condition, and
what it is good for: `yield`, a reward paid each month, and the same multipliers as a policy. Until
`when` holds it is not listed, unless `locked` says what it is waiting for. With `body` it stands on
that body and is lost if the body is. If a bill cannot be paid the works go dark, and opening them
again costs one month's upkeep. `"binding": true`
is for debts: it cannot be closed, and it takes what there is. An `openFacility` action opens one.

```json
// facilities/guide.json
{ "id": "guide-goat-tower", "name": "The Goat Tower", "speaker": "okafor", "cost": 6000, "upkeep": 250, "when": { "missions": ["guide-name-the-goat"] },
  "yield": { "science": 2 }, "description": "Forty steps, one telescope, and a goat who has taken to living at the top. 2 science a month." }
```

Bills and yields keep the pace of the grant: if nothing flies for `grantMonths`, both shrink with it.

### `texts`

Longer prose, put together from what happened: a `title` and a list of `passages`, each with `text`,
an optional `speaker`, `when` and `group`. Passages appear in order; of those that share a `group`,
only the first that applies is used. The placeholders are the same as in dialogue. The game uses
`epilogue`, `act-1` to `act-4`, `wall`, `epitaphs` and the three `recruit-` lists. Passages in the
optional second list `closing` follow the others, so a mod that appends to `passages` of the epilogue
does not end up speaking after its last word.

### `campaign`

The rules of the career, one entry called `meridian`: home world and site, start funds, currency,
the price of parts that do not state one, monthly grant, relief, recovery, injury and contract
numbers, and `bodyScience`, the science multiplier of each body. Every `yearMonths` grants the
Treasury takes back the share `reclaim` of whatever is above `carryOver` times the act. `wreckScience`
is what the first craft lost for nothing teaches, and `wreckRepeat` the share of it that each further
one still does. Patch it.

```json
// campaign/easier.json
{ "id": "meridian", "$patch": true, "startFunds": 40000, "grantBase": 3000, "bodyScience": { "Luna": 4 } }
```

**Leaving for another star.** `crossings` is a list of ways out of the home system. The first one whose `when` holds is the one on the map. A craft that leaves the Sun in the right direction and at the right speed can be let go there. It is then gone for
everybody at home, and the player can turn the page and go on flying it at the other end, in the year it arrives. No fuel, crew or craft comes from home any more, a generator is cold by then, and only what makes electricity from light wakes up.

| Property | Meaning |
| --- | --- |
| `to` | Required. The system, by its id in `systems/`. It needs a `place` of its own in the sky |
| `catch`, `goal` | Required. A big world there that can slow a craft down, and one worth going to. Both go round the middle of that system |
| `by` | A world at home whose pull can bend the way there. The map then plans the pass. Without it only the straight way out is offered |
| `when` | A condition. Before it holds, nothing in the game mentions this way |
| `flag` | Raised once a craft is on its way |
| `least`, `most`, `within` | What counts as leaving for it: speed left over in m/s, and degrees beside the straight way |
| `distance`, `beside` | How far out the craft wakes, and how far on the wrong side of the big world it would pass if nobody did anything, in metres |
| `debrief`, `page` | What is said at home, in one sentence, and what stands on the page between here and there, line by line. `{years}` is how long it took |

A mission with a `place`, such as `"place": "kitchen"`, belongs to that system: it is offered, shown and done only while a craft is flown there, and costs and pays at home as always.

```json
// campaign/easy-star.json: the way to the Kitchen from the epilogue on, straight, and with more room for mistakes
{
  "id": "meridian", "$patch": true,
  "crossings": { "$prepend": [ {
    "to": "kitchen", "catch": "Tureen", "goal": "Elevenses", "when": { "flags": { "epilogue": true } }, "within": 3,
    "debrief": "It went that way.", "page": [ "Somebody waters the plants.", "{years} years go by." ]
  } ] }
}
```

## Worlds

### `systems`

A star system is a tree of bodies and a list of launch sites. A career plays in `sol`. A flight of the sandbox can begin in any
system there is.

| Body property | Meaning |
| --- | --- |
| `name`, `mu`, `radius` | Required. `mu` is the gravitational parameter, m³/s² |
| `orbit` | Required except for the root: `a` (m), `e`, `i`, `raan`, `argPe`, `meanAnomalyAtEpoch` (radians), `epoch` (s) |
| `rotation` | `period` (s; negative turns backwards), `epochAngle`, `epoch`, and an optional `axis` `[x, y, z]`, Y being north |
| `atmosphere` | `seaLevelDensity`, `scaleHeight`, `topAltitude`, `composition` |
| `physicsAltitude` | Below this height (m) time warp is limited. Keep it above the terrain and the air |
| `terrain` | See [WORLD-AUTHORING.md](WORLD-AUTHORING.md) |
| `luminosity` | How brightly it shines; the Sun is 1. More than 0 makes it a sun. The root is one with 1 unless it says otherwise |
| `barycentre` | Instead of `mu` and `radius`: this is the empty point that two others go round, see below |
| `children` | Moons and planets |

```json
// systems/pocket.json
{
  "id": "pocket", "name": "Pocket",
  "root": { "name": "Lamp", "mu": 1.17e18, "radius": 2.6e8, "children": [
    { "name": "Penny", "mu": 3.5e12, "radius": 600000, "rotation": { "period": 21600, "epochAngle": 0, "epoch": 0 },
      "atmosphere": { "seaLevelDensity": 1.2, "scaleHeight": 5000, "topAltitude": 70000 },
      "orbit": { "a": 1.36e10, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] },
  "launchSites": [ { "id": "step", "name": "The Step", "body": "Penny", "latitude": 0, "longitude": 0 } ]
}
```

The sandbox offers every world of every system by itself: the picture, the figures and the good ground are worked out from this
file. The sentence beside the picture is the beginning of the `description` in `bodies/`, and the names on the globe are those in `places/`. A world
with a plain among its places starts there. Where there is no launch site, a small pad is put up for the flight.

**Two suns.** A body with a `barycentre` has no size and no mass of its own. Its first two children are the pair; they go round each other, so they have
no `orbit`. The `barycentre` is the orbit of the second as seen from the first, written like any other, and the game works out the rest.
All further children go round both. Two planets can be a pair in the same way, and so can a pair and a third
sun farther out: then one of the two is a `barycentre` again.

```json
// systems/duet.json
{
  "id": "duet", "name": "Duet",
  "root": { "name": "Both of Them",
    "barycentre": { "a": 3e9, "e": 0.1, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 },
    "children": [
      { "name": "Tenor", "mu": 9e17, "radius": 2.5e8, "luminosity": 1.2 },
      { "name": "Alto", "mu": 5e17, "radius": 1.6e8, "luminosity": 0.1 },
      { "name": "Encore", "mu": 3e12, "radius": 600000, "rotation": { "period": 30000, "epochAngle": 0, "epoch": 0 },
        "orbit": { "a": 1.5e10, "e": 0, "i": 0, "raan": 0, "argPe": 0, "meanAnomalyAtEpoch": 0, "epoch": 0 } } ] },
  "launchSites": [ { "id": "wings", "name": "The Wings", "body": "Encore", "latitude": 0, "longitude": 0 } ]
}
```

- A world gets as much light as Terra at `1.36e10 m × √luminosity`. Light, air, cloud, eclipses and shadows follow the two suns that are brightest
  there, and solar panels every sun they can see.
- The pair may not be too eccentric: at most 0.8 for very unequal masses, 0.2 for equal ones. A world round both should keep at least
  three to four times as far away as the two are apart. Closer in, a real one would be thrown out, and `--check-content` warns.
- Keep everything within 8.8e12 m of the root. Beyond that a craft trembles on the screen, and there is a warning. Two suns 4e11 m apart are one or two
  minutes of flight at the highest warp, and the map plans the way from one to the other. It gets long quickly: three times as far takes five times as long.
- What the night sky looks like is up to [`place`](#galaxies), and what kind of sun it is up to [`star`](#planets).
- Events that change masses or move worlds cannot happen in a system with a pair.
- A world that turns once in exactly the time of its orbit always shows its sun the same face. Give `rotation.period` the full number of digits:
  `2π √(a³ / mu)`, with the `mu` of what it goes round.

`content/core/systems/kitchen.json` has all of this in it: two suns close together, a third one far out, and a world that keeps one face to it.

To add to `sol` rather than replace it, use `$append` as shown under
[Load order and overriding](#load-order-and-overriding). A changed `sol` is only read when a career
begins; to give an existing career a new body, let an event bring it, as `examples/mods/second-moon`
does.

### `planets`

How a body looks. The `id` is the body's name in lower case, with a hyphen for every space: `pilot-light`. Colours are linear RGB from 0 to 1.

| Property | Meaning |
| --- | --- |
| `kind` | `Rocky`, `GasGiant`, `Star`, `Ice`, `Lava`, `Asteroid` |
| `lowColor`, `midColor`, `highColor`, `cliffColor` | Ground by height and steepness |
| `poleColor`, `poleLatitude` | Ice beyond this latitude |
| `ocean` | `shallowColor`, `deepColor`, `levelMeters`, `roughness`; `freezesBelow` (°C: where the `climate` is colder than this, the sea is ice, and bears a craft). How it moves: `wind` (m/s, 6 unless you say otherwise; by place and hour it blows from a third to one and three quarter times as hard, and raises waves and whitecaps), `waves` (1; their height next to water in the same wind, lower for a thick liquid), `swell` (0.8; metres from trough to crest of the long low waves that come from far away), `foam` (1; 0 for a liquid that never foams, whose spray keeps the colour of the sea) and `clarity` (12; metres one can see down into it). All of this is only looks: craft float as if the sea were flat |
| `atmosphere` | `rayleigh` (scattering per metre for R, G, B), `mie`, `mieColor`, `mieAnisotropy`, `absorption`, `heightMeters`, `scaleHeightMeters`, `mieScaleHeightMeters`; `evenness` (0 to 1: share of the light in haze that goes to every side, for a dusty sky that is bright all round), `aureole` (a blue glow around the sun), `groundHaze`, `sunsetDepth` |
| `climate` | What grows where: `equatorCelsius`, `poleCelsius`, `lapsePerKilometre`, `moistureScale` (m), `moistureBias`, `seed`, and the colours `forest`, `grass`, `steppe`, `desert`, `beach`, `tundra`. On a world that always shows its sun the same face, `equatorCelsius` is the spot under the sun and `poleCelsius` the middle of the night |
| `clouds` | `coverage`, `altitudeMeters`, `color`, `windSpeed` |
| `rings` | `innerRadius`, `outerRadius` in radii of the body, `color`, `opacity` |
| `glow`, `cityLights` | Light of its own |
| `craters`, `fractures`, `relief` | Fine detail added by shading |
| `plainColor`, `sandColor`, `crackColor`, `volcanoColor`, `strata` | Colour of flooded plains, dunes, fractures and volcanoes; contrast of the layers in cliffs |
| `ground` | What lies underfoot: up to four patterns, see below |
| `boulders`, `stones` | How many loose stones there are, 0 to 10 with 1 usual, and what they are like, see below |
| `gloss` | 0 to 1: sheen of ice, glass or wet sand |
| `bands`, `storms` | Gas giants |
| `star` | What kind of sun it is, see below |

```json
// planets/penny.json
{ "id": "penny", "lowColor": [0.1, 0.13, 0.05], "midColor": [0.26, 0.24, 0.14], "poleLatitude": 70, "clouds": { "coverage": 0.3, "altitudeMeters": 4000 } }
```

`stones` has a `shape` (`blocks`, `cobbles`, `slabs`, `shards` or `clinker`), `largest` (width of the
largest in metres), `clusters` (0 evenly spread, 1 in swarms with bare ground between), `dust` (0 to
1, how much of the ground's colour lies on them) and `color`; without one they have the colour of the
cliffs.

Each entry of `ground` is one relief, drawn by shading, and later entries lie over earlier ones:

| Property | Meaning |
| --- | --- |
| `pattern` | `ripples`, `cracks`, `plates` (ice that broke and froze again), `ropes` (wrinkled lava), `slabs`, `pebbles` |
| `size` | Metres from one ripple, plate or stone to the next |
| `strength` | How steep it is; 1 suits the pattern |
| `on` | `everywhere`, `sand`, `plains`, `cracks`, `volcanoes`, `slopes`, `flats`, `open` (neither sand nor cliff), `ice` |
| `echoes` | How often it returns, four times larger each time, when seen from farther away |
| `bare` | 0 to 1: share of that ground left without it, in patches some tens of metres wide |
| `tone` | How much brighter its high parts are |
| `color`, `cover` | Paint for its grooves, crests, single stones or gaps, and how well that covers |
| `glow` | How much of the body's `glow` shines out of its seams, near molten rock |

```json
// planets/crumpet.json
{ "id": "crumpet", "midColor": [0.4, 0.3, 0.18], "boulders": 0.8, "gloss": 0.2,
  "stones": { "shape": "cobbles", "largest": 2, "clusters": 0.9, "dust": 0.6 },
  "ground": [
    { "pattern": "pebbles", "size": 0.3, "on": "open", "bare": 0.4, "tone": 0.2 },
    { "pattern": "ripples", "size": 0.8, "on": "sand", "echoes": 3 } ] }
```

Bodies and air here are only for the eye. What a craft feels comes from `systems`. That includes
`ground` and `stones`: a craft stands on the terrain itself, and goes through a boulder.

`star` is for bodies of the kind `Star`. From far away only the temperature shows, as the colour of a point; the rest comes in as one gets near.

| Property | Meaning |
| --- | --- |
| `temperature` | Kelvin, 1,700 to 1,000,000; the Sun is 5800. It decides the colour of the surface, of the point in the sky and of the light on every world |
| `spots` | 0 to 1: none, or large dark ones in groups |
| `grain` | 0.1 to 10: size of the bubbling cells against the Sun's. Small dense stars have fine ones, giants coarse ones |
| `prominences` | 0 to 1: arches of fire at the edge |
| `corona` | 0 to 5: the pale glow round it |

```json
// planets/lamp.json
{ "id": "lamp", "kind": "Star", "star": { "temperature": 3100, "spots": 1, "grain": 1.6, "prominences": 0.9, "corona": 0.7 } }
```

| Kind | `temperature` | `spots` | `grain` | Radius | `luminosity` |
| --- | --- | --- | --- | --- | --- |
| Red dwarf | 3100 | 1 | 1.6 | 1e8 m | 0.02 to 0.1 |
| Orange | 4500 | 0.6 | 2.6 | 2e8 m | 0.3 |
| Like the Sun | 5800 | 0.4 | 1 | 2.6e8 m | 1 |
| Blue and large | 11000 or more | 0 | 1 | 5e8 m and up | 50 and up |
| White dwarf | 12000 | 0 | 0.1 | 4e6 m | 0.001 |

How brightly a sun shines is `luminosity` in `systems`; the look does not change that.

### `galaxies`

What fills the night sky. A galaxy is only light: nothing flies there and nothing pulls. The game ships `milky-way`, `catherine-wheel` and `thumbprint`.
Lengths are in light years and directions are those of the systems, Y being north. At most 24 are drawn, the largest in the sky first.

| Property | Meaning |
| --- | --- |
| `kind` | `spiral` or `elliptical` |
| `radius` | From the middle to the end of the disc, 100 to 1,000,000 |
| `position` | `[x, y, z]` of its middle; the Milky Way is at 0. Up to 1e8 |
| `pole` | `[x, y, z]`: the direction its disc turns about |
| `arms`, `winding` | 1 to 8 arms, and their angle in degrees, 4 to 60; small is tightly wound |
| `bar`, `bulge` | Bar and bright middle, 0 to 0.6 of the radius |
| `dust` | Dark lanes, 0 to 4; 1 is like the Milky Way |
| `thickness` | Of the disc, 0.003 to 0.1 of the radius |
| `flatness` | Height of the middle, or of all of an elliptical one, against its width, 0.15 to 1 |
| `young`, `old` | Colour of the arms and of the middle, linear RGB |
| `brightness` | 0 to 5, 1 being usual |

```json
// galaxies/teacup.json
{ "id": "teacup", "name": "The Teacup", "kind": "spiral", "radius": 30000, "position": [500000, 120000, 0], "pole": [0.2, 0.9, 0.4], "arms": 3, "winding": 20 }
```

A system says where it is with `place`, beside its `root`:

```json
"place": { "galaxy": "teacup", "radius": 24000, "angle": 40, "height": 9000 }
```

`radius` is the distance from the middle of the galaxy, `angle` the direction in degrees, `height` the distance above the disc. The night sky follows
from that: crowded near the middle, a band inside the disc, the whole wheel from above its rim. Systems within 3,000 light years of each other are stars
in each other's sky, with their true colour and brightness. Without a `place` a system is where `sol` is and has the same sky. On the map, pull out
beyond the last orbit to see it all from outside.

The sky also lights the ground at night, more the brighter it is, and a world with a `gloss` above 0.5 mirrors it in its smooth plains. A `climate` grows nothing where it
is hotter than about 50 °C or colder than freezing. The first look at a new sky takes a moment to paint; the last four are kept.

### `bodies`

The planetarium page of a body. The `id` is its name in lower case, with a hyphen for every space: `name`, `kind`, `description`,
`atmosphere`, `hazards` (a list), `remark`, `startNote`. Numbers are taken from the simulation.
The start screen of the sandbox shows the first sentence of the description, and after it the
`startNote`: one sentence somebody ought to know before starting there.

```json
// bodies/penny.json
{ "id": "penny", "name": "Penny", "kind": "Planet", "description": "Small, round and found on the ground.", "hazards": ["Being spent"], "remark": "Heads." }
```

### `places`

Named spots, for the map and for `ground` rules: `name`, `body`, `latitude`, `longitude` (east
positive), `radius` in metres, `description`, and `kind`, one of `site`, `sea`, `plain`, `range`,
`peak`, `crater`, `canyon`, `region`.

```json
// places/goat-field.json
{ "id": "goat-field", "name": "The Goat Field", "body": "Terra", "latitude": 0.7, "longitude": 136.6, "radius": 1500, "kind": "plain", "description": "Grass, mostly eaten." }
```

### `ground`

What kind of ground a spot is, read from the terrain itself. One entry per body, with `rules` tried
in order and optional broad `regions`. This is where science gets its regions: on the ground and low
in the air each rule's `name` counts separately, and from higher up each region does. `biome` in a
science objective or result may be either. [WORLD-AUTHORING.md](WORLD-AUTHORING.md) has the details.

```json
// ground/penny.json
{ "id": "penny", "body": "Penny", "rules": [ { "id": "ice", "name": "Ice", "minLatitude": 70 }, { "id": "field", "name": "Field" } ] }
```

### `strays`

Small bodies on orbits of their own, too small and too many for a system file, that a craft may find
on its way and go by way of. They are dealt from the career's seed, so every career has its own, and
none of them pulls at anything or can be hit. While a craft is on its way round `around`, whatever will
come into view along its course is worked out ahead of time. When one that the craft has the fuel for
is seen, the clock stops, and the map names its price with everything counted: the burn there, the
burn back, and what it adds to the stop at the end.

| Property | Meaning |
| --- | --- |
| `name`, `around` | Required. The family, and the body its members go round. That should be a star: the sky is looked over every four days, which is too slow for trips between moons |
| `belts` | Required. Rings of space: `count`, `from` and `to` (metres from the centre), and optionally `eccentricity` (the most any orbit has, 0.15), `inclination` (degrees, 1.5), `smallest` and `largest` (radius in metres, 300 and 6,000). Small ones are more common |
| `kinds` | Required. `id`, `name` (what readings are filed under), `about` (a word for sentences: "iron"), and optionally `share` (how common, 1), `science` (the multiplier that `bodyScience` is for worlds, 5), `favours` (an experiment that is worth twice as much here), `color`, `tail` (metres of it, for things that melt in the sun) |
| `names` | Given out as they are found, in an order of the career's own. When they run out they start again with a number |
| `sight` | How far off one is noticed, in metres for each metre of its radius, in the light at the home world. 5,000,000 unless given |
| `watch` | The experiment whose instrument has to be aboard to notice any, `imaging` unless given; `null` for none |
| `pass` | Near enough to measure, in metres, 5,000,000 unless given |
| `limit` | Dearer than this is never mentioned, m/s, 250 unless given |

The `name` of a kind can stand wherever a mission or a condition takes a `body`: a `science` objective
with `"body": "Iron stray"` wants a reading of one. The triggers are `strayFound` and `strayPassed`,
the statistics `straysFound` and `straysPassed`. How many turn up on a trip depends on `count` and
`sight` together; about two or three a crossing is a choice, and ten is a nuisance.

```json
// strays/guide.json
{
  "id": "guide-goats", "name": "Goat", "around": "Sun", "watch": null, "limit": 120,
  "belts": [ { "count": 1500, "from": 9e9, "to": 14e9, "smallest": 400, "largest": 900 } ],
  "kinds": [ { "id": "goat", "name": "Goat-shaped stray", "about": "rock, in the shape of a goat", "science": 2, "favours": "imaging" } ],
  "names": [ "Doris", "Mabel", "The Other Doris" ]
}
```

### `events`

Things the universe does: impacts, breakups, visitors, new moons. A set has an `id`, a `name`, an
optional `description` and `world`, and a list of `events`. Each event has a trigger and effects;
`headlines` announce them on the flight screen.

```json
// events/guide-pebble.json
{
  "id": "guide-pebble", "name": "Pebble",
  "events": [
    { "id": "guide-pebble-falls", "trigger": { "type": "atTime", "seconds": 600 }, "effects": [
      { "type": "spawnImpactor", "name": "Pebble", "target": "Terra", "massKg": 4e6, "radiusMeters": 7, "approachSpeed": 3000, "impactLatitude": 20, "impactLongitude": 10 } ] },
    { "id": "guide-pebble-lands", "triggers": [ { "type": "afterEvent", "eventId": "guide-pebble-falls", "delaySeconds": 0 }, { "type": "onImpact", "target": "Terra", "impactor": "Pebble" } ],
      "effects": [ { "type": "addCrater", "target": "Terra", "impactor": "Pebble" } ] }
  ],
  "headlines": { "guide-pebble-lands": { "text": "A pebble has come down in a field. The field is fine." } }
}
```

Whole worlds can be sent into each other as well: see "Worlds that collide" in EVENT-AUTHORING.md. In flight,
`worldsClosing` comes a minute and a half before. A world that has melted looks like `planets/<id>-remade`, if there is one, and otherwise
like `planets/new-ground`.

Dates count from the launch after a mission runs `startEvents`. All triggers, effects, headlines and
limits are in [EVENT-AUTHORING.md](EVENT-AUTHORING.md), and what the core sets do, day by day,
in [UNIVERSE-EVENTS.md](UNIVERSE-EVENTS.md). Missions and dialogue refer to a set by its id with
`startEvents` and `"events"`, and to a single event with `"event"`, `subject` and `seen.<id>`.

The `name` of an impactor is taken: a career refuses to give it to a craft, since two things in the sky
cannot share one.

Some events wait for a flag. The career raises `luna-pushed` itself if the player moves Luna in time,
no later than day 750 of the visitor set. Nothing in it raises `stray-five-deflected`, which would
stop the last stray: that one is there for mods. A mission that sets such a flag with `setFlag` is
heard by the running event set at once, in flight or at the office.

## Scripts

### `scripts`

Programs in Lua, for the computer of a craft or for a story told in flight. [The scripting guide](SCRIPTING.md) has the language, everything a script can read and
do, and a first program in ten lines. An entry here says what the player should know about one: `id`, `name`, `description`, `starts` (`ByHand` on the
Computer page of a flight, or `EachFlight` by itself; one of the second kind for each mod), `may` (any of `Fly`, `Speak`, `Career`, `Events`) and `file`, if the
program is not called after the `id`.

```json
// scripts/lost-pigeon.json
{ "id": "lost-pigeon", "name": "A lost pigeon", "description": "Something is sitting on the antenna.", "starts": "EachFlight", "may": ["Speak", "Career"] }
```

```lua
-- scripts/lost-pigeon.lua
wait_until(function() return flight.altitude > 3000 and flight.altitude < 9000 end)
if not career.flag("guide.pigeon-seen") then
  say("okafor", "Do not look now, but you have a passenger.")
  career.note("pigeon-seen", true)
end
```

The Mods screen turns `may` into plain words, and a script that tries anything else is stopped. `career.note("pigeon-seen", true)` in the mod `guide` sets the flag
`guide.pigeon-seen`, which conditions and `flag` objectives can wait for like any other. That is the way to pay for something a script has seen: the script
writes it down, and a mission has the reward. `--check-content` reads every script and says in which line something is wrong with it.

Another mod can change the words of an entry, but cannot give the script more than its own mod asked for.

## Sound, music, hints and credits

### `sounds`

A sound is a recipe that is rendered when the game starts: `seconds`, `loop`, `stereo`, `variants`,
`lufs` (loudness), `room`, and up to 16 `layers`. A layer has a `source` (`Sine`, `Triangle`, `Saw`,
`Square`, `Fm`, `Pluck`, `White`, `Pink`, `Brown`, `Crackle`), a pitch `hz`, `gainDb`, `attack`,
`hold`, `decay`, `filters` and more. A number that changes over time is written `[[seconds, value], ...]`.
To use a recording, put `assets/sounds/<id>.wav` in your mod. It replaces the sound of that id.

```json
// sounds/guide.json
[
  { "id": "ui.click", "seconds": 0.08, "lufs": -30, "layers": [ { "source": "Sine", "hz": [[0, 1400], [0.05, 900]], "decay": 0.05 } ] },
  { "id": "voice.guide-farmer", "speaker": { "pitchHz": 105, "syllablesPerSecond": 3.6, "rough": 0.03, "glide": 0.6 } }
]
```

`content/core/sounds` holds every id the game plays, with notes. A `voice.` entry has a `speaker`
instead of layers: `pitchHz`, `rangeSemitones`, `syllablesPerSecond`, `formant`, `glide`, `breath`,
`rough`, `fall`, `pause`.

### `music`

A mood: `root` (MIDI note), `mode`, `tempo`, `beats`, a list of `chords` and the `parts` that play
them. Notes are scale degrees, so a melody changes colour with its mode. `phrases` are melodies any
mood can quote. Instruments are `piano strings pad horn reed glass pluck bass pulse drum drone choir`.
The moods the game asks for are `title`, `hangar`, `ascent`, `orbit`, `deep`, `landing`, `visitor`,
`sting.triumph` and `sting.failure`. Give yours one of those ids to replace it.

```json
// music/hangar.json
{
  "id": "hangar", "root": 62, "mode": "mixolydian", "tempo": 76, "beats": 3,
  "phrases": { "guide-tune": "1:1 3:1 5:1 | 6:2 5:1" },
  "chords": [ { "notes": "1, 3 5", "bars": 2 }, { "notes": "4, 1 6", "bars": 2 } ],
  "parts": [ { "instrument": "pad", "play": "Chord", "gainDb": -14 }, { "instrument": "piano", "play": "Phrase", "notes": "guide-tune -2", "gainDb": -8 } ]
}
```

### `hints`

First-flight coaching. A hint shows while `when` holds and is learned for good when `until` happens.
Both are one of `OnPad`, `ThrottleOpen`, `ThrottleClosed`, `ClimbingStraightUp`, `LeaningEast`,
`StageEmpty`, `Staged`, `ApoapsisInSpace`, `NearApoapsis`, `InOrbit`, `Warping`, `MapOpen`,
`OrbitOnMap`, `BurnPlanned`, `ComingInToLand`, `Landed`.

Never write the name of a key into a text. An action in braces, such as `{Stage}` or `{ThrottleFull}`, becomes the player's
own key, or the button while a gamepad is in use. What is done with the pointer has names as well: `{Click}`, `{pull}`,
`{Look}`, `{zoom}`, `{Twice}`, `{Hold}` and `{notch}`, with a small or a capital letter as the sentence needs it. The same
works in the briefings and hints of missions.

`[TurnHeight]` becomes the height at which to lean over on the world the craft stands on, since a sandbox flight can begin on any.

```json
// hints/guide.json
{ "id": "guide-look-up", "order": 90, "when": "InOrbit", "until": "Warping", "title": "Look out of the window", "text": "There is no hurry. {WarpUp} will still be there." }
```

### `credits`

`title`, `lines` and `order`. Add your own section.

```json
// credits/guide.json
{ "id": "guide", "order": 200, "title": "My Mod", "lines": ["Everything by You", "Goats by themselves"] }
```

### `assets`

Everything that is not JSON. A file is looked up by path in the last pack that has it. The game
currently reads `assets/sounds/*.wav`. Fonts are only taken from the base game.

## Word lists

### Triggers

For `on` in dialogue. The subject, which a condition can test, is in brackets.

Between flights: `campaignStarted`, `actBegan` (act number), `missionAccepted`, `missionCompleted`,
`missionFailed`, `missionAbandoned` (mission), `choiceMade` (choice), `techUnlocked` (node),
`crewHired`, `crewLost`, `crewInjured`, `crewReturned`, `crewPromoted` (person), `strategyAdopted`
(policy), `facilityOpened`, `facilityClosed`, `facilityDark` (works), `fundsLow`, `reliefGranted`,
`monthPassed`, `yearEnding` (a month before the books close), `yearEnd`, `flightEnded` (`recovered`, `leftInOrbit`,
`leftOnSurface`, `destroyed`, `scrubbed`).

In flight, and for `event` objectives:

- The flight: `flightBegan`, `waiting` (sitting on the pad), `liftoff`, `supersonic`, `space`, `orbit`,
  `escape`, `enteredBody`, `reentry`, `landed` (body), `quiet` (nothing said for a while)
- The craft: `ignition`, `shutdown`, `flameout`, `stageActivated`, `stageSeparated`,
  `fairingJettisoned`, `maneuverComplete`, `gearDeployed`, `gearRetracted`, `panelsDeployed`,
  `panelsRetracted`, `parachuteDeployed`, `touchdown`, `splashdown`
- Company: `portsCaught`, `docked`, `undocked`, `collision` (the other craft), `storesMoved`
  (`propellant` or `monopropellant`; one per pumping, when it stops)
- Trouble: `lowFuel`, `highG`, `tumbling`, `overheating`, `overstressed`, `chuteTorn`, `powerLost`,
  `powerRestored`, `partFailed`, `structuralFailure`, `tippedOver`, `damaged`, `destroyed`,
  `blast` (an impact reached the craft; the magnitude is how many parts it cost, 0 for a fright)
- The job: `science` (experiment), `objectiveMet`, `objectiveFailed`, `objectivesComplete` (mission)
- On the way: `strayFound` (kind; the magnitude is the price in m/s), `strayPassed` (kind; the magnitude
  is how close, in metres). The body is the `name` of the kind. `strayFound` comes only for those that stop the clock
- The universe: `worldEvent` (event), `impact`, `bodyLost` (body), `worldsCollided` (the larger
  body), `eventsOver` (set). These also reach
  the office when nobody is flying; `missionSeconds` is then 0

`magnitude` in `min` and `max` is the size of what happened: metres per second for a landing, g for
`highG`, kilograms for `storesMoved`,
the number of the objective for `objectiveMet`, counting from 0, and crowns for `yearEnding`
and `yearEnd`.

### Quantities

For `min` and `max` in conditions: `act`, `funds`, `science`, `reputation`, `days`, `onStaff` (people
alive), `until.<date>` (days left to a marked date, negative once it has passed), and about the trigger, `magnitude`, `altitude`, `speed`, `crew` (aboard), `missionSeconds`.

Statistics, which also work in braces in dialogue and texts: `flights`, `recoveries`, `landings`,
`vesselsLost`, `crewLost`, `missionsCompleted`, `contractsCompleted`, `missionsFailed`, `bonusesMet`,
`experiments`, `straysFound`, `straysPassed`, `fundsEarned`, `fundsSpent`, `scienceEarned`, `reliefs`, `maxAltitude`, `maxSpeed`,
`flightSeconds`.

### Flight numbers

For `field` in a `measure` objective: `altitude`, `terrainAltitude`, `surfaceSpeed`, `orbitalSpeed`,
`verticalSpeed`, `horizontalSpeed`, `mach`, `gForce`, `pressure` (atm), `dynamicPressure` (Pa),
`heat` (heating rate, comparable only with itself), `mass`, `throttle` (0 to 1), `thrust`, `fuel` (share left, 0 to 1), `deltaV`, `pitch`,
`latitude`, `longitude` (degrees), `missionTime` (s), `downrange` (m from the launch site).
