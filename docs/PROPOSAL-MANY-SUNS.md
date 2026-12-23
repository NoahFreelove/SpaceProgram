# Many suns, and somewhere to put them

Written 2026-12-23, before the work. The owner asked for several suns, other galaxies and new planets in the base game, drawn
better the nearer one is. This settles how; the sections of PRECISION.md have the numbers.

## What stays as it is

The career plays in `sol`. Its file, its saves, its flown paths and its sky do not change. Everything here is new data or a branch
that a system with one sun never takes, and it costs such a system nothing.

## One tree, with a point for two to go round

A system stays one tree of bodies, each kept relative to its parent. What is missing is a parent for two suns. A body may now be a
**barycentre**: it has no mass or size of its own, only the relative orbit of its first two children, "the pair". Their masses decide the
rest. With M the sum of both, each goes round the point at `a · other/M`, on opposite sides, with the same period. For that its orbit has
to carry `other³/M²` as gravitational parameter rather than the parent's M; that is the one place where the two differ.
An author writes one orbit, so the pair cannot be written wrongly.

- Everything else below a barycentre is an ordinary child that feels M: a planet with two suns.
- Either of the pair may be a barycentre again: two close suns, and a third far away.
- The heavier one's sphere of influence reaches past the point between them and stops short of the other, whose own is smaller by `mass^0.4`.
  The empty point is always covered, so no craft can fall into a hole that is not there. That holds up to an eccentricity of 0.8 for very
  unequal suns and 0.2 for equal ones; the loader refuses more.
- Between planets nothing changes: a double planet is the same thing with smaller numbers.

## Distances

| | |
| --- | --- |
| Close pair | about 3e9 m apart, a turn in days. Worlds go round both from 3 to 4 times that distance outwards |
| Suns one can fly between | about 4e11 m, up to 1e12 m |
| Stars of the night sky | light years, light only |

4e11 m is a decision between three things. A craft leaves a sun at 5 km/s or so and loses most of that on the way out, so the flight takes 7e7 to
1.2e8 s: one or two minutes at the highest warp, on the fuel of a craft that stands on the shelf. Positions measured from the
root are 0.06 mm apart, a hundredth of a pixel on a craft seen from five metres. And the other sun is a very bright star that throws a faint
light at night, which is what one wants of it. The first draft said 1.2e12 m. That flight took fifteen minutes, because time grows with the
distance to the power of one and a half. At 1e13 m it would be hours, and the craft would begin to tremble. True light years are out of reach in both ways.

So the frame stays what it is: positions are composed in doubles from the root and pass the one conversion. The loader warns
beyond 8.8e12 m, where doubles are a millimetre apart. The cube at five metres from Phase 1 is repeated at the farthest sun.

There is no galactic root with stars as its children. It would have to pull at nothing, and a tree whose root pulls at nothing has no
orbits. Suns that belong together are bound to each other, as real ones are. Everything farther away is sky.

## Light

A body with a `luminosity` (the Sun is 1) is a sun; a root that says nothing is one, so older systems keep working. Each world is lit by the two suns that are
brightest there: colour, strength, day and night, air, cloud, rings and eclipses each for itself. A craft throws two shadows, on Low one.
Solar panels add up every sun they see. One sun standing before the other hides it.
The second sun is a branch on a uniform in every shader, so a world with one sun does what it did.

## Near and far

A star is one drawing at every distance: light is spread over what a pixel can show, so a sun shrinks to a point without a step in
brightness. The surface (grains, spots, darker limb, prominences, corona) comes in with the size of its features in pixels. What kind of
star it is says the look file.

A galaxy is a cloud of light with a shape. The same function draws it in three places: baked into the sky from where the system
stands, inside or out; as a smudge in the sky of the others; and live, when the map is pulled out beyond the last orbit. Its finer parts come in with
their size in pixels. `sol` keeps the sky it has, with the Kitchen as one more star in it, and joins the galaxy only when the map is pulled out.

A system says where it is: a galaxy and a place in it, in light years. Systems near each other are stars in each other's sky.

## Places

| System | Idea |
| --- | --- |
| The Kitchen | Salt and Pepper, a close pair, with worlds that have two sunsets and two shadows. A red dwarf, Pilot Light, goes round both, 4e11 m out: the sun one can fly to, with a world that always turns it the same face and a cold one that is easy to stop at |
| Piccadilly | One hot blue star 5,200 light years from the middle of our galaxy, where it is never quite dark. Haymarket is a wide dry pavement between red mesas, Regent a blue giant with a thin ring, its moon Busker keeps throwing sulphur about, and Last Train comes by on a long orbit with a gap in it five kilometres deep |
| Land's End | A white star and a spent one above the rim of another galaxy, the Catherine Wheel, which fills the night. Mizzle is green under cloud from pole to pole, Longships has black rock and white water, its moon Lantern is all ice, and Doldrum is so flat and smooth that the galaxy lies in it upside down |

A place must be somewhere the numbers allow: warmth by luminosity and distance, worlds of a pair outside its unstable zone, moons well
inside the Hill sphere. Tests run the pairs through the n-body solver.

## What it will not do

- Events that change masses or pull worlds about need a tree with one sun. In a system with a pair they are given up, as hopeless ones are now.
- A third sun gives no light of its own to a world, only to the sky.
- The trip planner goes from world to world, also from sun to sun within a system. A sun itself is no place to travel to.

## Order

1. Engine and light. 2. Detail by distance for stars and galaxies. 3. The places. Each is merged on its own.
