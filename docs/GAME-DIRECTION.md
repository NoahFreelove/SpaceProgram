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

## Where it stands

The career can be played from the first morning to the epilogue on all three endings, by a program so far:
[the playtest diary](PLAYTEST-DIARY.md) has the flights, the marks and what is still open. Trips between worlds,
rendezvous and docking are planned on the map. The game looks after itself when something fails (see *Failures and
saves* below) and comes as a [package](../tools/package_linux.sh) that needs nothing installed.

What matters most next: a person at the controls, above all in Acts II to IV, which were rebuilt after the first diary;
something to do on the way between worlds; Intel and AMD graphics.

## Code layout

| Project | Role | May reference |
| --- | --- | --- |
| `Engine.*` | Simulation, math, low-level GL, window, audio device | as before |
| `Game.Craft` | Part definitions, attachment graph, staging and fuel planning | Core |
| `Game.Core` | Headless rules: content, flight, campaign | Sim, Craft |
| `Game.Rendering` | `SceneRenderer`: the game's look | Core, Engine.Rendering |
| `Game.Client` | Executable `SpaceProgram`: screens, HUD, audio, effects | everything |
| `content/core` | The base content pack | |

`Demo.*` projects stay as engine regression demos. The game does not depend on them.

Seams everything else hangs off:

- `ContentDatabase`: any `<category>/*.json`, merged across packs.
- `FlightSession`: write `Controls`, call `Tick`, read `Telemetry`, listen to `EventRaised`.
- `SceneRenderer`: submit planets, meshes, plumes, sprites and lines in world doubles.
- `IScreen` and `GameServices`: one screen is active; services are shared.
- `CaptureScenes`: every visual feature adds a scripted scene.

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
