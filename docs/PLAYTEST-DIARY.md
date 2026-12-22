# Playtest diary

One career, first morning to epilogue, by the rules a player has: 24,000 crowns, the parts of the first day, nothing granted. Craft are the
stock drawings, bought once their parts are researched. Research follows the advice the research room gives. Every flight is flown tick by
tick, and the career is saved and read back between flights and in the middle of them.

**How far to trust this.** The player is a program (`tests/Game.Tests/CareerPlayer*.cs`). It proves that the career can be finished, what it
costs and what is said along the way. It does not hesitate, misread or get bored; those marks are mine, from reading the log and from
pictures of the real screens (`--capture first-days` presses the real buttons through the first three flights). Nobody has played it with
hands yet. "At the controls" is an autopilot's time: a person will need more, on the Luna landings perhaps twice as much.

Play it again (five careers, five minutes in all; logs and a loadable save per flight end up in the folder):

    SPACE_PLAY_CAREER=/some/folder dotnet test tests/Game.Tests -c Release --filter "FullyQualifiedName~CareerPlaythrough"

Without the variable only the first act is played, clean and clumsy, as part of the normal tests.

## Can it be finished?

Yes, on every path, now. **Before this playtest the two paths that let Luna go could not be**: the first launch after the Visitor failed
with "Save has no vessel", and with it the last mission and the epilogue.

| Ending | Player | Flights | Days | At the controls | Poorest | Lost | Flights for nothing |
|---|---|---|---|---|---|---|---|
| Move the moon | careful | 30 | 4,967 | 12.6 h | 30,905 | nobody | 0 |
| Bring them home | careful | 29 | 4,967 | 12.9 h | 30,905 | nobody | 1 |
| Go out and meet it | careful | 28 | 4,967 | 10.7 h | 30,905 | nobody | 0 |
| Move the moon | clumsy (20 mistakes) | 35 | 4,963 | 14.3 h | 30,905 | nobody | 5 |
| Bring them home | clumsy (19 mistakes) | 34 | 4,963 | 14.6 h | 30,905 | nobody | 6 |

The Treasury's emergency money was never needed. The clumsy player lights the next stage too early, pushes the nose over in thick air, burns
too long, brakes late. Eight of the eleven flights for nothing were the first of these. That costs rockets, and in an earlier round it cost an
engineer, but never the career.

## The first ten minutes

| | Before | Now |
|---|---|---|
| First rocket | Firefly: two solid motors | Shuttlecock: one small engine with a throttle, one parachute |
| First lesson | "Open the throttle", on a rocket that has none | The same lesson, on a rocket where it is true |
| Coming down | "That stage is spent, press Space" covers the parachute hint until the ground | "Now the parachute", when the light is green |
| First landing | 8.9 m/s, two parts lost, "What went wrong" | 7.9 m/s, whole, the extra earned, 95 % of the price back |
| First four jobs | The same Firefly straight up, four times | Three flights, two rockets; one flight does two jobs |
| Drawings in the drawer | One ready, ten with "Needs new parts" | Cheapest first, each naming what it waits for |
| Research opens on | The dearest thing one can buy | The step to the rocket the next job needs, and says so |

From the title screen to lift-off it is now eleven presses, all of them on something highlighted or named by the coach. The four lines of
introduction are the only reading. Under three minutes is likely; only a person can say.

## Flight by flight: the careful career, moving the moon

Marks: **L** lost, **B** bored, **£** broke, **S** badly surprised. A mark in brackets is one that has been dealt with since.

### Act I, one evening

**1. Up Is a Direction. Shuttlecock, 4 min.** Asked: go up 500 m. Known: Z, Space, C, from the coach. Up to 5.2 km, down under cloth
beside the pad. Paid 1,372, back 1,277, earned 7,000 and 11 science. New: everything. *(L: throttle on a solid motor. S: "What went wrong"
after doing everything right.)*

**2. Louder Than the Band and Seventy Kilometres. Firefly, 10 min.** Asked: Mach 1 below 6 km, then space. Known: the briefing says two
fireworks, Space twice. Peak 147 km. Earned 12,500 and 30 science from the jobs, more from the instruments. New: staging, the black sky, the
science panel. *(L: the science panel opened only by a key that nothing named; now a button with the key on it. L: ten instruments nobody had
brought were listed there.)*

**3. What It Is Like Up There. Firefly, 10 min.** Asked: take the temperature above 70 km and bring it home. The same rocket again, but
with something to do up there. *(S: a player who only did as told flew the thermometer through space for three minutes and brought it home
unread. The cockpit now says when a job is waiting for a reading that can be taken here.)*

**4. Sideways. Postcard, 10 min.** Asked: orbit. **This is the first hard flight, and the likeliest place to lose a player: L.** The hint
gives the turn in numbers, the coach takes over from there. The Boomerang would do as well, for 10 science instead of 24. New: weightlessness, the map.

**5. Somebody in It. Perch, 22 min, Rendell aboard.** Asked: two laps and home. The best flight of the act: she says four words and they are
worth it. Costs 11,088 of 77,773. **£ for the unlucky**: a player who loses every second rocket pays for this one several times. Over twenty
careers of that sort the act took ten flights in the middle, and 67 at worst.

**6. Go Back for It. Boomerang, 11 min.** Asked: drop a stage in orbit, draw 2 km away, come back to within 100 m.
**L: rendezvous on the sixth flight is steep.** "Everyone hates this at first" helps, and so does starting beside the thing one has to find.

**7. Something for Dr. Halloran. Postcard, 10 min.** Asked: be in flight when the rock comes down. See *The sky* below. Act II.

Day 0.4, 101,593 crowns, 76 science, about 77 minutes. Seven flights, five kinds of rocket, something new on each.

### Act II, three months

**8. Round the Back. Gnat, 18 min.** First trip to Luna. New: another world, the far side, silence. *(L: the hint taught pulling a burn about
by hand and sliding it round the orbit until the moon is there to be met. It now names the trip planner; see below.)*

**9. The Long Look. Gnat, 31 min.** Polar orbit. The hint about a small burn halfway is the best teaching in the game.

**10. Ring the Bell. Gnat, 23 min.** Hit Luna on purpose. Short, funny, and a rest from being careful.

**11. Soft Hands. Mosquito, 38 min.** The first landing. **L and S: four things at once** (legs, reference, retrograde, throttle).
I expect people to lose craft here, though neither of my players did. Hard, but this is what people buy such a game for.

**12. Weather Station. Gnat, 14 min, 85 days.** Park high, watch five rocks. **B if one does not know that time stops by itself**: the hint
says so and now names Y. The fourth Gnat in five flights.

**13. Cass, Down There. Lunar Ferry, 59 min.** 67,430 of 200,998, the first expensive launch. There, down, up, home. The longest evening so far
and it earns it.

**14, 15. A Cup of Sugar. Pantry, then Calling Card, 13 + 34 min.** Put a cupboard in orbit, visit it, dock, borrow, let go, come home. 45,880 for
both craft against 62,000 earned. It comes right after the first people on Luna, when there is money and one can fly. The mission says which
drawing the doors are in, and in which order the two go up. Skipping it costs nothing: no later job asks for docking. **L in the last hundred
metres**, I expect; there is an instrument for it, and only hands can say whether it is enough.

**16. Working Backwards. Mosquito, 35 min.** Far side, long exposure. *(L: the hint pointed at the wrong panel and the instrument was missing
from the craft it suggested.)* Then the decision whether to publish. It feels like one. Act III.

### Act III, four thousand days

**17. Somewhere to Put the Kettle. Omnibus, 42 min.** 167,826 of 263,989, three people who stay. The one launch in the game that makes a
careful player look at the account. Two pilots have to be hired for it.

**18, 19. Postcards from Rust, Combed Sand. Sandpiper, 26 + 12 min, 244 days.** One craft, two jobs, two sittings: good.

**20. Into the Kettle. Long Letter, 37 min, 455 days.** Down into the clouds of Veil until it burns.

**21. Forty-One Seconds. Long Letter, 23 min, 187 days.** Past Cinder.

**22, 23. The Big One, The Weather at Goliath. Long Letter, 23 + 72 min, 1,542 days.** Fourteen hundred days on the way. Then Goliath pulls Morsel
apart while one watches.

**24. Past the Last Light. Long Letter, 24 min, 1,558 days.** Act IV begins. **B: four Long Letters in a row**, and each is depart,
correct, wait, arrive. The planner makes them easy, not different. The dialogue carries the act; the flying does not.

### Act IV, nine hundred days

**25. First Sight. Postcard, 10 min.** One picture of something black.

**The Last Window.** Three pages, one signature. The best moment of the career.

**26. The Heel. Sandpiper, 36 min. 27. One Arm. Percheron, 31 min**, 122,726 of 157,660: **£** for anyone who had been careless.
**28. One Metre per Second. Lunar Ferry, 60 min**, Fell aboard: pull the green lever, count to ten. The three flights belong together and
the pressure is right.

**29. A contract, to pay the bills.**

**Then almost 800 days with nothing to do. B.** The programme has done all it can and waits for the sky, and that is the point of the story. The
room talks every month and the marmalade is approved. At the desk it is a few clicks. *(Before, the yard froze for most of every second here.)*

**Closest Approach.** Comes by itself while one waits. "I set the dial!"

**30. Up Is Still a Direction. Perch, 5 min.** The first flight again, with somebody new in it. Then the epilogue.

## The other two endings

**Bring them home.** Omnibus flies up empty and brings three people down (57 min): the most moving flight of the three paths. *On Paper* asks
for stone, seismometer and camera, and a craft without crew does two of the three; the careful player learnt that on Luna and had to fly again
(**S**, but the briefing had said that stones need hands). Then she goes: "Would somebody open the window, please?"

**Go out and meet it.** First a Gnat as a listening post, 12 minutes. Then *Alongside*: 120,000 crowns to accept it, 45,000 of them as an
advance, and a Long Letter that leaves two hundred days later and is four hundred and fifty on the way. 1,791 m/s to leave, two
corrections of 10 and 1 m/s, 18 minutes at the controls. Pemberton-Ash comes down with sandwiches nobody ordered. The quietest of the three
and the best written. **L: the hardest trip in the game, and the only one the planner does not know.** Nobody is aboard until it is over.

## Going somewhere: the trip planner

`;` on the map, or the button there, asks "Where to?". The world an accepted job is about stands first, with the name of the job. Then come the
dates, what each costs, "Enough to go there and come home, with 3,097 m/s to spare", and one button that sets the burn. This takes the largest
**L** out of Acts II to IV. A lesson in the cockpit points at it once a craft is in orbit with the map open.

What was missing was the briefing table: every hint about another world still taught the old way. Those for Luna, Rust, Veil, Cinder, Goliath
and Sable now name the planner. It does not offer the Visitor, which is not going round anything, so *Alongside* has to be planned by hand,
at the one place where the price of a mistake is the whole ending. The hint now says so.

## The sky

Does a player notice, know what to press, and understand?

- **First light.** Notice: yes. Time stops, two people shout. Press: *before*, a small box with "Y" and "Fireball over Terra", which one could
  take for a label. It now says "Press Y to watch" and pulses. Understand: yes, Halloran says what it means in the next breath.
- **The five strays.** Each stops the clock and has a headline. The fifth strikes Terra. In the yard one read "Something is happening. The
  observatory has the details" for all of them; now the headline itself.
- **The Visitor.** Without a craft up there it is seen from the yard, so Y does not come into it. Craft lost with Luna used to vanish
  without a word; each is now named.

## Found and fixed

Would have ended the career or spoilt its end, worst first:

1. No launch after Luna was lost, on two of three paths.
2. A career could not be saved while a craft was leaving for good.
3. Satellites left at 71 km held time at 100x for everything that came later, for years.
4. Events the story had called for never began when a parked craft was taken up again.
5. The Visitor could pass up to four days before the date in the calendar, so whoever waited for the date woke up when it was over.
6. After Luna broke, a craft whose orbit crossed her ring made the yard compute for a minute per day of waiting.

Would have lost the player:

7. The opening: four equal flights, a rocket that did not fit its lessons, a first landing called a failure.
8. Nothing between the Firefly and craft of Act III in the drawer. New: Shuttlecock, Boomerang, Perch, Gnat, Mosquito; a cheaper Postcard.
9. The coach taught orbit to rockets that cannot reach it, and raised "Out of propellant" all the way down under a parachute.
10. Research pointed at the dearest drawing. Mission hints named the wrong panel. A needed instrument was not asked for.
11. Every launch was greeted with doubts about jobs the craft was not built for.
12. A reading a job was waiting for could be missed without a word.
13. The report left out what finished jobs had paid.
14. The same joke fourteen times. Now the most heard line comes nine times in twelve hours, and it is "Burn complete".

## Still open

- **Money stops mattering for a careful player** between flight 8 and flight 17, and science from Act III on.
- **Act III is one flight four times.** It wants a second kind of voyage, or shorter ones.
- **The first orbit and the first Luna landing** are taught by text. I cannot judge whether that is enough.
- **The trip planner does not offer the Visitor**, the hardest trip in the game.
- A craft parked very low over an airless world still holds time at 100x.
- The heading reads 270 on the pad while the lesson says to lean towards 90: true for a vertical rocket, and confusing.
- The yard takes most of a second to open the first time in Act IV.

## For somebody with hands

Watch a person who has never flown to orbit, and say nothing. Do they find the hangar? Is flight 4 fun or a wall? Do they press Y at first
light? Do they land on Luna the first evening, or put it down? Does the last wait feel like waiting for something?
