# Proposal: mods that cannot hurt the player

Written 2026-12-22 against commit `e34d82b`. Research only; no game code was changed.
Claims about the outside world carry a link and the source's date. [Appendix D](#appendix-d-what-could-not-be-verified)
lists what could not be checked.

**Decided 2026-12-22.** Noah said yes to all seven decisions below, "and real scripting": step 4 is wanted for its own sake and does
not wait for the conditions under "What would change my mind". Its sandbox, limits and tests stand as written. Mods can no longer
replace fonts (finding F1). Still open: the address for security reports.

**Changed 2026-12-23.** Scripts are written in Lua and run in an interpreter of our own, not in WebAssembly. Why, and what would reverse it, is
[at the end of step 4](#decision-of-2026-12-23-an-interpreter-of-our-own).

**Built.** Step 1, and since 2026-12-23 step 2. What it is like for players and authors is in [the modding guide](MODDING.md).

## Summary

**Recommendation.** Keep mods as data, and make data able to do more. Do not run mod authors' C#, in any
form. In order:

1. **Make "data only" true.** Fix the loader, add limits, add a safe mode. Small. Do it now.
2. **Put the player in charge of mods.** Turn each one on or off, install from a zip, record in every
   save which mods it used. Small to medium.
3. **Rules and formulas.** Mods can say "when this happens, if this holds, do that", with small
   arithmetic formulas and saved variables of their own. Medium.
4. **Programs, only if real mods prove we need them.** WebAssembly modules in a separate locked-down
   process. Large, with permanent upkeep. Not approved by accepting this document.

**Why.** A mod that is data can only do what we wrote a verb for, so the boundary is our own small, testable
code. The tempting alternative, C# with a list of permitted calls, failed badly this year.
*People Playground*, which checked and compiled C# mods, was hit by two worms in 2026. The second
deleted players' files, Valve wiped every C# mod from its Workshop, and the developer is replacing the
system with Lua. On 20 December *Space Station 14*, a carefully built C# sandbox, published
four critical escapes.

**The uncomfortable part.** Our current mods are not harmless. A mod containing only a font file crashes
the game inside native code whose own authors say never to give it untrusted fonts. That is the kind
of bug that can become "runs the attacker's program", although I only demonstrated the crash. More
than a dozen other data-only mods hung the game, exhausted memory or stopped it starting, and there
is no way to turn a mod off from inside the game.

**Cost.** Steps 1 to 3 need no new packages. Together they are about the size of the existing content and event
code. Step 4 adds a native library with 94 published security advisories this year, seven of them critical.

**Decisions needed** (details at the [end of Part 4](#decisions-only-you-can-make)):

| | Decision | My answer |
| --- | --- | --- |
| 1 | Do step 1 now, and stop mods replacing fonts? | Yes |
| 2 | Rule out mod-supplied C#, source or compiled, for good? | Yes |
| 3 | Lift the "author-written expressions are permanently out" rule for small formulas? | Yes |
| 4 | Agree now on what would justify step 4, without approving it? | Yes |
| 5 | May a mod permanently change a career save? | Yes, after an automatic backup |
| 6 | No downloading or automatic updating of mods by the game? | Agreed, none |
| 7 | Who answers a security report, and what do we promise players? | You; wording proposed below |

---

## Part 1. What we have now

I read the mod path as someone who has persuaded a player to install a folder. I then built a copy of the
game outside the repository and ran hostile mods against it. "Confirmed" means I saw it happen.
"Read" means the code says so but I did not run it. "Suspected" means a plausible next step I did not
prove.

### Findings, most serious first

| # | Finding | Severity | Status |
| --- | --- | --- | --- |
| F1 | A mod can replace the interface font, which goes to a native parser that does not check its input | **High** | Crash confirmed; running code suspected |
| F2 | Several mods make the game unable to start or reach its menu, and nothing in the game can switch a mod off | Medium | Confirmed |
| F3 | Links, pipes and devices inside a mod folder are followed: hang, memory exhaustion, reads outside the mod | Medium | Confirmed |
| F4 | No limit on file size or number of files | Medium | Confirmed |
| F5 | Numbers without upper bounds in sounds and parts: endless loop or memory exhaustion | Medium | Confirmed |
| F6 | Career rules with a zero interval loop forever | Medium, not reachable from the game yet | Read |
| F7 | An extreme event tolerance ends in an uncaught exception during flight | Medium | Suspected |
| F8 | Saves do not record which mods made them; mods change careers permanently | Medium | Read |
| F9 | Later mods silently override earlier ones; names and authors are unchecked text; the first folder wins a contested id | Low | Read |
| F10 | Image and model loaders are not reachable from mods today, but would be unsafe if connected | High if connected | Read |

**F1, the font.** `Fonts.Load` takes `assets/fonts/*.ttf` from the last mod that has it
(`src/Game.Client/Ui/Fonts.cs:109`) and hands the bytes to Dear ImGui (`Fonts.cs:122`), which
uses the C library stb_truetype. Its header reads: "NO SECURITY GUARANTEE -- DO NOT USE THIS ON
UNTRUSTED FONT FILES. This library does no range checking of the offsets found in the file, meaning
an attacker can use it to read arbitrary memory"
([source, v1.26](https://codebrowser.dev/imgui/imgui/imstb_truetype.h.html)). I changed two offsets in
a copy of our font and the game died with a segmentation fault. **Fix:** load fonts from the core pack only.
It is a very small change in where the file is looked up.

**F2, no way back.** The game failed before or at the main menu with: a folder named `core`; a sound id
containing a zero character; an unreadable subfolder; a mod that removes `systems/sol` or
`parts/command-S`; a capsule `lengthMeters` of 1e9. The Mods screen only lists
mods, and there is no `--no-mods` option. A player must find and delete the right folder by hand.
`docs/MODDING.md:98` promises "A mistake in a mod never stops the game", which is not true today.
**Fix:** catch everything per mod, protect a short list of entries the game needs, and add safe mode.

**F3, special files.** `File.ReadAllText` and a recursive search
(`src/Game.Core/Content/ContentDatabase.cs:81`, `:142`, `:145`) follow symbolic links (files that point
at other files). A link to `/dev/zero` exhausted memory, a named pipe hung startup, and two
links to their own folder made the search explode. A link to a private file is read, and its first
word appears in the error message. That is only shown to the player, and the game has no network code to
send it anywhere. **Fix:** skip links, refuse empty and oversized files before opening them, cap depth.

**F4 and F5, no ceilings.** A 300 MB JSON file used over 8 GB. A sound with `repeat: 2147483647`, a crackle
`rate` of 1e300, a room `size` of 200000, or an 88 KB recording claiming 2 samples a second each
exhausted memory or never finished (`SoundSynth.cs:125` and `:268`, `Dsp.cs:124` and `:30`, all under
`src/Game.Client/Audio/Synth/`). A fuel tank 300,000 km long passed our own checker, then exhausted memory when
the hangar drew it (`src/Game.Craft/PartRules.cs:75`, `src/Game.Client/Visuals/PartModels.cs:194`).
**Fix:** an upper bound beside every lower bound, and a size limit on every file.

The full list with line numbers and fixes is in [Appendix A](#appendix-a-loader-findings-in-detail).

### What already holds

- Asset names with `..` or an absolute path are refused.
- JSON nested 100,000 deep is refused, as are infinite numbers in parts and unknown properties.
- Mods cannot choose the name or place of any file the game writes.
- The game never starts a program, opens a link, uses the network or loads an assembly. I searched for all four.
  *(Since then: it shows a message box of the desktop when it has no window to say something in, and it starts itself again when the player asks for it on the Mods
  screen. `NothingToReachTests` names these two places and fails if there is ever a third.)*
- Authored events and terrain have sensible limits throughout. They are the model for the rest.
- The WAV loader checks every length it reads.

### What happens when a mod is removed

Flights carry copies of their parts and events, so most still load. A career quietly drops the
missions and contracts of the missing mod. When a save does fail, the player is told it "may need a
mod that is not installed" (`src/Game.Client/Screens/GameFlow.cs:28`) but not which one, because the save does not know.

---

## Part 2. The options

A **sandbox** is a boundary that holds even when the code inside is actively trying to get out. The
useful question for each option is: *what stops a malicious mod, and who fixes it when that fails?*

Two facts about this game narrow the choice.

**Warp rules out calling mods every tick.** The simulation ticks 50 times a second. At 1,000,000x warp
and 60 frames a second, one frame covers about 16,700 simulated seconds, or 833,000 ticks. Even a call
costing a millionth of a second would take most of a second per frame, whatever the
technology. Mods must be called on events and at a slow, fixed beat in simulated time.
In physics flight (at most 100x) a frame covers at most about 83 ticks, which is affordable.

**Determinism is a requirement on the host.** Any language can be made repeatable if it
has no clock, no private randomness, a fixed order of calls, and a stopping rule that counts *work
done* instead of *time passed*. A time limit alone breaks reproducible saves, because a
slower machine stops at a different place. One existing limit to know about: .NET's `Math.Sin` and similar call the
platform's C library, and ["the exact result … may differ between different operating systems or
architectures"](https://learn.microsoft.com/en-us/dotnet/api/system.math.sin). Our simulation already uses
them, so bit-identical results are only certain on the same platform. Formulas would neither fix nor
worsen that.

### Comparison

| Option | What stops a malicious mod | Work and memory limits | Repeatable | What modders can make | Cost to us | Verdict |
| --- | --- | --- | --- | --- | --- | --- |
| **Data with rules and formulas** | Only our verbs exist. We maintain it | Known when the file loads | Yes, by design | Parts, worlds, missions, events, hazards, economy changes | Medium, no packages | **Do it** |
| **Lua in C#** (Lua-CSharp, MoonSharp) | Leaving out dangerous libraries, plus a bug-free interpreter | Work: partial. Memory: no | Achievable with care | Almost any game logic | Medium | Not as a security boundary |
| **JavaScript** (Jint; ClearScript with V8) | The same. V8 is native code | Jint: good but cooperative | Achievable with care | Almost any game logic | Medium | Not as a security boundary |
| **WebAssembly** (Wasmtime) | A separate memory the guest cannot leave. Maintained by a security team | Both, built in | Yes, documented settings | Almost any game logic; needs a compiler | Large, frequent updates | **The step 4 candidate** |
| **Separate OS-sandboxed process** | The operating system | Yes, by the OS | Only if we run it in lockstep | Depends on what runs inside | Large, per platform | Second wall for step 4 |
| **Restricted C#** (allow-list) | A list of permitted calls and a perfect checker. We maintain it | None built in | Hard to enforce | Nearly anything | Large and permanent | **No** |
| **Full-trust assemblies** | Nothing | None | No | Anything | Small to build | **No** |

Versions, licences and maintenance are in [Appendix B](#appendix-b-the-candidates-in-detail).

### Things widely believed to be sandboxes that are not

- **Loading plugins with `AssemblyLoadContext`.** It separates versions, not trust. Microsoft: ["Untrusted code
  cannot be safely loaded into a trusted .NET
  process."](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support)
- **.NET's old permission system and AppDomains.** Gone. The permission calls that remain can ["perform no
  action at runtime"](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/5.0/code-access-security-apis-obsolete)
  (page updated 2026-03-30). Microsoft's advice is to [use operating system
  boundaries](https://learn.microsoft.com/en-us/dotnet/core/porting/net-framework-tech-unavailable).
- **C# with an allow-list.** *Space Station 14* [checks](https://docs.spacestation14.com/en/robust-toolbox/sandboxing.html) compiled code against a 2,255-line list. On 2026-12-20
  it published four critical escapes: [one](https://github.com/space-wizards/RobustToolbox/security/advisories/GHSA-wfhg-pr7r-pww6),
  [two](https://github.com/space-wizards/RobustToolbox/security/advisories/GHSA-8q9x-vq3m-3j6x),
  [three](https://github.com/space-wizards/RobustToolbox/security/advisories/GHSA-x832-cr9w-6gfx),
  [four](https://github.com/space-wizards/RobustToolbox/security/advisories/GHSA-7x66-4hp4-fp3v).
  The third is the telling one: a method *added in .NET 9* landed in a class the list had already allowed, and opened a
  new hole. Every .NET upgrade would reopen our review.
- **Script engines in "safe" mode.** Jint, a well-run JavaScript engine for .NET, fixed a [critical
  escape](https://github.com/sebastienros/jint/security/advisories/GHSA-w2w8-h26g-7qx3) on 2026-11-30 that
  worked even in its hardened profile. It needed the host to expose an ordinary .NET object such as an empty
  dictionary. Its [own guide](https://sebastienros.github.io/jint/guide/untrusted-code) says it is "not an
  operating-system security boundary". MoonSharp's [sandbox
  page](https://www.moonsharp.org/sandbox.html) is a checklist, not a guarantee.
- **Virus scanning and popularity.** See Part 3. Both have let malware through. A signature says who sent a file, not that it is safe.
- **"It is only data."** See F1. *Factorio* also had a bug where merely [previewing a crafted save
  file](https://github.com/Valentin-Metz/writeup_factorio) ran code (fixed in 1.1.94, 2023-10-30).

### WebAssembly deserves a fair description

WebAssembly is a compact format for compiled programs, built for running untrusted code. A guest sees only its
own block of memory and the functions we hand it. Wasmtime, the main engine outside browsers, can count
work ("fuel"), cap memory, and [documents the settings for repeatable
runs](https://docs.wasmtime.dev/examples-deterministic-wasm-execution.html). Nearly all of the guest's state is
one block of bytes, so saving and restoring it exactly is practical.

It is also not a fit-and-forget wall. Wasmtime published [94 advisories in
2026](https://github.com/bytecodealliance/wasmtime/security/advisories) up to today, seven of them critical. By my reading three of
those seven touch the plain setup we would use. [Two](https://github.com/bytecodealliance/wasmtime/security/advisories/GHSA-grwg-pjfq-cww7) of [them](https://github.com/bytecodealliance/wasmtime/security/advisories/GHSA-wpp4-fx5c-2pjv) were published with fixes on
2026-12-04, but the .NET package with the fixes came on 2026-12-19, fifteen days later. Another December bug let a guest
[do far more work than its fuel showed](https://github.com/bytecodealliance/wasmtime/security/advisories/GHSA-pv4f-cfmc-gph7). Between August 2025 and May
2026 the [.NET package](https://www.nuget.org/packages/Wasmtime) had no release at all. The long count
partly reflects how hard the project looks for its own bugs, which is a good sign, but we would have to ship every fix quickly.

So WebAssembly belongs inside a second wall: a separate process that the operating system denies files
and network. On Linux that is bubblewrap (the tool under Flatpak) or the kernel's Landlock and seccomp filters. Bubblewrap
calls itself ["not a complete, ready-made sandbox"](https://github.com/containers/bubblewrap), so the policy would be ours. On Windows it would be an
[AppContainer](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation). Each platform is separate work.

---

## Part 3. What happened elsewhere

| Game | How mods run | What went wrong | What it teaches |
| --- | --- | --- | --- |
| **People Playground** (Unity, C#) | C# source, checked and compiled by the game | Two worms in 2026. The [second](https://studiominus.nl/ppg-september-incident), on 21 September, spread through automatic updates, deleted personal files and published account data. The blocked type was reachable by reflection once a player had marked the mod trusted | Checking C# fails. A "trust this mod" button is the hole |
| **Space Station 14** (.NET) | Compiled C# against an allow-list | Four critical escapes published 2026-12-20 | Even an expert team cannot close the list |
| **Cities: Skylines II** | Full-trust C# | An author's account was hijacked and [a malicious DLL shipped as an update](https://paradoxinteractive.com/games/cities-skylines-ii/news/traffic-breach-statement) (October 2024). Every upload was already virus-scanned | A trusted author is not a trusted update |
| **Cities: Skylines** | Full-trust C# | [A modder's updater could run "arbitrary code at any time"](https://www.kaspersky.com/blog/cities-skylines-malicious-mods/44004/), and mods sabotaged listed users (2022). About 50 affected | Never let a mod fetch more code |
| **Slay the Spire** (Downfall) | Full-trust Java | [Developer's Steam account hijacked](https://www.bleepingcomputer.com/news/security/game-mod-on-steam-breached-to-push-password-stealing-malware/) on 2023-12-25; a password stealer was served for about an hour | The same, in one hour |
| **Minecraft Java** | Full-trust Java | [fractureiser](https://github.com/trigram-mrp/fractureiser/blob/main/docs/2023-06-08-meeting.md) (June 2023) stole logins, used them to infect popular mods and copied itself into every mod on disk. In 2025 a [fake-mod campaign](https://research.checkpoint.com/2025/minecraft-mod-malware-stargazers/) was "undetected by all antivirus engines" | With full trust, one infected mod infects the rest |
| **RimWorld** | Data plus full-trust C# | [Two malicious mods in May 2026](https://www.gamespark.jp/article/2026/05/26/166919.html); [eleven suspected fakes removed after 30 November](https://outsidergaming.com/rimworld-workshop-malware/), at least eight flagged as malware by a fan-run database | Copies of real mods are the bait. Volunteers noticed |
| **Dota 2** | JavaScript in V8 | V8 was a [build from 2018 and not sandboxed](https://www.gendigital.com/blog/insights/research/dota-2-under-attack-how-a-v8-bug-was-exploited-in-the-game); four custom modes exploited it (reported 2023-02-08) | An unpatched engine is worse than none |
| **Factorio** | Restricted Lua | Two escapes: [loading a C library](https://nvd.nist.gov/vuln/detail/CVE-2017-11615) (2017) and [Lua's bytecode loading](https://memorycorruption.net/posts/rce-lua-factorio/), fixed in 1.1.101 (published 2024-06-29) | Leave out both features. Each was a bug with a fix |
| **Garry's Mod** | Restricted Lua | The ["cough" worm](https://www.pcgamer.com/garrys-mod-cough-virus-is-cured-but-it-could-have-been-worse) spread through the engine's file sending (April 2014) | The hole was the engine function beside the sandbox |
| **Space Engineers** | C# against an allow-list | [Uses a whitelist](https://github.com/malware-dev/MDK-SE/wiki/The-Anatomy-of-a-Script); player reports describe scripts reading server files in 2015 | Same design as above |
| **Roblox** | Luau, a hardened Lua | Bytecode loading and unsafe libraries removed; [says plainly](https://luau.org/sandbox/) it "isn't formally proven" | Honest wording, and continuous work |
| **Kerbal Space Program** | Full-trust C# plugins | I found no confirmed malware. A 2014 usage-statistics plugin caused a [long privacy argument](https://forum.kerbalspaceprogram.com/topic/73893-modstatistics-103-anonymous-mod-usage-statistics-now-for-public-distribution) | Being lucky is not a design |

### What the pattern says

**Hijacked accounts and automatic updates do the damage.** Cities: Skylines II, Downfall, fractureiser
and both People Playground worms all rode on something players already trusted. Approving a mod once says nothing about its
next update, and Steam's standard Workshop [has no curation](https://partner.steamgames.com/doc/features/workshop) anyway.

**Warnings do not protect people.** In a [2012 study of Android
permissions](https://research.google/pubs/android-permissions-user-attention-comprehension-and-behavior/), 17% of
participants looked at the permission screen and 3% could answer all the questions about it. Microsoft gave up on the
"Enable content" button and [blocks Office macros from the internet
outright](https://learn.microsoft.com/en-us/microsoft-365-apps/security/internet-macros-blocked). People
Playground's worm needed players to click "trust", and they did. So our design has no such button: **a permission
that could harm the player should not exist, rather than be asked for.**

**Limited capability works.** The restricted-Lua games had real bugs, but each was one bug with one
fix. In the full-trust games every incident was the system working as designed.

**Factorio is the best model for a simulation game.** Its [Lua is made
deterministic](https://lua-api.factorio.com/latest/auxiliary/libraries.html): file and clock access are removed, iteration follows insertion order,
and random numbers are the game's own. Each mod gets [one saved table](https://lua-api.factorio.com/latest/auxiliary/storage.html) that may hold only plain values.
Step 3 copies all of this.

**Hashes and dependencies.** CKAN, the KSP mod manager, can record a [SHA-256
hash](https://github.com/KSP-CKAN/CKAN/blob/master/Spec.md) per download. A hash proves the file is the one that was
listed. It does not prove the listed one was safe.

---

## Part 4. Recommendation

### The threat model

*We protect* the player's files, accounts and other programs, their ability to start the game, and their saves.
*From* a malicious mod author, a hijacked author account, a tampered download, and an honest author's mistake.
*We accept* that a mod can make its own game ugly, unbalanced or rude; that it can spoil a career it was allowed into,
though a backup exists; that a mod can waste time up to a limit; and that we cannot protect someone who installs an unofficial loader.

The promise to players would be: **"A mod can change the game. It cannot read your files, use the network or start programs."**

### Step 1. Make "data only" true

Fonts from core only. Links skipped, special and oversized files refused, totals capped. Every number in a mod
gets an upper bound. Any exception while loading or using a mod is charged to that mod. Entries the game cannot start
without may be patched but not removed, and an invalid patch falls back to core. A `--no-mods` option, plus a
marker file so that a start which crashed leads to "Start without mods?" next time.

*Modders gain* real error messages instead of crashes, and a checker (`--check-content`) that tests sounds, music, looks and
credits too. *Size:* small. Changes in about ten existing files and one new test file of hostile mods.

If you want the smallest useful piece first: fonts from core, `--no-mods` and the catch-all.

### Step 2. The player is in charge

**Built 2026-12-23.** Version requirements on dependencies are the oldest version that will do, and nothing more. Labels are *Content*, and *Scripts* with what they may do in plain words.

- **On and off** for each mod. New mods start off.
- **One file.** A mod can be installed from a zip. We read it entry by entry with limits, as
  [Microsoft advises for untrusted archives](https://learn.microsoft.com/en-us/dotnet/standard/io/zip-tar-best-practices),
  which also removes links and special files as a problem.
- **A fingerprint.** We store a SHA-256 hash of each mod when it is switched on. If the files change, it is switched off
  until the player confirms. No automatic updates.
- **Saves know their mods.** Id, version and hash. A failed load names the missing mod and offers to continue without
  it. The first time a mod touches a career, the save is copied.
- **Conflicts are visible.** "Tea Trolley changes 2 things that Better Capsules also changes."
- **Labels, not prompts.** The Mods screen says what each mod contains: *Content*, *Rules*, later *Programs*. The game works this
  out from the files; the author does not declare it.

*Modders gain* version requirements on dependencies, and mods that are one file to share. *Size:* small to medium. One save
format step, one screen, one archive reader.

### Step 3. Rules and formulas

A rule is a trigger, a condition and a list of actions. Much of this exists: career triggers, conditions, `setFlag`, `addFunds`,
`startEvents`, and the event vocabulary. This step makes them work for any mod during flight, adds **variables** that belong to
the mod and are saved, and adds **formulas**.

A formula is one line of arithmetic over named values: `+ - * /`, comparisons, `and`/`or`/`not`, `if(a, b, c)`,
and about fifteen functions. There are no loops, no functions of your own and no text handling. It therefore always
finishes, and its cost is known when the file loads.

```json
{ "id": "boil-off", "every": { "seconds": 3600 },
  "when": "tank.isCryogenic and vessel.sunlight > 0",
  "do": [ { "drainPropellant": "tank.propellantKg * 0.0008 * vessel.sunlight" } ] }
```

*Example mods this allows:*

- **Boil-off.** Cold propellant slowly escapes in sunlight, so long trips need shaded tanks.
- **Comet season.** While a flag is up, craft above 200 km risk a random hit each hour. The office radios a warning first. The dice come from the save.
- **Lean years.** Grants shrink as reputation falls, contract pay rises with distance, and the accountant has opinions about both.

*Size:* medium, and the largest of the three. The existing event parser, which has the same job of being strict, is about 370
lines. I would expect two to three times that, plus tests at least as large.

### Step 4. Programs, if they are ever needed

For logic that rules cannot express: an ascent autopilot, a contract generator with real structure, an in-game
flight computer. The default design is WebAssembly through Wasmtime, plain modules only, with no built-in system access, inside an
OS-sandboxed process. Authors would write Rust, C or AssemblyScript. A friendlier route is to run a script language's
interpreter *inside* the WebAssembly guest, as [Figma does with
QuickJS](https://www.figma.com/blog/an-update-on-plugin-security/) (2019-10-02). Authors then write text, and a bug
in the interpreter stays inside the guest. Our stack rules bar native build tools, so that interpreter would have to be a prebuilt upstream file.

*Size:* large: a new native package, a helper process, a sandbox policy for each platform, a stable interface, documentation, and
a commitment to ship engine fixes within days. **Start only when** all three hold: at least three wanted mods cannot be made
with rules; someone will own the updates; and the .NET package is shipping fixes promptly.

### Decision of 2026-12-23: an interpreter of our own

*Taken by the contractor on delegated judgement, after Noah's "yes and real scripting". It replaces the design above for the first version.
Noah can overrule it. Only `src/Game.Core/Scripts` depends on it.*

Scripts are text in Lua 5.4, without the parts that reach outside. An interpreter of our own runs them, in ordinary safe C#: no `unsafe`, no reflection, no generated
code, no package. It is described in [SCRIPTING.md](SCRIPTING.md).

**Why not WebAssembly**

- *Authors.* People who write mods want to change a line in a text editor and try it. WebAssembly asks them to install a compiler first. An interpreter inside the guest would have
  solved that, at the price of both.
- *Upkeep.* Wasmtime is a native library with 94 advisories in a year. It needs a helper process, a sandbox policy for each platform, and somebody who ships fixes
  within days, for as long as anyone plays. This is a game with one owner.
- *What a mistake costs.* A mistake in a native engine can run the attacker's code. In an interpreter written in safe C#, whose scripts only ever hold its own few kinds of value,
  it is a wrong value or an exception we catch.
- *What we need anyway.* A save in the middle of a flight has to hold the script exactly as it stands. Our own machine keeps its calls as data and can write them down. A WebAssembly engine
  keeps them on a native stack.

**What it costs.** About 5,000 lines that are ours to maintain. Speed: 100 to 500 million simple instructions a second. A compiled WebAssembly module would be several times faster; I have not
measured by how much. Ours is enough for guidance and missions, and not for a mod that wants to simulate air flow. There is no second wall: the interpreter runs inside the game.

**What can still go wrong.** .NET itself may have a hole. And we may count something wrong: then a script could make the game slow or large, though it still could not leave. Work and memory
are therefore tested against what .NET really did, with hostile scripts and random damage.

**What would reverse it**

- Mods people want that are too slow in this, by a factor and not by a few per cent. Then WebAssembly comes back as a second way to write a script, behind the same interface to the game.
- A way out of the interpreter that comes from its design and not from a slip. Then scripts are switched off until they run in a process of their own.
- Multiplayer, or scripts that a server sends. Then a second wall is needed whatever runs inside it.
- Keeping the interpreter right taking more time than keeping a library up to date would.

**Built 2026-12-23: the interface to the game.** [SCRIPTING.md](SCRIPTING.md) has it. It differs from the table below, which was written for WebAssembly:

- *Scripts can fly.* The way a pilot does, through the controls and the rules for them. They never touch positions, orbits or modes, so the simulation stays the only judge of what is possible.
- *Players can write programs without a mod.* These fly and speak, and cannot touch the career.
- *Money and science stay in the data.* A script writes a note into the career, and a mission of the same mod pays. So everything that a mod can give is in files the player and `--check-content` can read.
- *A mod says what its scripts may do* (`Fly`, `Speak`, `Career`, `Events`). The player reads it before switching the mod on, and anything else is refused, also when another mod changes the entry.
- *Damaging or draining a part* is not there. No script that was written so far needed it.
- *Units* are in the guide and not in the names: `flight.altitude`, not `flight.altitudeMeters`. Whoever writes a controller types these names a lot.

### The interface and its limits

| | |
| --- | --- |
| **May read** | Time, altitude, speed, orbit figures, body, sunlight, part and tank state, career money, reputation and flags, its own variables. All in SI units, with the unit in the name (`altitudeMeters`) |
| **May ask for** | Messages, dialogue, flags, career actions, authored universe events, drain or damage of a part, switching a part on or off |
| **Never exists** | Files, network, programs, the real clock, other mods' variables, direct position, velocity or orbit changes, a craft's simulation mode |

**How it respects the invariants.** A rule never touches the simulation. It reads a snapshot taken at a tick and queues
requests. The requests run at the end of that tick, in a fixed order (mod order, then rule id), through the code that
does the same job today. `SimulationModeController` and `BodyStateController` stay the only doors. Values are doubles.
Each mod has its own random stream derived from the save's seed, so removing one mod does not change another's dice.
Timers count simulated time from tick numbers, and never depend on the warp the player chose.

**Limits.** All of them count work. Proposed starting values, to be tuned by measurement:

| Limit | Value |
| --- | --- |
| JSON file / all JSON in a mod / files in a mod | 1 MB / 32 MB / 5,000 (our largest core JSON file is 25 KB) |
| Formula | 256 operations, 32 levels deep |
| Rules in a mod / variables / actions per firing | 256 / 256 / 16 |
| Fastest repeating rule | Every second in physics flight; every 10 minutes otherwise |
| Rules setting off other rules | 8 deep, then stopped |

**When a mod misbehaves.** The rule stops, the flight goes on, and one line appears: *"Boil-off stopped: 'drainPropellant'
gave a value that is not a number. The flight continues without it."* The Mods screen has the details and an off switch. The stop is
stored in the save, so a reload behaves the same. If a mod stops the game from starting, the next start offers safe mode.

### Tests that would prove the boundary

1. **Hostile mods.** Every finding in Part 1 becomes a failing test first. Each must end with the game running, the mod named, and time and memory under a ceiling.
2. **Damaged files.** Thousands of random edits to core JSON and WAV files. No crash, hang or runaway memory.
3. **Nothing to reach.** A test that inspects our own assemblies and fails if game code gains a call that starts a program, opens a socket or loads an assembly.
4. **Formulas always end.** Random formulas finish within their counted cost and never throw.
5. **Repeatable.** The same save and inputs with mods give byte-identical saves, with a save and load in the middle and with mod folders renamed or created in another order. The same rules fire at the same simulated times at any warp.
6. **Independence.** Removing one mod leaves another's variables and dice unchanged.
7. **Step 4 only.** Guests that loop, grow, recurse, trap or ask for a missing function are stopped at the same point every run. From inside the helper process, opening a home file or a socket fails. The build fails if the engine has a known security fix we have not taken.

### The strongest argument against this

Data mods will not produce the mods KSP is loved for. Its autopilots and aerodynamics replacements ([MechJeb](https://github.com/MuMech/MechJeb2),
[kOS](https://github.com/KSP-KOS/KOS), [FAR](https://github.com/dkavolis/Ferram-Aerospace-Research)) are C# programs. If rules feel too weak, someone will
use a general .NET mod loader such as [BepInEx](https://github.com/BepInEx/BepInEx) and players will install that. They would then have full trust and
no protection, which is worse than an official sandbox. This is real. My answer is that step 3 covers most of what an
event-driven game needs, step 4 is designed and waiting, and People Playground shows the opposite mistake costs the whole modding community its work.

### What would change my mind

- **Three wanted mods that rules cannot express.** Start step 4.
- **An unofficial code loader becoming popular.** Start step 4 sooner.
- **Multiplayer, or content sent by a server.** Players no longer choose their mods, so everything here needs a stricter review first.
- **Rules growing loops and functions.** That is a bad programming language arriving by accident. Stop and do step 4.
- **Microsoft shipping a supported in-process sandbox for .NET.** Reconsider C#. I found no sign of one.

### Decisions only you can make

1. **Do step 1 now, and stop mods replacing fonts?** *Yes.* The loss is that no mod can restyle the lettering. A checked font format could return later.
2. **Rule out mod-supplied C#, source or compiled, permanently?** *Yes.* This is where the evidence is clearest.
3. **Allow formulas?** The 2026-08-02 amendment in `CLAUDE.md` says "Embedded interpreters, plugin assemblies,
   and author-written expressions remain permanently OUT", and the December amendment did not mention expressions. *Yes, lift it for formulas that cannot loop*, and keep the rest.
   Without this, step 3 still works with fixed numbers and is noticeably weaker.
4. **Agree the conditions for step 4 now?** *Yes, as written above.* Approving the package, native library and upkeep stays a separate decision.
5. **May mods permanently change a career?** *Yes, after an automatic copy of the save.* Forbidding it would rule out story mods.
6. **How do players get mods?** *A folder or a zip they fetched themselves.* No in-game download and no automatic updates. If a catalogue comes later, it should be
   a plain web page listing hashes, with a way to report and withdraw a mod. Author signatures are worth adding then, not before.
7. **Who handles a security report, and what do we promise?** *You, at a published address, with the promise worded as above.* Do not make the promise before step 1
   ships. Our own download should also get a published hash; today `tools/package_linux.sh` produces none.

---

## Appendix A. Loader findings in detail

Paths are under `src/`. "Run" means confirmed by running a copy of the game or its tools with a hostile mod.

| # | Where | What a mod does | Result | Fix |
| --- | --- | --- | --- | --- |
| F1 | `Game.Client/Ui/Fonts.cs:109`, `:122` | Ships `assets/fonts/Inter-Regular.ttf` with altered table offsets | Run: segmentation fault in native code. A shortened font also crashes (`Fonts.cs:77`) | Look fonts up in the core pack only |
| F2a | `Game.Core/Content/ContentDatabase.cs:78`, `:87`, `:99` | Folder named `core`, or pack id `core` | Run: unhandled exception at start. A mod's problem is reported as core's | Decide "is core" by location, not by name |
| F2b | `ContentDatabase.cs:225`, called from `Game.Client/Audio/SoundBank.cs:40` | Sound id containing a zero character | Run: crash at start | Allow only letters, digits, `.`, `-`, `_` in ids |
| F2c | `ContentDatabase.cs:138`, `:142` | Unreadable subfolder; the search is outside the `try` | Run: crash at start | Move it inside; ignore unreadable folders |
| F2d | `Game.Client/Screens/FlightScreen.cs:46`, `Game.Core/Vehicles/PartCatalog.cs:25` | Removes `systems/sol` or `parts/command-S`, or makes the capsule 1e9 m long | Run: the menu crashes, so the Mods screen is never reached | Protected entries; fall back to core; safe mode |
| F2e | `Game.Client/Screens/InfoOverlays.cs`, `CreditsOverlay.Draw` | Credits entry without title or lines | Run: no problem reported, crash when Credits opens | Validate every category when loading |
| F3a | `ContentDatabase.cs:81`, `:145` | Link to `/dev/zero`; named pipe | Run: memory exhausted; hangs forever | Skip links; refuse files of size zero, which is what pipes and devices report; read at most the cap |
| F3b | `ContentDatabase.cs:142` | Two links to their own folder | Run: search still going after 20 s | Do not follow links; cap depth |
| F3c | `ContentDatabase.cs:145` | Link to a file outside the mod | Run: read, first word shown in the problem text | Skip links. `ResolveAsset` (`:220-229`) compares path text only and needs the same check |
| F4 | `ContentDatabase.cs:145` | 300 MB JSON file | Run: 28 s, over 8 GB, then out of memory | Size limits per file and per mod |
| F5a | `Game.Client/Audio/Synth/SoundSynth.cs:125` | `repeat: 2147483647` | Run: out of memory | Upper bounds in `SoundDefinition.Validate` (`:156-166`) |
| F5b | `SoundSynth.cs:268-278` | Crackle `rate: 1e300` | Run: never ends. In the game this occupies a worker thread for good | Bound the rate; cap the number of hits |
| F5c | `Synth/Dsp.cs:124` | Room `size: 200000` | Run: out of memory | Bound the size |
| F5d | `Synth/Dsp.cs:30` | 88 KB WAV claiming 2 samples a second | Run: out of memory | Accept 8,000 to 192,000 only |
| F5e | `SoundSynth.cs:192`, `SoundDefinition.cs:165` | `partials: [[]]`; `layers: null` | Run: uncaught exception. In the game, sounds after it are silently missing | Check shape; widen the catch at `SoundBank.cs:69` |
| F5f | `Game.Craft/PartRules.cs:75`, `Game.Client/Visuals/PartModels.cs:194`, `:198` | Tank 3e8 m long | Run: the checker says "no problems", then out of memory in the hangar | Upper bounds for every size and mass |
| F5g | `Engine.Sim/StarSystemValidator.cs` | 20,000 bodies | Run: accepted by the checker. Effect in flight suspected | Cap the number of bodies |
| F6 | `Game.Core/Campaign/Campaign.cs:273-289`, `:333`; `Definitions.cs:86-91` | `monthDays: 0`, `contractRefreshDays: 0`, a huge `advanceDays`, `maxStrategies: 0` | Read: endless loop. The career is not reachable from the client yet | Validate `CampaignRules`; cap the wait |
| F7 | `Engine.Sim/EventScenario.Shape.cs:24`, `AdaptiveNBodySolver.Integration.cs:60` | Event tolerance near zero | Suspected: exception through `FlightSession.Tick`, uncaught | Set a floor; end the event window on failure |
| F8 | `Game.Core/Flight/FlightSession.Saves.cs:20`; `Campaign.cs:202-224` | Changes a career; is then removed | Read: no record of mods. Missions dropped without notice (`Campaign.cs:65-77`) | Step 2 |
| F9 | `ContentDatabase.cs:84-85`, `:158-170` | Copies another mod's id, name or author; overrides its entries | Read: first folder alphabetically wins; no notice of overrides | Conflict list; show the folder and hash beside the name |
| F10 | `Engine.Rendering/TextureLoader.cs`, `GltfMeshLoader.cs` | Not connected to mods today | Read: see below | See below |

**Before mods get textures or models (F10).** StbImageSharp is an automatic translation of C that uses raw memory,
and its [own README](https://github.com/StbSharp/StbImageSharp) now calls StbImageNext "the safe and recommended
alternative". Check the width and height in the header before decoding, since a tiny file can claim a huge picture. SharpGLTF's
folder reader joins the file name from inside the model to the folder without checking that the result stays inside (decompiled
version 1.0.6), so a model can name `../../` files. Accept only self-contained `.glb` files, or supply our own reader.

## Appendix B. The candidates in detail

Versions are from nuget.org on 2026-12-22.

| Package | Latest stable | Licence | Notes |
| --- | --- | --- | --- |
| [LuaCSharp](https://github.com/nuskey8/Lua-CSharp) | 0.5.8, 2026-10-25 | MIT | Active, not yet 1.0. No built-in budget: the documented hook raises an error the script can catch, and the README says it "cannot enforce a strict per-state memory limit". `load` accepts bytecode by default, the door used in Factorio. The interpreter uses unchecked memory access for speed |
| [MoonSharp](https://www.moonsharp.org/) | 2.0.0, 2016-10-14 | Own terms, see its LICENSE file | Source still changes; no stable release in ten years |
| [NLua / KeraLua](https://github.com/NLua/NLua) | 1.7.9 / 1.4.11, 2026 | MIT | The original C Lua, with C memory risks |
| [Jint](https://github.com/sebastienros/jint) | 4.18.2, 2026-11-30 | BSD-2-Clause | Best limits of the in-process engines, all cooperative. Safe only if no .NET object is ever passed in |
| [ClearScript](https://github.com/ClearFoundry/ClearScript) (V8) | 7.5.1.1, 2026-09-04 | MIT | Full V8: fast, native, needs constant updates |
| [Wasmtime](https://github.com/bytecodealliance/wasmtime-dotnet) | 51.0.2, 2026-12-19 | Apache-2.0 with LLVM exception | Exposes fuel, memory limits and NaN control. Upstream has [two-year support releases](https://docs.wasmtime.dev/stability-release.html), but the .NET package stops at 48.0.2 on that line while the December fixes are in 48.0.11. On Windows with .NET 9 or later, [a guest fault can end the whole process](https://github.com/bytecodealliance/wasmtime-dotnet/issues/374) (open) |
| [WACS](https://github.com/kelnishi/WACS) | 0.18.1, 2026-12-12 | Apache-2.0 | WebAssembly in pure C#. Attractive, but young, almost all by one author, and I found no documented work limit. Its own figure for the interpreter is 6 to 7% of native speed |
| [NCalc](https://github.com/ncalc/ncalc) | 7.7.0, 2026-12-08 | MIT | Formula library. [CVE-2026-55254](https://github.com/advisories/GHSA-3w5p-95mh-gq75): `99999999999999!` never finished. A reason to write our own small evaluator, where every operation has a fixed cost |

**Performance.** I measured nothing and built no prototype. The step 3 design avoids the question: at the fastest permitted
beat, 1,000,000x warp needs about 28 runs of a rule per frame. Before step 4, measure the cost of a call into Wasmtime and of a round trip to
a helper process.

**Linux process sandbox.** Bubblewrap ran an empty program here in about 5 ms (Ubuntu 26.04, bubblewrap 0.11.1). It is not installed
everywhere, and Ubuntu [restricts the kernel feature it needs](https://documentation.ubuntu.com/security/security-features/privilege-restriction/apparmor/) to
approved programs. It had a [setup-time escape](https://github.com/containers/bubblewrap/security/advisories/GHSA-pxhw-h44j-8pfx) fixed in 0.12.0
(2026-08-26). [Landlock](https://docs.kernel.org/userspace-api/landlock.html) lets a process restrict itself without privileges. We would
need system calls from C#, but no native code of our own.

## Appendix C. Details for step 3

- **Evaluation order.** Triggers are collected during a tick. At its end, rules run in mod load order, then rule id. All conditions and
  formulas read the same snapshot. Actions run afterwards in the same order. An action whose target is gone is recorded and skipped, as authored events do now.
- **Repeating rules** fire at `start + n * period`, worked out from the tick number and never by adding up time. The scheduler already splits long steps at events.
- **Numbers.** Doubles only. A result that is not finite stops the rule. No rounding is hidden from the author.
- **Units.** Names carry units, and the checker knows them, so adding `altitudeMeters` to `propellantKg` is reported when the mod loads.
- **Functions.** `min max clamp abs sign floor sqrt pow exp log sin cos atan2 lerp curve` and `random()`, which draws from the mod's saved stream.
  `curve` looks up a table of at most 64 points.
- **Save data per mod.** Id, version, hash, variables (numbers, true/false, short text), random state, stopped rules. Data for a missing mod is kept
  untouched, so reinstalling it continues where it left off. Saving, loading and saving again must still give identical bytes.
- **Implementation.** A list of operations run over a fixed-size stack, in ordinary C# with no `unsafe`, reflection or generated code. The worst outcome of a bug
  is then a wrong number or an exception that we catch.

## Appendix D. What could not be verified

- **F1 as code execution.** I showed an out-of-range read that kills the process. I did not try to turn it into more.
- **F6 and F7** come from reading. **F5g** was only tested against the checker.
- **KSP's rules for add-ons.** The forum blocks automated reading, so I make no claim about them. "No confirmed malware" means that I searched and found none.
- **Space Engineers in 2015.** From search results quoting player posts; I could not open the thread. The whitelist itself is documented.
- **People Playground.** The exact .NET weakness is not described in the text I could read. The account is the developer's own, in the linked page and
  the game's [Steam posts](https://steamstore-a.akamaihd.net/news/externalpost/steam_community_announcements/1844751498221566) of 1 February to 27 November 2026.
- **RimWorld, late 2026.** The findings come from a fan database and press. The outlet found no independent analysis and had no reply from the developer or Valve.
- **Downfall.** How the account was taken is the developer's own guess: a stolen login token, which two-factor login did not stop.
- **Factorio's documentation** did not load directly. I read archived copies for versions 2.0.30 and 2.0.73.
- **Other 2026 Workshop cases** (Wallpaper Engine in June, Meccha Chameleon maps in July) are left out of the table because I could only read summaries.
- **Which Wasmtime advisories would affect us** is my reading of the seven critical texts, not a statement by the project.
- **Size estimates** are comparisons with existing code, not measurements.
