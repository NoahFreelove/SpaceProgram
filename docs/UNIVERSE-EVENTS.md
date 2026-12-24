# What happens to the solar system

Seven authored event sets in `content/core/events`, and the bolide of the sandbox. Each can be added to any running world
with `FlightSession.AddEvents(id)`; dates count from that moment. The format is
[EVENT-AUTHORING.md](EVENT-AUTHORING.md). A Terra day is 6 h and a Terra year 426 days.

Play one without a window:

```sh
WorldAtlas events visitor 850                  # timeline, outcome, cost, save check
WorldAtlas events visitor 850 luna-pushed@100  # raise a flag on day 100
WorldAtlas dates visitor 850 80                # begin on 80 different dates
WorldAtlas flight visitor 850                  # with a craft in orbit: news and frame cost
```

## first-light

A 2.2 million tonne rock, 6 km/s, 25 degrees down, travelling north-north-west. It passes
nearly over Cape Meridian at dusk and lands on the plain north of the mountains.

- Day 0.45 (local dusk; sun 9 to 11 degrees below the horizon). The set asks for local
  time, so added mid-campaign it waits for the next dusk that is at least ten minutes away.
- Above the Cape's horizon for 83 s, the last 24 of them in the air. Impact at 5.0 N 134.8 E, 56 km from the pads.
- Leaves a crater 800 m in radius and 160 m deep. The Cape is outside every hazard.

## strays

| Day | Strikes | Where | Speed | Crater radius |
| --- | --- | --- | --- | --- |
| 6 | Luna | 14 S 38 E | 8 km/s | 4.0 km |
| 19 | Terra | 15 S 60 W | 12 km/s | 2.5 km |
| 33 | Luna | 27 N 23 W | 9 km/s | 3.2 km |
| 52 | Luna, facing Terra | 6 S 27 W | 10 km/s | 9.0 km |
| 88 | Terra | 38 N 20 E | 13 km/s | 4.8 km |

Raising `stray-five-deflected` before day 88 cancels the last. Nothing lands within
400 km of the Cape. Luna has procedural craters of every size, so a saved crater can be
found by its place, not by being the only one.

## ring-maker

On day 10 Morsel, Goliath's innermost moon, comes apart into two fragments (Crumb 18%,
Shard 7%) and 1000 ring pieces between 12.3 and 22.7 thousand km. The inner edge clears
Goliath's air by 6,400 km and the outer edge stays inside Forge's orbit. All pieces are
still there 2000 days later. The seed was checked against 40 start dates.

## visitor

A black hole with mu 2e12 (0.57 of Terra). It is found about two years out on an ellipse
of 1.2e11 m, e 0.987, and passes 1000 km from the centre of Luna, inside Luna's orbit,
at 17.8 km/s relative to it. It comes no closer to Terra than 9,400 km. Luna's fluid Roche distance from it is 1530 km.

| Day | |
| --- | --- |
| 0 | Found. Appears on the map as an ordinary, very eccentric body |
| 836.9 | 115,000 km from Terra: an n-body window opens for Terra, Luna and the Visitor |
| 837.2 | Closest approach |
| 837.4 | Window closes after 11,600 s. Luna breaks into Luna Minor (40%) and a 900-piece ring at 5.9 to 8.7 thousand km |
| 838.4 | Leaving, still bound; its period is about 25 Terra years |

Measured afterwards: Terra's semi-major axis 13,600 to 13,660 Mm, e 0 to 0.005, year 0.67%
longer. Every date from 0 to 2950 days tried (80) ends the same way. The date shifts by up
to 6.5 days, because the encounter waits for Luna to be in the right place.

**Saving Luna.** Raise `luna-pushed` after the discovery and at least 80 days before the
passage. Luna gains 1 m/s along its orbit and by then is elsewhere: tested with the push
at days 100, 400 and 700. Luna's month ends up to 10% longer and its orbit slightly
eccentric; Terra is still moved. `luna-breaks` is then skipped with `event-expired`.

A craft in flight is integrated during the window, at up to 100x. That is about two
minutes at full warp, 2.4 ms a frame with one craft. Circular orbits before and after, from
one run (radius from the body's centre):

| Orbit | Afterwards |
| --- | --- |
| Terra, 680 km (80 km up) | e 0.002, periapsis 78 km up |
| Terra, 1200 km | e 0.003 |
| Terra, 2600 km | e 0.005 |
| Terra, 5000 km | a 5093 km, e 0.02 |
| Terra, 9000 km | a 11,200 km, e 0.37 |
| Luna, 230 km | escapes Luna Minor |
| Luna, 600 km | a 6970 km, e 0.87 round Luna Minor |

Craft return to rails by themselves when the window closes, if they can coast. One parked
at exactly 80 km cannot: it now dips under Terra's 80 km physics altitude, stays integrated
and holds the world to 100x until it is raised. Craft standing on Luna are set adrift when
it breaks (`VesselOrphaned`).

## Worlds that collide

Three sets for the sandbox only. No story uses them. The first two have their date on the calendar, for the light: Luna comes down at dusk
seen from Cape Meridian, and Pebble in the late afternoon of Rust. Whoever starts after the date gets them counted from the start.

| Set | What | Begins | Contact | What is left |
| --- | --- | --- | --- | --- |
| `luna-falls` | Luna into Terra | 21 h | 5.7 h later, 3 km/s, sine 0.65 | Terra melts and grows by 3.6 km, its day gets shorter, a ring of 1.9e19 kg from 750 to 1740 km from the middle |
| `pebble-falls` | Pebble into Rust | 7.6 h | 1.5 h later, sine 0.4 | A basin 83 km across. Rust keeps its name, ground and air |
| `moons-meet` | Pebble into Dray | 2 min after the start | 3 h later, about 0.5 km/s, sine 0.2 | Pebble is gone, Dray melts and stays about where it was, and the pieces go round Rust |

The key that follows events (Y) takes a good seat by itself, and the clock slows down ninety seconds before. For the craft: 6,000 km over Terra or on the way to it, 900 km over Rust. The glow of molten Terra destroys a lander of 20 parts at 1,500 km and below, takes
parts off it at 2,000 km, and leaves it whole from 3,000 km.

## Together

All four can run in one world from the same day, and a test does that with a save in the
middle. Two rules for new sets: only one n-body window can be open at a time (others wait),
and massive fragments should not be left on crossing orbits. Two that drift into each
other's spheres cause later events to be refused; that is why Luna leaves one large piece.
