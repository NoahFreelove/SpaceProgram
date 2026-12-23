# Scripts

Mods will be able to bring programs, written in Lua. This page describes the language: what it can do, where it differs from the
Lua you may know, and how much of everything a script may use.

**Not yet in the game.** The engine that runs scripts is finished and tested. What a script can ask the game, and what it can do to a
craft or a career, is the next step. Until then no mod can start a script, and nothing here has an effect in the game.

- [A first look](#a-first-look)
- [What there is](#what-there-is)
- [What is different from Lua](#what-is-different-from-lua)
- [How much a script may use](#how-much-a-script-may-use)
- [Saving](#saving)
- [When something goes wrong](#when-something-goes-wrong)
- [Fast scripts](#fast-scripts)
- [For us: how the walls are built](#for-us-how-the-walls-are-built)

## A first look

You need a text editor and nothing else. If you know Lua 5.4, you know this language. If you do not, the first half of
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
| `math` | `abs` `acos` `asin` `atan` `ceil` `cos` `exp` `floor` `fmod` `log` `max` `min` `modf` `random` `randomseed` `sin` `sqrt` `tan` `tointeger` `type` `ult`, and `pi` `huge` `maxinteger` `mininteger` |
| `utf8` | `char` `charpattern` `codepoint` `codes` `len` `offset` |
| `coroutine` | `close` `create` `isyieldable` `resume` `running` `status` `wrap` `yield` |
| Metamethods | `__index` `__newindex` `__call` `__tostring` `__name` `__len` `__concat` `__eq` `__lt` `__le` `__pairs` `__metatable`, and all of arithmetic and the bit operators |

**There is no way out.** `io`, `os`, `package`, `debug`, `load`, `loadstring`, `loadfile`, `dofile`, `collectgarbage` and `string.dump` do not
exist. A script cannot open a file, reach the network, start a program, read the clock of the computer, or see another mod's variables.

`require "name"` loads another file of your own mod, once. Names are made of letters, digits, `_` and `-`, with `.` or `/` between them.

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

Everything is counted. The count depends on the script alone, never on the speed of the computer.

| | Limit | What happens |
| --- | --- | --- |
| Work in one call | Set by the game for each kind of call | The script is stopped. `pcall` does not catch this |
| Memory | 8 MB for all scripts of a mod together | The same |
| Coroutines | 256 unfinished at a time | The same |
| One text | 512 KB | An error like any other |
| Functions inside each other | 2,000 deep | An error like any other |
| Values on the stack | 50,000, for instance from `table.unpack` | An error like any other |
| One search with a pattern | 1,000,000 steps | An error like any other |
| Source text | 512 K characters in all files | The mod's script does not load |
| Brackets, blocks and sums inside each other | 180 deep | The script does not load |
| Local variables and values in between | 250 in one function | The script does not load |

Work is counted in instructions. `x = a + b * 2` is two of them. Calling a function is one, and one more for the
function and for each value it is given; what `math.sin` does is eight. What takes longer counts as more: joining, searching and sorting are charged by the length of what they work on, tables by how much they grow,
an error by five hundred. An error that you do not catch costs a little more, for finding good words and the right line.

Memory is what your variables hold: an entry of a list takes 16 bytes, any other entry of a table 44, a text 72 and its length, an empty
table 120. Tables keep some room to grow. What you no longer use costs nothing in the long run, and you never have to clean up.

## Saving

A game can be saved while a script is in the middle of something, and loading goes on at exactly the same point: variables, tables,
functions, coroutines and all. There is nothing to do for this.

One case needs your help. When a new version of your mod has a different script, the old one cannot go on in the middle. The new one then
starts from its beginning, and of all its variables only the global table `storage` still has what was in it. So keep there what has to
survive an update:

```lua
storage.flights = (storage.flights or 0) + 1
storage.best = storage.best or {altitude = 0}
print(storage.flights, storage.best.altitude)   --> 1	0
```

`storage` is always there and begins empty. It may hold numbers, texts, `true`, `false` and tables of these. Functions and coroutines in it
are dropped when the script has changed, because they belong to the old one; metatables too.

## When something goes wrong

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

**For whoever connects it to the game**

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
