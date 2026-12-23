# Playtest diary

One career, first morning to epilogue, by the rules a player has: 24,000 crowns, the parts of the first day, nothing granted. Craft are the
stock drawings, bought once their parts are researched. Research follows the advice the research room gives. Every flight is flown tick by
tick, and the career is saved and read back between flights and in the middle of them.

**How far to trust this.** The player is a program (`tests/Game.Tests/CareerPlayer*.cs`). It proves that the career can be finished, what it
costs and what is said along the way. It does not hesitate, misread or get bored; those marks are mine, from reading the log and from
pictures of the real screens (`--capture first-days` presses the real buttons through the first three flights). Nobody has played it with
hands yet. "At the controls" is an autopilot's time: a person will need more, on the Luna landings perhaps twice as much.

Play it again (six careers, six minutes in all; logs and a loadable save per flight end up in the folder):

    SPACE_PLAY_CAREER=/some/folder dotnet test tests/Game.Tests -c Release --filter "FullyQualifiedName~CareerPlaythrough"

`SPACE_PLAY_SEED=<number>` deals another sky and other luck. `SPACE_PLAY_FROM=<save>` with the test `ASavedCareer…` plays on from any of those saves, and `SPACE_SURVEY=<number>` with the test
`MoneyAndScience…` plays that many careers of each kind on paper, by dice, and prints how the prices sit. Without the variables only the
first act is played, clean and clumsy, as part of the normal tests.

This is the second edition. The first found that the career could be finished and that its middle sagged: one flight four times in Act III,
money that decided nothing for ten flights, and 800 empty days before the end. Acts II to IV have been changed for it and flown again.

## Can it be finished?

Yes, on every path, now. **Before this playtest the two paths that let Luna go could not be**: the first launch after the Visitor failed
with "Save has no vessel", and with it the last mission and the epilogue.

| Ending | Player | Flights | Days | At the controls | Poorest | Lost | Flights for nothing |
|---|---|---|---|---|---|---|---|
| Move the moon | careful | 32 | 4,963 | 12.3 h | 30,905 | nobody | 0 |
| Bring them home | careful | 32 | 4,963 | 12.7 h | 30,905 | nobody | 1 |
| Go out and meet it | careful | 31 | 4,963 | 10.6 h | 30,905 | nobody | 0 |
| Move the moon | clumsy (18 mistakes) | 35 | 4,965 | 15.2 h | 30,905 | nobody | 4 |
| Bring them home | clumsy (18 mistakes) | 35 | 4,965 | 15.6 h | 30,905 | nobody | 5 |

The Treasury's emergency money was never needed. The clumsy player lights the next stage too early, pushes the nose over in thick air, burns
too long, brakes late. Six of the nine flights for nothing were the first of these. That costs rockets, and in an earlier round it cost an
engineer, but never the career.

Nine saves from careers of the first edition, taken between flight 4 and flight 29, were played on to the epilogue as well.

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

**A Good Year.** 166,437 crowns, and four people who know what to do with them: three masts on the hill (75,000), a school behind the workshop
(60,000), a second hut on Luna (50,000), or umbrellas (50,000, and 85,000 back when the world wants umbrellas). Nobody says that this is
about Act IV. It is: the masts take 50,000 off *Alongside*, the school 25,000 off the arm that pushes Luna, the hut gives its people longer
to come home. It waits until one can pay. *(£, on purpose: the careful player had to choose for the first time in eleven flights.)*

**12. Weather Station. Gnat 2 again, 3 min, 85 days.** Park high, watch five rocks. The ship that took the pictures is still at Luna and
only has to climb. *(B: it was the fourth Gnat in five flights. It is now none. Time stops by itself; the hint names Y.)*

**13. Cass, Down There. Lunar Ferry, 59 min.** 67,430 of 147,797, and it hurts more than it did, because of the school. There, down, up,
home. The longest evening so far and it earns it.

**14, 15. A Cup of Sugar. Pantry, then Calling Card, 13 + 34 min.** Put a cupboard in orbit, visit it, dock, borrow, let go, come home. 45,880 for
both craft against 62,000 earned. It comes right after the first people on Luna, when there is money and one can fly. The mission says which
drawing the doors are in, and in which order the two go up. Skipping it costs nothing: no later job asks for docking. **L in the last hundred
metres**, I expect; there is an instrument for it, and only hands can say whether it is enough.

**16. Working Backwards. Mosquito, 35 min.** Far side, long exposure. *(L: the hint pointed at the wrong panel and the instrument was missing
from the craft it suggested.)* Then the decision whether to publish. It feels like one. Act III.

### Act III, four thousand days

**17. Somewhere to Put the Kettle. Omnibus, 42 min.** 167,826 of 240,788, three people who stay. Two pilots have to be hired for it.

**18, 19. Postcards from Rust, Combed Sand. Sandpiper, 26 + 12 min, 244 days.** One craft, two jobs, two sittings: good.

**20. Into the Kettle. Plumb Line, 58 min, 455 days.** The ship stops in orbit round Veil, leans down towards the clouds and lets go of a
stone with a thermometer in it. Then it has to be flown out of the way again, because it is falling too, and only after that does one ride
the stone. The stone is too weak to be heard at home, so the ship has to be in earshot while it talks. It reached the ground, still talking.
The first flight in the game with two craft that need each other. A plain probe that falls in, as before, still does the job without the extras.

**21. Forty-One Seconds. The same ship, 10 min, 211 days.** What was a mother ship has enough left to be thrown on to Cinder.

**One Long Table.** Everything measured so far, and one question to ask it: how is Luna put together, or where has the thing been before? Each
is 200 science and 40,000 crowns and shuts the other out. Or Professor Ostrander buys it, for 45,000. The answers come back in Act IV.

**22. The Big One. Long Letter, 31 min, 1,564 days.** The old flight, once. It now has to stop there.

**23. The Weather at Goliath. The same ship, 4 min, 10 days.** It is in orbit when Goliath pulls Morsel apart, and near enough to see it lean.
**24. Crumb. 6 min.** Then it goes up to the larger piece. **S for a person, I think, in the good sense**: there is a moon on the map that was not
there last week.

**25, 26. Past the Last Light. Steelyard, then Clydesdale, 15 + 32 min, 1,512 days.** The kitchen scales that will weigh the Visitor are too
heavy for one rocket. They go up first; a tug comes after, takes them on the nose, and pushes. The second docking of the career, and the
first that does something no single launch could. *For whoever cannot dock, a Long Letter alone still reaches Sable*, without the scales, and
without "weighed well", which makes Act IV cheaper and one of its dates earlier.

So the act is now a drop, a swing, a stop, a seat in the front row and an assembly. **(B): the getting there.** Depart, correct,
wait, arrive was in every one of them, and no amount of cargo changed that. See *The way there* below.

### Act IV, nine hundred days

**27. First Sight. Postcard, 10 min.** One picture of something black.

**The Last Window.** Three pages, one signature. The best moment of the career.

**28. The Heel. Sandpiper, 37 min. 29. One Arm. Percheron, 35 min**, 122,726 of 201,667: **£** for anyone who had been careless.
**30. One Metre per Second. Lunar Ferry, 60 min**, Fell aboard: pull the green lever, count to ten. The three flights belong together and
the pressure is right. *The Roof*, between them, has a third answer now: sell the insurers the sea tables, 70,000 crowns for 400 science.

**Then 860 days.** The programme has done all it can and waits for the sky, and that is the point of the story. What happens in them:

| Days before | |
|---|---|
| 600 | **31. One Spare Seat. Charabanc, 25 min.** Pemberton-Ash has signed for rockets for years and never sat in one |
| 500 | *The Coast.* Forty thousand people live by the sea. Lift them all (65,000), eleven streets (24,000 and 250 science, if one went to look at Crumb), or a leaflet |
| 390 | *Soft Covers.* Give everything we know away as a book (500 science), or a thin one with a cut-out moon (120), or not now |
| 270 | *The Small Ones.* Four of its companions arrive first. Y, or sleep through it |
| 150 | *Where to Stand.* People have begun to come. Send them home, open the gate, or an ordinary shift |
| 55 | *One Sentence.* What the radio is to say |

Between them the room talks by distance and not by month: the calendar with the lighthouse, the hut's football, who has bought a dog. Nobody has
to do any of it. Four questions are four clicks, unanswered ones settle themselves, and only the seat is a flight. Of 28 waits, six have
nothing in them at all (two to eight, by path), and I left those. *(B before. Whether it feels like waiting for something, only a person can say.)*

**Closest Approach.** Comes by itself while one waits. "I set the dial!"

**32. Up Is Still a Direction. Perch, 5 min.** The first flight again, with somebody new in it. Then the epilogue, which remembers every
one of those answers.

## The other two endings

**Bring them home.** Omnibus flies up empty and brings three people down (57 min): the most moving flight of the three paths. *On Paper* asks
for stone, seismometer and camera, and a craft without crew does two of the three; the careful player learnt that on Luna and had to fly again
(**S**, but the briefing had said that stones need hands). Then she goes: "Would somebody open the window, please?"

**Go out and meet it.** First a Gnat as a listening post, 12 minutes. Then *Alongside*: 120,000 crowns to accept it, 70,000 with the masts on
the hill, 45,000 with the masts and a weight to five figures, and 45,000 back as an advance; and a Long Letter that leaves
two hundred days later and is four hundred and fifty on the way. 1,791 m/s to leave, two
corrections of 10 and 1 m/s, 18 minutes at the controls. Pemberton-Ash comes down with sandwiches nobody ordered. The quietest of the three
and the best written. *(L: it was the hardest trip in the game, and the only one the planner did not know. It does now.)* Nobody is aboard until it is over.

## Going somewhere: the trip planner

`;` on the map, or the button there, asks "Where to?". The world an accepted job is about stands first, with the name of the job. Then come the
dates, what each costs, "Enough to go there and come home, with 3,097 m/s to spare", and one button that sets the burn. This takes the largest
**L** out of Acts II to IV. A lesson in the cockpit points at it once a craft is in orbit with the map open.

What was missing was the briefing table: every hint about another world still taught the old way. Those for Luna, Rust, Veil, Cinder, Goliath
and Sable now name the planner. The Visitor is not going round anything, so for *Alongside* the panel offers dates that put a craft in its way in
time for the job, says how fast it will go by, and says when it is too late. The mission is flown in the tests by that panel alone.

## The way there

Added after the second edition: strays, small bodies that a craft with a camera notices on the way and can go by for some fuel. The design is in
[GAME-DIRECTION](GAME-DIRECTION.md#the-way-there-strays). Six careers each were flown under three skies (seeds 7, 21 and 104). All 18 reach the
epilogue. The three careful ones under one sky fly the same Act III, so for this question they are three samples and not nine.

| Act III and IV, by sky | Clock stopped | Gone by | Price | Science read | Regretted |
|---|---|---|---|---|---|
| careful, 7 | 7 | 4 | 549 m/s | 235 | 1 |
| careful, 21 | 9 to 11 | 3 | 478 m/s | 231 | 0 |
| careful, 104 | 5 to 6 | 4 | 452 m/s | 168 | 0 |
| clumsy, two careers under each | 20 in all | 9 in all | 151 to 229 m/s each | 0 to 183 a career | 1 |
| takes no notice | 1 to 6 | 0 | 0 | 0 | 0 |

**Is it another crossing each time?** On the way to Rust there were two under the first sky, one under the second, none under the third. The long
way to Sable brought between three and six. The careful player went by about half of what it was asked about. All of these stopped the clock; the ones that did
not are only in the list on the map.

**What was regretted.** A second stray on the way to Rust was 42 science and cost the extra for arriving with full tanks, 6,000 crowns. And a clumsy player
spent 226 m/s on the way to Veil; the ship then ran dry in its last seconds of burning for Cinder, and another had to be sent, for 49,470. That is the
choice as it was meant. A person who is told the price will want to know what it is a price *of*, and only the fuel left and the cost of stopping are said.

**What it opens.** Of the six careful careers that kept the table, four asked it both questions. The other two signed for one as soon as they were back from
Veil, and met their third stray only on the way to Sable. Under the same two skies the career that let the table wait until Act IV got both.

**Whoever takes no notice** ends within a day and within ten crowns of the same books under each sky (116,250 crowns, 722 science). The clock does stop for them,
up to six times in a career, and one press of the warp key goes on.

**Old saves.** Five saves from before the strays, taken between flight 14 and flight 27, were played on to the epilogue.

**What the other skies showed besides.** A clumsy career hangs on luck. Under the third sky the two took 104 flights each and asked for emergency money three
and seven times, where twice is what the test allows. No stray had a part in it: all but one of 68 flights for nothing were a stage lit too early, a nose pushed over in thick
air or one press of Space too many, and an Omnibus lost costs 166,000. The program was also mended twice: it flew one contract for ever that its rocket was 80 crowns
too dear for, and stopped earning while it saved for an Omnibus.

## Money and science

Twenty-four careers of each kind on paper, before and after. "Decides" means that on the morning of a launch the account did not reach for the
rocket and everything else that was on offer.

| Money decides, by act | I | II | III | IV |
|---|---|---|---|---|
| careful, before | 0 % | 0 % | 50 % | 64 % |
| careful, now | 0 % | 27 % | 67 % | 60 % |
| average, before | 0 % | 24 % | 51 % | 83 % |
| average, now | 0 % | 45 % | 79 % | 89 % |
| clumsy, before | 5 % | 88 % | 77 % | 97 % |
| clumsy, now | 5 % | 90 % | 96 % | 98 % |

All 72 finish, as before. Relief money: careful and average never, clumsy 5 careers of 24 (it was 4), twice at most.

Science decides at 83, 100, 88 and 90 % of a careful player's launches (83, 100, 83 and 85 before). In Act III and IV that is no longer only the tree:
the table, the sea tables, the streets and the book ask for 1,350 between them. On paper that bites. In the careers that were flown it does not
quite: they bring home more than the dice assume and have about 1,700 to 2,200 over once the tree is bought, so what decides there is what
shuts out what, and not the price.

**What got worse.** A clumsy player needs 24 launches for Act III where it took 13, and has 36,000 in the account there and not 80,000. The new voyages
are dearer to lose, and one that fails half the time loses them. The way without docking is there for that, and the paper player takes it when poor.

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
14. The same joke fourteen times. Now the most heard line comes ten times in twelve hours, and it is "Burn complete".

Found on the second round, flying the new voyages:

15. The trip planner offered burns that led through a planet: 1,207 m/s to Forge, by way of 4,400 km below the clouds of Goliath.
16. A lander or a probe let go from its ship vanished from the books when the flight ended.
17. A craft left in a ring of debris held time at 100x for every later voyage.
18. A satellite drifting past the parking orbit cancelled the warp to a burn 240 days off.
19. Astronauts whose capsule burned up came home with bruises.

## Still open

- **A crossing with nothing on it is still one press of a key.** One in twelve to Rust and nearly half of those to Goliath are like that.
- **Clumsy careers under another sky go broke more often** than the ones that were balanced for.
- **Money decides nothing in Act I**, and a careful player who goes out to meet the Visitor ends with 179,000 to 214,000 crowns and nothing to buy.
  It was 221,000 before the strays. The Lost Property Office takes 39,600 of it and 1,600 a month, and Lost Property gives 28,000 back.
- **Science piles up on that path and on "Bring them home"**: 1,400 and 2,000 at the end. The tree is bought out by flight 22. Strays
  made it 50 to 220 more, although asking the table both questions takes 100 more than asking one.
- **It is longer.** Two or three more flights, six more questions, three more craft in the drawer, and a third more text in the game than before
  (26,600 words where there were 19,700; one career shows a part of it).
- **Plumb Line costs 58,984**, more than anything before it but the Ferry and the Omnibus, and a beginner's first one may well be lost.

## For somebody with hands

Watch a person who has never flown to orbit, and say nothing. Do they find the hangar? Is flight 4 fun or a wall? Do they press Y at first
light? Do they land on Luna the first evening, or put it down? Do they let the stone go at the right moment, and do they know why it went
quiet if not? Do they dock at all, and if not, do they find the other way to Sable? Does anybody regret the umbrellas? Does anybody turn
for the first stray, do they know afterwards what it cost them, and is the fifth still a choice or already a habit? Does the last wait
feel like waiting for something?
