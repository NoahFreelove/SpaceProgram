# Building worlds

A system is one file in `content/<pack>/systems`. Each body may carry a `terrain`
object, and everything below is data: no code is needed for a new planet.

```json
"terrain": {
  "seed": 7, "amplitude": 9000, "featureScale": 100000, "octaves": 6,
  "shape": {
    "warp": { "scaleMeters": 400000, "amountMeters": 90000 },
    "continents": { "scaleMeters": 900000, "octaves": 9, "seaLevelMeters": 0,
      "profile": [ [-0.6, -5200], [-0.1, -300], [0, 20], [0.5, 900] ] },
    "mountains": { "beltScaleMeters": 500000, "coverage": 0.3, "scaleMeters": 40000, "heightMeters": 5000 },
    "plateaus": [ { "direction": [-0.7266, 0, -0.6871], "radiusMeters": 1500, "blendMeters": 2500, "heightMeters": 28 } ]
  }
}
```

`amplitude` is a hard limit on height above or below the datum. Keep it below the body's
`physicsAltitude` and, where there is air, below the top of the atmosphere. Without `shape`
the four older fields describe plain fractal ground; with it, `featureScale` and `octaves`
are ignored. Unknown fields are errors, and `StarSystem.Validate` names every broken rule.

| Section | What it makes |
| --- | --- |
| `warp` | Bends everything large, so coasts and ranges wander |
| `continents` | Large-scale height through a curve of `[value, height]` pairs; values are mostly within 0.7 of zero. `gain` (0.52, from 0.3 to 0.8) makes coasts rougher. On a world hardly larger than `scaleMeters` take 0.6, or coasts run straight for hundreds of kilometres |
| `landforms` | Up to 64 placed features: `bias` (pushes coasts), `rise`, `basin`, `volcano`, `range` |
| `mountains` | Eroded ranges along belts |
| `canyons` | Constant-width canyons with benched walls |
| `terraces` | Steps, like stacked lava flows |
| `craters` | Every size from `largestMeters` to `smallestMeters`; larger ones belong in `landforms` as basins |
| `flood` | Lava plains up to a level, burying older craters |
| `hills` | Detail from kilometres to metres; `plains` keeps some country flat enough to land on |
| `dunes`, `cracks`, `polarCaps` | What they say. Set `ragged` to 1 for new dune fields: it gives them a natural outline. Without it they are upright strips cut off straight at `minLatitude` and `maxLatitude`, which shows from orbit |
| `plateaus` | Perfectly level sites for pads, applied last |

Directions are body-fixed: `(cos lat cos lon, sin lat, -cos lat sin lon)`, longitude
east-positive. `Geography.Direction` does it for you.

## Seeing it

```sh
dotnet build tools/WorldAtlas -c Release
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas map Terra terra.png       # whole globe
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas area Terra cape.png 0 136.6 100
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas stats                     # heights and slopes
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas bench                     # cost per height lookup
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas check                     # validation, bodies, delta-v
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas ground                    # places and biome shares
tools/WorldAtlas/bin/Release/net10.0/WorldAtlas in kitchen ground         # any of these for another system
```

## Names

- `bodies/<id>`: the planetarium page. The id is the body's name in lower case.
- `places`: `id, name, body, latitude, longitude, radius` (metres), `kind`
  (`site sea plain range peak crater canyon region`), `description`.
- `ground/<id>`: what kind of ground a spot is. Rules are tried in order and the last must
  have no conditions. A rule may ask for a height range (from sea level where there is a
  sea), a distance from the equator (`minLatitude`, `maxLatitude`), a landform (`ground`,
  with `least` for how strongly, 0.5 unless given) or being `near` a place. `regions` are
  broad named boxes, such as a near and a far side.

```json
{ "id": "meridian-highlands", "name": "Meridian highlands", "near": "meridian-range", "minHeight": 700 }
```
