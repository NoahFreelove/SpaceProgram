# Game direction

Set 2026-12-22, when Noah asked for the vision to be continued on judgement
rather than by the old phase plan. This is the current plan of record. The older
`PLAN-*`, `PROPOSAL-*` and phase documents describe how the engine works and why;
they no longer decide what gets built.

## The game

Build rockets, fly them with real orbital mechanics, and run a small, underfunded
space program in a solar system that does not hold still. Kerbal Space Program is
the reference for feel. What makes this one different:

1. **The universe has events.** Impacts leave permanent craters, moons break into
   rings, rogue bodies fall through the system and bend orbits. All of it is
   simulated by the engine, not scripted scenery.
2. **It is made of content packs.** The base game is itself a pack under
   `content/core`; a mod uses exactly the same files and can add, patch or remove
   anything.
3. **Linux is a first-class platform.** XDG paths, Wayland and X11, HiDPI.

Tone: warm, dry, competent people doing something absurdly hard. Humour from
character and understatement. Failure is funny and informative, never punishing.

## Story spine

The **Meridian Space Program** launches from Cape Meridian on Terra.

- **Act I, First Light.** Reach space, then orbit. A bolide strikes Terra in plain
  view and leaves a crater. It arrived from a direction nothing should come from.
- **Act II, Next Door.** Luna. Survey, land, return. More strays arrive. Somebody
  works the orbits backwards and they all converge on one empty patch of sky.
- **Act III, The Long Way Out.** Interplanetary probes find the outer planets very
  slightly out of place. Something massive and dark is inbound: **the Visitor**.
- **Act IV, Closest Approach.** The Visitor crosses the inner system. Luna may not
  survive it. The player has flown everything needed to change how that goes.

Cast: Flight Director **Ines Okafor** (calm, exact, has seen worse); chief engineer
**Tomasz Varga** (loves the machines, distrusts optimism); astronomer **Dr. Yuki
Halloran** (first to see it, last to be believed); pilot **Cass Rendell** (laconic);
comptroller **Alistair Pemberton-Ash** (money, and eventually courage).

## The way there: strays

A crossing used to be two hundred to fourteen hundred days behind one press of the warp key, the same every time. Now the space
between worlds has something in it, and what a crossing brings depends on where the craft is and what it carries.

**What it is.** Some fifty thousand small bodies go round the Sun on orbits of their own, dealt from the career's seed by
`content/core/strays`. They pull at nothing and hit nothing. A craft with a Survey Camera that comes near enough to one notices
it, Halloran gives it a name off a list of lost things, and the trip panel says what going by would cost. Two or three turn up on
the way to Rust or Veil, one or two on the way to Goliath, none on some crossings.

**The decision.** Turn now, for a price in fuel that rises while one thinks about it, or keep the fuel for the far end, or hold
on, because something better may turn up next week, or nothing. The fuel has other uses: arriving at Rust with 3,200 m/s in the tanks
and at Goliath with 1,000 is paid for, and the ship left at Veil leaves for Cinder the sooner the more it has kept. At Rust one stray
is free and two cost the extra. A price is honest: it counts the second burn that
leads back to the destination and whatever stopping there costs more, and leaves out the correction that was due anyway.
What pays depends on the craft: iron is for a magnetometer, ice for a spectrometer, stone for the camera.

**What it changes.** Readings nobody can get anywhere else. Three passes make Halloran's case (*Lost Property*, open from the first day of
Act III), and then the long table can be asked both of its questions, for 300 science and 60,000 crowns: the push on Luna and the past of the
Visitor in one career. The table comes after the voyage to Veil, so whoever wants both has to hurry on the way there, or let it wait.

**What it must not do.** It never stops the clock for a stray the craft cannot spare the fuel for, nor for one that is no better than what
is on offer already, nor on the way to one. Whoever takes no notice arrives on the same day with the same fuel as before. There is nothing to
click away. Turned down on the way: solar storms (a tax on flying), a slow and a fast road (that decision is made at the window),
and swing-bys (the transfer planner would have to become somebody else's game).

**How it stays honest.** Which strays there are follows from seed and content, which are seen from the course alone, so neither warp nor frame
rate nor a save on the way changes them. Nothing about them is saved but the names and the passes. `Detours` finds the way
with two Lambert arcs, on another thread, once per course.

## The sandbox: any world, any way

Every world of every system can be started from: in orbit, coming down, on the ground, or on a pad. Stars and gas giants offer an orbit
only. `StartChoice` is the screen without the drawing, `StartPlan` settles the choice, and `FlightSession.Begin` flies it. What is
offered follows from the world itself, so a mod's world needs nothing extra. On worlds without a launch site a small pad
comes in crates. The radio is heard at the home world and at the world the flight began on, whichever is nearer. Steering needs
no radio, only a crew or a charged battery. Unusual events are off unless chosen.

Whether a craft can reach orbit from a world with air is not a formula but a climb, flown on paper beside the picture (`Climb`). The marks
on the instruments lead into orbit from every world with ground, and through thick air they give the same advice as the start screen.

## Where it stands

The career can be played from the first morning to the epilogue on all three endings, by a program so far:
[the playtest diary](PLAYTEST-DIARY.md) has the flights, the marks and what is still open. Trips between worlds,
rendezvous and docking are planned on the map. The game looks after itself when something fails (see *Failures and
saves* below) and comes as a [package](../tools/package_linux.sh) that needs nothing installed.

What Noah said after the first flight by hand (2026-12-22, to 65 km): the interface is nice but feels "in my face too much", and
things that matter, such as the handles of a planned burn on the map, were hidden behind others. The cockpit was rebuilt after that
(see *What is on the screen* below). Nobody has flown with the new one yet, and only a person can say whether it is calm enough.

Scripts have come to the game, for mods and for whoever wants to program their own rocket (decisions in [the proposal](PROPOSAL-SAFE-MODS.md)). They are written in Lua and run
in an interpreter of our own, in safe C#, in place of WebAssembly: authors write text and need no compiler, and we ship no native engine
that somebody has to patch within days. A script flies as a pilot does, through the same
controls and rules, and a hand on the stick always wins; [the guide](SCRIPTING.md) has everything it can read and do. Four programs come with the game: into orbit, a burn, a landing with engines that looks for level ground, and a landing with parachutes.
Players decide which mods run, and read before that what the scripts of a mod may do: new and changed ones wait until they are switched on, and saves know their mods.

Work was paused on 2026-12-23 at Noah's wish, with everything that had been begun merged. When it goes on:

1. **What Noah says after playing.** A person at the controls matters most, above all in Acts II to IV, which were rebuilt after the first diary.
   Nobody has listened to the sounds of the sea and of worlds that collide.
2. **The last chapter, third stage**: people, letters, recordings, the invitation. The flying is done and tested
   ([the proposal](PROPOSAL-LAST-CHAPTER.md)), but no player is offered it until the story is there.
3. **A test on Intel graphics** with Noah at the machine, and AMD when there is one.
4. **A test run that stood still**, once, on 2026-12-23 at about 19:10, on the branch of the collisions. The cause is not known and may be in the
   tests or in the game; it did not come back in 18 whole runs. If it does, `dotnet-stack report -p <pid of the Game.Tests host>` before
   anything is stopped.

Known and small:

- Scripts: a program that refuses to fly is reported as a green "Finished"; the description of a copied program is cut off; `say("Hello")` gives a hard error; nothing points to F6.
- Sea: glitter near the sun looks woven, rows repeat faintly from 1,000 m, large whitecaps are flat, a hull is cut straight on Low.
- Collisions: seen from the pad the camera jumps a few metres at contact; the shadow on the new ring has a stepped edge; Terra's night side shows a
  straight edge a minute after contact; the sea under the burning sky is too dark; the floor of the basin on Rust is plain.
- Light: white speckles in the shade on the pad, grey inside clouds, black ground at night, a map label over clouds.
- Last chapter: the ship is a dark shape against the two suns, is called "Postscript probe 1" after the split, and its page in the observatory is plain.
- Others: "Start elsewhere" in the pause menu, a pause after loading in mid-flight, "Program" beside "Programme", the planner's "no way" where there is one, "only just" for Firefly from Rust.

## Code layout

| Project | Role | May reference |
| --- | --- | --- |
| `Engine.*` | Simulation, math, low-level GL, window, audio device | as before |
| `Game.Craft` | Part definitions, attachment graph, staging and fuel planning | Core |
| `Game.Scripting` | The language of scripts: an interpreter that knows nothing of the game | nothing |
| `Game.Core` | Headless rules: content, flight, campaign, what scripts can read and do | Sim, Craft, Scripting |
| `Game.Rendering` | `SceneRenderer`: the game's look | Core, Engine.Rendering |
| `Game.Client` | Executable `SpaceProgram`: screens, HUD, audio, effects | everything |
| `content/core` | The base content pack | |

`Demo.*` projects stay as engine regression demos. The game does not depend on them.

Seams everything else hangs off:

- `ContentDatabase`: any `<category>/*.json`, merged across packs.
- `FlightSession`: write `Controls`, call `Tick`, read `Telemetry`, listen to `EventRaised`.
- `FlightSession.Computer`: the scripts of a flight. `GameInterface` is the list of all they can read and do; [SCRIPTING.md](SCRIPTING.md) is written from it.
- `SceneRenderer`: submit planets, meshes, plumes, sprites and lines in world doubles.
- `IScreen` and `GameServices`: one screen is active; services are shared.
- `CaptureScenes`: every visual feature adds a scripted scene.

## What is on the screen

In flight the picture belongs to the craft and the world. Whoever adds something has to say what steps back for it.

- `FlightPhases` names the part of the flight, and `Instruments` says how much of each instrument that part wants: all of it, the figures
  that matter, or a small sign at its place. Settings has three steps, Full, Calm and Bare; Calm is what everybody starts with. The pointer
  opens a sign, a pin keeps it open, F4 opens all of them, and with a pad walking the instruments does. What becomes important comes by itself.
- A control stays where it was last time, also while its neighbours are away.
- What a lesson speaks of is on the screen while it is taught. A new hint needs its line in `Instruments.Taught` and in `InstrumentsTests`.
- `OneVoice` decides who speaks: one short line at the top and one longer text at the left, alarms first, and one line for each subject.
  What was not said is in the log.
- On the map nothing covers the handles of a burn. Panels go through `GiveWay` and fade where a handle or the pointer aiming at one needs the room.
- `CalmTests` counts panels and words in each part of a flight and fails when there are too many.

## Failures and saves

- `GameApp` catches what a screen throws, `Watchman` what other threads throw. A screen says in `IScreen.Keep` how to save
  what is being played, and in `WaysOn` how the player may go on; `TroubleScreen` asks. After a failure in the simulation
  or in the middle of a decision nothing is saved, because the state may be half changed. Drawing changes nothing, so
  after a failure there everything is.
- Work on other threads reports to `Watchman.Report` when the game can do without its result. It never swallows.
- `--drill <place>` and the Pause key make each kind of failure happen in the real game.
- Every file of the player's goes through `SafeFile`: written beside the old one, flushed to the disk, then renamed. What
  cannot be read is set aside, never written over. `KillTests` kills a saving process at random moments and loads what
  is left; `SPACE_PROGRAM_KILLS=300` makes it do so more often.
- Nothing is ever sent anywhere, and reports leave out who and where the player is.

## Working rules

- Numbers that affect the simulation are `double`, SI and deterministic. World
  positions become floats only through `CameraRelative`.
- Vessel state changes go through `SimulationModeController`, body changes through
  `BodyStateController`.
- Game rules live in `Game.Core` with tests. The client holds no rules.
- Tunable values and text belong in `content/`, not in code.
- A visual change is not finished until its capture has been looked at.
- Saves must round-trip exactly; bump the version when the shape changes.
- All assets are generated by code or original, except the typeface. Nothing copied from other games. Whatever others made
  and we ship is listed with its licence in `packaging/licenses`.

## Running

```sh
dotnet run --project src/Game.Client -c Release
dotnet run --project src/Game.Client -c Release -- --list-scenes
dotnet run --project src/Game.Client -c Release -- --capture ascent /tmp/ascent.png
ALSOFT_DRIVERS=null dotnet test SpaceProgram.slnx -c Release
tools/package_linux.sh
```
