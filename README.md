# Space Program

Build rockets, fly them with real orbital mechanics, and run a small, underfunded space program in a solar
system that does not hold still. A game in the spirit of Kerbal Space Program, for Linux first, written in C#.

![A rocket on its way to orbit, with instruments around it](docs/images/ascent.jpg)

- **Fly.** Staging, drag, heat, parachutes, landings, docking. Sixteen worlds around one sun, with trips between them planned on the map.
- **Build.** 130 parts in five sizes, and 18 finished craft to start from.
- **A career with a story.** Missions, research, crew and money, in four acts. Or a sandbox with every part.
- **The sky has plans of its own.** Impacts leave craters that stay, a moon can break into a ring, and something
  massive and dark is on its way in. The engine simulates all of it.
- **Made to be changed.** The base game is a content pack, and a mod uses the same files.

| | |
| --- | --- |
| ![The hangar](docs/images/hangar.jpg) | ![The space centre](docs/images/centre.jpg) |
| ![Planning a trip to another world](docs/images/trip.jpg) | ![A moon breaking apart](docs/images/breakup.jpg) |

This is version 0.1.0: it can be played from the first launch to the epilogue, and it is [not finished](#what-is-unfinished).

## Run it

You need Linux on x86-64 with glibc 2.34 or later (Ubuntu 22.04, Debian 12, Fedora 35), Wayland or X11, and a graphics
card with OpenGL 4.6. The game needs about 100 MB of disk.

There is no download yet. With git, Python 3 and the [.NET 10 SDK](https://dotnet.microsoft.com/download) you can start it from the source:

```sh
dotnet run --project src/Game.Client -c Release
```

or make the package that would be the download, which needs no .NET on the computer it is played on:

```sh
tools/package_linux.sh                       # writes artifacts/SpaceProgram-0.1.0-linux-x64.tar.gz and its SHA-256
tar -xzf artifacts/SpaceProgram-0.1.0-linux-x64.tar.gz && cd SpaceProgram-0.1.0-linux-x64
./spaceprogram                               # play it from here,
./install.sh                                 # or put it in your menu; no root needed, ./install.sh --remove undoes it
```

`--help` lists the options. If there is more than one graphics card, the game picks the faster one; `--system-gpu` leaves
the choice to the desktop.

## Play

Choose **New career** and follow the mission in the corner: to the hangar, pick the Shuttlecock, launch. The cockpit
coaches you through the first flights. **Sandbox** gives you every part and starts on the pad, in orbit or coming down.

| Keys | |
| --- | --- |
| `W` `S` `A` `D` `Q` `E` | Pitch, yaw, roll |
| `Shift` `Ctrl` `Z` `X` | Throttle up, down, full, off |
| `Space` | Next stage |
| `T` `R` `Caps Lock` | Hold attitude (SAS), thrusters (RCS), fine control |
| `C` `G` `O` `U` | Parachutes, landing gear, solar panels, lights |
| `H` `N` `I` `K` `J` `L` | Thrusters: forward, back, up, down, left, right |
| `'` `\` | Docking: target the next craft, choose the next port |
| `M` `;` `Tab` | Map, plan a trip, focus the next object |
| `.` `,` `/` `P` | Time faster, slower, normal, pause |
| `Y` | Watch what is happening in the sky |
| `[` `]` `F` `B` `V` | Previous and next craft, parts and craft, science and missions, speed reference |
| `F5` `F9` | Quicksave, quickload |
| `F6` | The computer of the craft, and its programs |
| `F1` `F2` `F3` `F4` `F11` | Help, hide instruments, flight summary, show every instrument, fullscreen |
| Mouse | Right drag looks around, scroll zooms, click a part to operate it, click the orbit on the map to plan a burn |

Everything can be changed under Settings, Keys. The hangar has its own keys, listed there too.

### With a gamepad

Plug one in and press something: the whole game can be played with it, naming a rocket included. Prompts and lessons follow
whichever you used last. The four buttons on the right are named by where they are, since every maker prints something else on them.

| Pad, in flight | | With L1 held |
| --- | --- | --- |
| Left stick | Pitch and yaw | Pitch and roll |
| Right stick | Look around | Closer, farther |
| R2, L2 | Throttle up, down; it stays where you leave it | Full, off |
| Bottom button | **Hold** for the next stage | Parachutes |
| Left button | SAS | Science and missions |
| Top button | Map | Plan a trip |
| Right button | Back, or stop hurrying time | Watch the sky |
| Cross | Time slower and faster, thrusters (RCS), landing gear | Previous and next craft, parts, solar panels |
| Stick clicks | Fine control; speed reference | Lights; hide the instruments |
| View, Menu | Walk through the instruments; pause | Pause the clock; quicksave |

With R1 held, the cross and the four buttons point the nose, and the left stick and the triggers slide the craft for docking.
Hold L1 or R1 for a moment and the screen shows what everything does. In menus the cross moves, L1 and R1 turn pages, L2 and R2
go from room to room, the right stick scrolls, and the right button always goes back. **Settings, Gamepad** has a drawing of the
layout for every place, the hangar and the map too, and lets you change buttons, dead zone, response and directions.

On a small screen such as a handheld's the text stays full size.

## Your saves, and when something goes wrong

A career saves itself after every decision, and a flight every three minutes. The files are in
`~/.local/share/SpaceProgram` (or under `$XDG_DATA_HOME`). Earlier states are kept as well: use the clock beside a
career under **Load game**. A file the game cannot read is never written over, and one career cannot be open twice.

If the game runs into a mistake of its own, it says so and offers to go on from the last save, from before the launch, or
from the menu. It also writes a report to `~/.local/share/SpaceProgram/crash-reports`. Reports stay on your computer; the
game never sends anything anywhere. To get help, read the report, and attach it to an
[issue](https://github.com/NoahFreelove/SpaceProgram/issues) if you are happy with what it says. Your home folder, user
name and computer name are left out of it.

If the game does not start, run `spaceprogram` in a terminal. It says what is missing.

## Mods

Put a mod, as a `.zip` or a folder, into `~/.local/share/SpaceProgram/mods` and switch it on in the **Mods** screen. The game never
fetches or updates mods by itself, and one that has changed waits until you say that it is fine. Before a mod changes a career for the
first time, a copy goes into its earlier saves.
Mods are JSON, sounds, pictures and scripts. A script runs in an interpreter that has no way to your files or the network, and the Mods screen says what it
may do in the game. [The modding guide](docs/MODDING.md) has a tutorial, there are [three examples](examples/mods), and `spaceprogram --check-content` lists what is wrong with a mod.

## Program your own rocket

Press **F6** in a flight for the computer of the craft. It can fly into orbit, carry out a burn, or land on a world without air, and
you can write programs of your own, in Lua and with any text editor. [A first one has ten lines](docs/SCRIPTING.md#your-first-program).

## What is unfinished

- **Hardly anyone has played it.** A program has played the career through, [with a diary](docs/PLAYTEST-DIARY.md). Whether a
  person learns to reach orbit from what the game says is not known.
- **The middle of the career** has been rebuilt after that diary and only a program has flown it since. Each voyage of Act III now has its own
  task at the far end; the way there is still the same four steps. Money decides nothing in the first act, and a careful player ends with some to spare.
- **Graphics hardware.** It is tested on one NVIDIA card and on Mesa's software renderer. On Intel integrated graphics
  the graphics driver has hung during development, so better not try that with unsaved work open. AMD is untested.
- **Linux only.** Nobody has tried Windows or macOS, and macOS has no OpenGL 4.6.
- **Gamepads and handhelds.** A program has flown the first three missions with nothing but pad buttons. Nobody has yet held a
  real pad, or played on a handheld.
- **English only.**

## Work on it

```sh
dotnet build SpaceProgram.slnx -c Release
ALSOFT_DRIVERS=null dotnet test SpaceProgram.slnx -c Release      # silent
dotnet run --project src/Game.Client -c Release -- --capture ascent /tmp/ascent.png
```

`src/Engine.*` is the simulation and the graphics layer, `src/Game.Core` the rules, `src/Game.Scripting` the language of
scripts, `src/Game.Client` the program itself, and `content/core` the base game. Start with [where the game is going](docs/GAME-DIRECTION.md); then
[the engine and its demos](docs/ENGINE.md), [numerical decisions](PRECISION.md) and [architecture notes](ARCHITECTURE-NOTES.md).

## Licence

[MIT](LICENSE), for the code and for everything under `content/core` except the typeface. The
libraries and the typeface that come with the game have their own licences, listed in [packaging/licenses](packaging/licenses/README.txt).
