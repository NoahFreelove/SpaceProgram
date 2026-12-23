#include "body.glsl"
#include "lighting.glsl"
#include "tile.glsl"
#include "relief.glsl"
#include "ground.glsl"
#include "stones.glsl"
flat in int vDraw;
in vec3 vRelative;
in vec3 vLocal;
in vec3 vDirection;
in vec2 vMap;
in float vHeight;
in vec3 vSun;
in vec3 vSky;
in vec3 vHaze;
in vec3 vThrough;
#ifdef TWIN
in vec3 vSun2;
#endif
out vec4 oColor;

layout(binding = 14) uniform sampler2DArray uSlopeMap;
layout(binding = 15) uniform sampler2DArray uCoverMap;   // moisture, warmth, wood, wildness
layout(binding = 16) uniform sampler2DArray uRockMap;    // sand, plain, cracks, volcano
layout(binding = 25) uniform sampler2DArray uShoreMap;  // height above the sea, by the scale of the tile
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec3 uLow, uMid, uHigh, uCliff, uPole, uGlow, uShallow, uDeep;
uniform vec4 uPlain, uSand, uCrack, uVolcano;                            // colours of landforms; w = present
uniform vec3 uForest, uGrass, uSteppe, uDesert, uBeach, uTundra;
uniform vec4 uTerrain;    // height range m, polar latitude rad, relief, painted heights
uniform vec4 uFeatures;   // craters, fractures, city lights, kind
uniform vec4 uOcean;      // present, level m, roughness, Celsius below which it freezes
uniform vec4 uCover;      // has a climate, rock layers, distance to which trees are drawn, unused
uniform vec3 uSeedOffset;
uniform float uWaveClock;
uniform vec2 uTypical;    // mean height and usual distance from it, m
uniform float uGrain;     // places along a pixel's strip of ground that are read
const int PATTERNS = 4;
uniform int uPatternCount;
uniform vec4 uPattern[PATTERNS];        // layer, metres after which it repeats, strength, where it lies
uniform vec4 uPatternPaint[PATTERNS];   // colour, how well it covers
uniform vec4 uPatternExtra[PATTERNS];   // tone, echoes, glow, share of the ground left bare
uniform float uGloss;
uniform float uMirror;     // how much of the night sky polished ice gives back
layout(binding = 1) uniform samplerCube uGalaxy;
uniform int uPatchy;       // some pattern leaves ground bare
uniform int uSheltered;   // terrain shadows are known for this body

// Octaves of the waves. Must match DetailBase, DetailRatio and Turns in TerrainTile; a test compares them.
const float BASE = 7.0, RATIO = 3.1;
const mat3 TURN[3] = mat3[3](
    mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6),
    mat3(0.6, 0.0, 0.8, 0.64, 0.6, -0.48, -0.48, 0.8, 0.36),
    mat3(0.8, -0.36, 0.48, 0.6, 0.48, -0.64, 0.0, 0.8, 0.6));

struct Ground { vec3 normal; vec4 cover, rock; };
// The middle of a pixel on the rim of a tile can lie outside it, where the sheet holds another tile.
vec3 onSheet(int slot, vec2 at) {
    at = clamp(at, 0.0, 1.0);
    float side = float(textureSize(uSlopeMap, 0).x / COLUMNS); vec2 corner = vec2(slot % COLUMNS, slot / COLUMNS % COLUMNS) * side;
    return vec3((corner + at * (side - 1.0) + 0.5) / (side * float(COLUMNS)), float(slot / (COLUMNS * COLUMNS)));
}
Ground readGround(int slot, vec2 at) {
    vec3 uv = onSheet(slot, at); vec2 slope = textureLod(uSlopeMap, uv, 0.0).xy * STEEPEST;
    return Ground(uTiles[slot].east.xyz * slope.x + uTiles[slot].north.xyz * slope.y + uTiles[slot].up.xyz, textureLod(uCoverMap, uv, 0.0), textureLod(uRockMap, uv, 0.0));
}
// The ground under this pixel; a tile that has just replaced its parent still looks like it.
Ground ground() {
    Draw draw = uDraws[vDraw]; Ground g = readGround(draw.slot.x, vMap); float own = draw.origin.w;
    if (own < 1.0) { Ground old = readGround(draw.slot.y, (vMap + vec2(draw.slot.zw)) * 0.5); g.normal = mix(old.normal, g.normal, own); g.cover = mix(old.cover, g.cover, own); g.rock = mix(old.rock, g.rock, own); }
    g.normal = normalize(g.normal); return g;
}

// Metres above the sea by the finer map, as far as it reaches; x = metres, y = the most it can tell.
vec2 readShore(int slot, vec2 at) { float scale = uTiles[slot].east.w; return vec2(textureLod(uShoreMap, onSheet(slot, at), 0.0).x, 1.0) * scale; }
float aboveSea(float meshed) {
    Draw draw = uDraws[vDraw]; vec2 shore = readShore(draw.slot.x, vMap); float own = draw.origin.w;
    if (own < 1.0) shore = mix(readShore(draw.slot.y, (vMap + vec2(draw.slot.zw)) * 0.5), shore, own);
    return abs(shore.x) < shore.y * 0.98 || shore.x * meshed <= 0.0 ? shore.x : meshed;
}

vec4 broad(vec3 d, float scale) { return textureLod(uGroundNoise, d * scale + uSeedOffset, 0.0); }

vec3 bend(vec3 n, vec3 slope, float strength) { slope -= n * dot(n, slope); return normalize(n - slope * strength); }

#ifdef MOLTEN
#include "molten.glsl"
#endif

// Settlements as random lamps on nested grids. A lamp smaller than a pixel keeps its total light.
vec3 cityLights(vec3 d, float footprint, float region) {
    vec3 sum = vec3(0.0); float town = broad(d, 47.0).w + 0.45 * region, sprawl = smoothstep(-0.05, 0.75, town);
    for (int i = 0; i < 3; i++) {
        float cell = 9000.0 / pow(3.7, float(i)), radius = i == 0 ? 0.30 : 0.20; vec3 q = d * uCenter.w * 1000.0 / cell; ivec3 c = ivec3(floor(q)); vec3 h = hash3(c + ivec3(i * 77)), g = hash3(c.zxy + 911);
        vec3 centre = mix(vec3(radius), vec3(1.0 - radius), h); float away = length(fract(q) - centre), soft = max(radius, footprint / cell * 0.9), lit = step(1.0 - sprawl * (0.35 + 0.2 * float(i)), g.x);
        float blob = exp(-3.0 * away * away / (soft * soft)) * pow(radius / soft, 2.0); vec3 tint = mix(vec3(1.0, 0.50, 0.17), vec3(1.0, 0.82, 0.58), g.y * g.y);
        sum += tint * lit * blob * (0.25 + 1.6 * g.z * g.z) * sprawl;
    }
    return sum * 0.42 + vec3(1.0, 0.58, 0.25) * 0.012 * sprawl * sprawl;
}

// Colour of layered rock at a height: beds from tens to hundreds of metres thick, slightly folded.
vec3 layered(vec3 rock, float height, float footprint, float fold, out float ledge) {
    float y = height + fold * 26.0; vec2 coarse = textureLod(uGroundNoise, vec3(0.37, y / 1900.0, 0.61), max(0.0, log2(footprint * 128.0 / 1900.0))).yw, fine = textureLod(uGroundNoise, vec3(0.11, y / 310.0, 0.83), max(0.0, log2(footprint * 128.0 / 310.0))).yw;
    // Hard beds stand out as steps, soft ones wear back into slopes between them.
    ledge = uCover.y * (fine.x * 0.07 + coarse.x * 0.04); float tone = coarse.y * 1.5 + fine.y * 0.9; return rock * clamp(1.0 + uCover.y * tone * vec3(1.55, 1.6, 1.45), 0.35, 2.0);
}

// Fine soil: `value` is its relief, about -1..1, and `patchy` where it is a little different, 0..1.
// `broad` is the same at a dozen pixels, about -0.5..0.5; nothing where the ground is seen from the side.
struct Soil { vec3 slope; float value, patchy, broad; };
struct Land { vec3 albedo; float snow, wood, bare, ledge; vec4 kind; };   // kind: sand, plain, cracks, volcano

// A living world: plants follow moisture, warmth and slope.
Land livingLand(Ground g, vec3 d, Soil soil, float slope, float above, float inlets, float footprint, float metres, float n2, float n3) {
    float ragged = soil.value * 0.5 + n3 * 0.25 + soil.broad * 0.8, wet = g.cover.x + ragged * 0.16, warm = mix(COLDEST, WARMEST, g.cover.y) + ragged * 5.0;
    vec3 steppe = mix(uSteppe, uSteppe * vec3(0.80, 0.86, 0.80), soil.patchy), grass = mix(uGrass, uGrass * vec3(1.35, 1.10, 1.0), smoothstep(0.35, 0.75, soil.patchy + n2 * 0.5));
    vec3 desert = uDesert * (0.88 + 0.24 * soil.patchy) * mix(vec3(1.0), vec3(0.70, 0.66, 0.64), smoothstep(-0.12, 0.30, n2 + n3 * 0.6 + soil.value * 0.3)), albedo = mix(desert, steppe, smoothstep(0.17, 0.31, wet)); albedo = mix(albedo, grass, smoothstep(0.31, 0.47, wet + soil.value * 0.10));
    albedo = mix(albedo, uTundra * (0.8 + 0.5 * soil.patchy), smoothstep(6.0, 0.5, warm));
    // Trees drawn one by one near the camera stand on a forest floor that still shows some grass.
    float wood = g.cover.z * smoothstep(0.62, 0.30, slope * 4.0), far = uCover.z > 0.0 ? smoothstep(uCover.z * 0.35, uCover.z, metres) : 1.0; vec3 canopy = uForest * (0.62 + 0.9 * soil.patchy + 0.4 * n2);
    wood *= smoothstep(-0.55, 0.25, soil.value + g.cover.z * 0.9 - 0.35); albedo = mix(albedo, mix(mix(albedo, uForest * 2.2, 0.55), canopy, far), wood);
    float ledge; vec3 rock = layered(uCliff, vHeight, footprint, n3 + soil.value, ledge) * (0.8 + 0.45 * soil.patchy);
    float bare = smoothstep(0.055, 0.15, slope + soil.value * 0.03 + smoothstep(8.0, -6.0, warm) * 0.03); albedo = mix(albedo, rock, bare); wood *= 1.0 - bare;
    albedo = mix(albedo, uDesert * mix(vec3(1.10, 1.06, 1.0), vec3(1.0, 0.86, 0.72), smoothstep(-0.2, 0.25, n2 - n3 * 0.7)) * (0.92 + 0.2 * soil.patchy), g.rock.x * smoothstep(0.2, 0.7, g.rock.x + ragged * 0.4));
    if (uOcean.x > 0.0) { float beach = smoothstep(9.0, 3.0, above + soil.value * 5.0 + n3 * 2.0 + inlets * 6.0) * (1.0 - bare); albedo = mix(albedo, uBeach * mix(0.62, 1.0, smoothstep(0.2, 1.6, above)) * (0.9 + 0.2 * soil.patchy), beach); wood *= 1.0 - beach; }
    // Built-up ground is mown and evenly worn.
    albedo = mix(mix(uGrass * vec3(1.5, 1.2, 1.2), uBeach * 0.7, smoothstep(0.5, 0.95, soil.patchy) * 0.35), albedo, max(g.cover.w, smoothstep(30.0, 300.0, footprint)));
    float snow = smoothstep(-1.5, -5.5, warm + n3 * 5.0 + soil.broad * 9.0) * smoothstep(0.34, 0.14, slope + soil.value * 0.05); return Land(mix(albedo, uPole * (0.94 + 0.12 * soil.value), snow), snow, wood * (1.0 - snow), bare, 0.0, g.rock);
}

// Rock, dust and ice: colour follows height and the landforms the terrain reports.
Land barrenLand(Ground g, vec3 d, Soil soil, float slope, float share, float latitude, float footprint, float n1, float n2, float n3) {
    // Low ground collects dark material, heights are bare; wind or splashes paint wide patches over both.
    // Patches a few strides across are left out: on flat ground they lie as smears, and say nothing.
    float lift = uTerrain.w > 0.0 ? share : clamp((vHeight - uTypical.x) / uTypical.y * 0.24, -0.42, 0.60), ragged = n3 * 0.6 + soil.value * 0.10, tone = 0.5 + lift + n1 * 0.32 + n2 * 0.26 + n3 * 0.10 + soil.broad * 0.45;
    vec3 albedo = mix(uLow, uMid, smoothstep(0.12, 0.52, tone)); albedo = mix(albedo, uHigh, smoothstep(0.66, 1.05, tone)); albedo *= mix(1.0, 0.74, smoothstep(0.06, 0.30, n1 * 0.7 - n2 * 0.6));
    vec4 kind = smoothstep(vec4(0.25, 0.25, 0.25, 0.02), vec4(0.75, 0.75, 0.75, 0.98), g.rock + (ragged * 0.30 + vec4(n2 * 0.45, 0.0, 0.0, n2 * 0.3)) * step(0.02, g.rock)) * vec4(uSand.w, uPlain.w, uCrack.w, uVolcano.w);
    // Sand lies in sheets with bare ground between, so that a dune field frays out instead of ending.
    kind.x *= smoothstep(-0.06, 0.20, (broad(d, 0.23).w - 0.12) * 1.1 + (n1 - 0.16) * 0.8 + (n2 - 0.16) * 0.5 + (n3 - 0.16) * 0.25 - 0.7 * (1.0 - g.rock.x));
    float steep = smoothstep(0.045, 0.16, slope + soil.value * 0.004); kind.z = smoothstep(0.12, 0.55, g.rock.z + ragged * 0.12) * uCrack.w;
    albedo = mix(albedo, uVolcano.rgb * (1.0 + 0.5 * n3), kind.w * 0.85); albedo = mix(albedo, uPlain.rgb * (1.0 + 0.5 * n2), kind.y); albedo = mix(albedo, uSand.rgb, kind.x);
    float ledge; albedo = mix(albedo, layered(uCliff, vHeight, footprint, n3 + soil.value * 0.2, ledge), steep); albedo = mix(albedo, uCrack.rgb, kind.z);
    float warm = mix(COLDEST, WARMEST, g.cover.y) + ragged * 8.0, cold = max(smoothstep(-1.0, -9.0, warm), smoothstep(-0.015, 0.03, latitude - uTerrain.y + ragged * 0.09 + n2 * 0.05 + saturate(share) * 0.45 * step(uTerrain.y, 1.57)) * uTerrain.w), snow = cold * smoothstep(0.35, 0.12, slope);
    return Land(mix(albedo, uPole, snow), snow, 0.0, steep, ledge * steep, kind);
}
// Share of the ground that belongs to a part of the land. Mirrors GroundPlace.
float shareOf(int place, Land land) {
    switch (place) {
        case 1: return land.kind.x; case 2: return land.kind.y; case 3: return land.kind.z; case 4: return land.kind.w; case 5: return land.bare; case 6: return 1.0 - land.bare;
        case 7: return (1.0 - land.kind.x) * (1.0 - land.bare); case 8: return land.snow; default: return 1.0;
    }
}

// What is left of the current sun's light on the ground after craft, clouds, hills and stones. What the surroundings throw back is dimmed
// by a stone only where the sun shines: a hollow in the shade has one shadow, not two.
struct Shine { vec3 sun, open; float shelter; };
Shine arriving(vec3 sun, vec3 geometric, float metres, float footprint) {
    if (metres < 20000.0) sun *= craftShadow(vRelative, geometric);
#ifndef LOW
    if (dot(sun, vec3(1.0)) > 0.0) sun *= cloudShadow(vRelative * 0.001 - uCenter.xyz, log2(max(footprint, 88.0) / 88.0));   // clouds have finer edges than the mesh has cells
#endif
    return Shine(sun, sun, 1.0);
}
Shine sheltered(Shine s, float shelter, float stones) { return Shine(s.sun * (shelter * stones), s.sun * mix(1.0, stones, shelter), shelter); }
vec3 sunOnSea(Shine s, vec3 water, vec3 geometric, vec3 n, vec3 v, float f, float rough) {
    return water * s.sun * saturate(dot(geometric, uToSun.xyz)) * (1.0 - f) + s.sun * min(vec3(60.0), specular(n, v, uToSun.xyz, vec3(0.02), rough));
}
vec3 sunOnLand(Shine s, vec3 albedo, vec3 normal, vec3 geometric, vec3 up, vec3 v, float nv, float dusty, float wood, float openSky) {
    // A pixel holds many facets, so light fades out over a range of slopes rather than at one edge.
    float raw = dot(normal, uToSun.xyz), spread = mix(0.05, 0.16, dusty), nl = 0.5 * (raw + sqrt(raw * raw + spread * spread)) * smoothstep(-0.45, 0.10, raw), sunCos = dot(up, uToSun.xyz);
    // Dust without air scatters straight back, which is why a full moon looks flat and shadows
    // vanish around the point opposite the sun.
    float powder = mix(nl, 1.35 * nl / (nl + nv + 0.1), hasAir() ? 0.15 : 0.55);
    if (!hasAir()) { float opposite = acos(clamp(dot(v, uToSun.xyz), -1.0, 1.0)); powder *= 0.92 + 0.55 / (1.0 + tan(opposite * 0.5) * 14.0); }
    // Bumps must not light up ground the sun has already left.
    powder *= smoothstep(-0.03, 0.05, dot(geometric, uToSun.xyz)) * (1.0 - 0.25 * wood);
    vec3 color = albedo * s.sun * powder;
    // Sky and lit ground near the camera also reach shaded faces.
    vec3 lit = normalize(up * 0.35 - uToSun.xyz + up * sunCos); float facing = 0.35 + 0.65 * (0.5 + 0.5 * dot(normal, lit));   // it comes from ground that faces the sun
    color += albedo * (hasAir() ? uGround.rgb * 0.60 : vec3(luminance(uGround.rgb) * 0.75 + 0.05)) * s.open * mix(0.45, 1.0, s.shelter) * sqrt(saturate(sunCos)) * (1.0 - 0.7 * nl) * facing * mix(0.75, 1.3, openSky);
    if (uGloss > 0.0) color += uGloss * s.sun * min(vec3(6.0), specular(normal, v, uToSun.xyz, vec3(0.045), 0.42));
    return color;
}

void main() {
    vec3 d = normalize(vDirection), view = normalize(vRelative), body = d;
    float metres = length(vRelative), radius = uCenter.w;
    vec3 dx = dFdx(vLocal), dy = dFdy(vLocal); float a = length(dx), b = length(dy), footprint = pow(max(a, b), 0.8) * pow(min(a, b) + 1e-5, 0.2), dusty = saturate(uFeatures.x * 1.6);
    Ground g = Ground(d, vec4(0.5, 0.7, 0.0, 1.0), vec4(0.0)); if (uTerrain.w == 0.0) { g = ground(); body = g.normal; }
#ifdef PLAIN
    vec3 toSky = mat3(uBodyToWorld) * d; bool wet = uOcean.x > 0.0 && vHeight < uOcean.y; float lift = saturate(vHeight / max(1.0, uTerrain.x)); if (wet) body = d;
    vec3 paint = wet ? uDeep : uCover.x > 0.0 ? mix(uGrass, uHigh, lift) : mix(uMid, uHigh, lift);
    vec3 straight = vSun * saturate(dot(mat3(uBodyToWorld) * body, uToSun.xyz));
#ifdef TWIN
    straight += vSun2 * saturate(dot(mat3(uBodyToWorld) * body, uToSun2.xyz));
#endif
    oColor = vec4(min(paint * (straight + vSky + uAmbient.rgb + moonOn(toSky, toSky)) * vThrough + vHaze, vec3(400.0)), 1.0); return;
#endif
    float height = vHeight, range = uTerrain.x; vec3 broadSlope = vec3(0.0);
    if (uTerrain.w > 0.0) {
        // No terrain data: paint believable continents on the smooth sphere.
        float sum = 0.0, amp = 1.0, scale = 0.31;
        for (int i = 0; i < 6; i++) { vec4 s = broad(d, scale); sum += s.w * amp; broadSlope += s.xyz * amp * scale; amp *= 0.52; scale *= 2.27; }
        height = (sum * 1.25 + 0.06) * range;
    }
    float level = uOcean.x > 0.0 ? uOcean.y : -range, above = height - level;
    if (uOcean.x > 0.0 && uTerrain.w == 0.0) { above = aboveSea(above); height = level + above; }
    vec4 n1 = broad(d, 0.83), n2 = broad(d, 3.7), n3 = broad(d, 17.0);
    float latitude = asin(clamp(abs(d.y), 0.0, 1.0));
    Tile home = uTiles[uDraws[vDraw].slot.x]; Lie lie = lieOf(home.near.xyz, home.far.xyz, vLocal, d, dx, dy, radius * 1000.0, uGrain);
#ifdef MOLTEN
    mat3 turned = mat3(uBodyToWorld); Melt melt = meltAt(mat3(uMeltTurn) * d, vRelative * 0.001 - uCenter.xyz, lie, footprint); vec3 crust = vec3(0.0);
    if (melt.share > 0.0) {
        vec3 face = turned * bend(body, melt.slope, 0.8), high = turned * d; crust = melt.albedo * (vSun * saturate(dot(face, uToSun.xyz)) + vSky + uAmbient.rgb + moonOn(high, face)); pointLights(vRelative, face, -view, melt.albedo, vec3(0.03), 0.7, crust);
#ifdef TWIN
        crust += melt.albedo * vSun2 * saturate(dot(face, uToSun2.xyz));
#endif
    }
    // Over the fire the air is full of soot, not blue.
    vec3 sooty = mix(vHaze, dot(vHaze, vec3(0.45, 0.35, 0.20)) * vec3(1.0, 0.66, 0.44) * 0.55, melt.share * smoothstep(900.0, 1700.0, uMelt.x));
    if (melt.share > 0.995) { oColor = vec4(min((crust + melt.light) * vThrough + sooty, vec3(400.0)), 1.0); return; }
#endif
    Grain earth = grain(lie, SOIL, 3.2, 10.0, 0, 1); Soil soil = Soil(earth.slope, (earth.height - 0.5) * 3.0, earth.mark, 0.0);
#ifndef LOW
    // Marks a dozen pixels wide as well, where the ground is seen from above. Near the horizon the same marks are long thin dashes.
    float downward = smoothstep(0.12, 0.45, min(a, b) / max(max(a, b), 1e-6)); Lie broader = lie; broader.fine *= 12.0;
    if (downward > 0.0) { Grain wide = grain(broader, SOIL, 3.2, 10.0, 2, 0); soil.slope += wide.slope * downward * 0.8; soil.value += (wide.height - 0.5) * 3.0 * downward; soil.patchy = mix(soil.patchy, wide.mark, 0.5 * downward); soil.broad = ((wide.height - 0.5) * 2.2 + (wide.mark - 0.49) * 0.5) * downward; }
#endif
    if (uCover.x > 0.0) { soil.value += 0.5; soil.patchy = saturate(soil.patchy + 0.25); }   // the climate's thresholds count on it
    // Ragged shorelines, scaled to what a pixel can show.
    float share = uOcean.x > 0.0 ? saturate(above / max(1.0, range * 0.8)) : height / max(1.0, range * (uTerrain.w > 0.0 ? 1.0 : 0.7));
    // Spits and inlets from a hundred metres to a few kilometres. The soil only has marks of about a pixel.
    float inlets = 0.0; if (uOcean.x > 0.0 && abs(above) < 40.0) { float metre = radius * 1000.0 / 128.0; inlets = textureLod(uGroundNoise, d * 210.0 + uSeedOffset, max(0.0, log2(footprint * 210.0 / metre))).w + 0.6 * textureLod(uGroundNoise, d.zxy * 870.0 + uSeedOffset, max(0.0, log2(footprint * 870.0 / metre))).w - 0.25; }
    bool sea = uOcean.x > 0.0 && above < 2.5 && above + (n3.w * 0.6 + soil.value * 0.35 + inlets * 0.45) * min(footprint * 2.0, 60.0) < 0.05;
    if (sea) body = d;
    // A frozen sea is flat land with snow on it, and open water between the floes at its edge.
    if (sea && uOcean.w > -300.0 && mix(COLDEST, WARMEST, g.cover.y) + n3.w * 4.0 + n2.w * 3.0 + soil.value * 0.8 < uOcean.w) { sea = false; above = 0.0; height = level; }

    mat3 toWorld = mat3(uBodyToWorld); vec3 up = toWorld * d, geometric = toWorld * body, sky = vSky, v = -view, color; float sunCos = dot(up, uToSun.xyz); Shine sun = arriving(vSun, geometric, metres, footprint);
    vec2 shelter = uSheltered == 1 && !sea ? terrainLight(vRelative) : vec2(1.0); float stones = metres < 700.0 && !sea ? stoneShadow(vRelative) : 1.0; sun = sheltered(sun, shelter.x, stones);
#ifdef TWIN
    turnTo(1); Shine sun2 = sheltered(arriving(vSun2, geometric, metres, footprint), uSheltered == 1 && !sea ? terrainSun2 : 1.0, 1.0); sunCos = max(sunCos, dot(up, uToSun.xyz)); turnTo(0);
#endif
    vec3 ambient = (sky + uAmbient.rgb) * shelter.y;

    if (sea) {
        // Waves: slopes too small to see become roughness, which keeps the glint's width right at any distance.
        vec3 drift = vec3(uWaveClock, -uWaveClock * 0.7, uWaveClock * 0.4), slope = vec3(0.0); float seen = 0.0, total = 0.0;
        for (int k = 0; k < 5; k++) {
            float period = BASE * pow(RATIO, float(k)), amp = k == 0 ? 0.8 : k == 4 ? 0.45 : 1.0, visible = amp * exp(-footprint * 26.0 / period);
            total += amp; seen += visible; if (visible < 0.02) continue;
            mat3 turn = TURN[k % 3]; vec3 q = turn * vLocal / period + uTiles[uDraws[vDraw].slot.x].detail[k].xyz, move = drift / pow(RATIO, float(k) * 0.5); float lod = log2(footprint * 128.0 / period);
            vec4 s0 = textureLod(uGroundNoise, q + move, lod), s1 = textureLod(uGroundNoise, q - move.zxy + 0.37, lod);
            slope += visible * (transpose(turn) * (s0.xyz + s1.xyz));
        }
        float depth = max(0.0, -above), shore = uTerrain.w > 0.0 ? depth / 5.0 : depth; vec3 n = toWorld * bend(body, slope, 0.017 * mix(0.45, 1.0, smoothstep(0.5, 12.0, shore))); if (dot(n, v) < 0.02) n = normalize(n + v * (0.02 - dot(n, v)));
        float rough = sqrt(sqrt(pow(uOcean.z, 4.0) + 0.020 * (1.0 - seen / total)));
        // Sand shines through the shallows; red goes first, then green, and the open sea is all scattering.
        vec3 through = exp(-shore * vec3(0.38, 0.085, 0.060)), bed = uBeach * (0.72 + 0.4 * soil.patchy) * mix(vec3(1.0), vec3(0.45, 0.62, 0.5), smoothstep(0.02, 0.2, n3.w + soil.value * 0.5) * 0.7);
        vec3 water = bed * through + mix(uShallow, uDeep * (1.0 + 0.35 * n1.w), smoothstep(4.0, 70.0, shore)) * (1.0 - through.g);
        float nv = max(0.02, dot(n, v)), f = 0.02 + 0.98 * pow(1.0 - nv, 3.2) / 2.6;   // averaged over waves (Bruneton 2010) for a moderate sea
        vec3 mirror = reflect(view, n); mirror = normalize(mirror + up * (0.16 + max(0.0, -dot(mirror, up))));
        vec3 reflected = mix(environmentSpecular(mirror, rough), sky * vec3(0.75, 0.95, 1.15), smoothstep(4.0, 30.0, length(uCenter.xyz) - radius));
        color = water * ambient * (1.0 - f) + reflected * f + sunOnSea(sun, water, geometric, n, v, f, rough); vec3 level = sun.sun * max(0.0, dot(up, uToSun.xyz));
#ifdef TWIN
        turnTo(1); color += sunOnSea(sun2, water, geometric, n, v, f, rough); level += sun2.sun * max(0.0, dot(up, uToSun.xyz)); turnTo(0);
#endif
        // Breakers roll in along lines of equal depth.
        float roll = sin(shore * 3.4 + uWaveClock * 21.0 + n3.w * 30.0 + soil.value * 4.0), surf = smoothstep(2.4, 0.2, shore) * smoothstep(0.35, 0.95, roll) + smoothstep(0.35, 0.0, shore);
        float foam = saturate(surf) * smoothstep(0.0, 0.45, soil.value + 0.30) * smoothstep(30.0, 3.0, footprint);
        color = mix(color, vec3(0.75) * (level + ambient), foam * 0.8);
        color += water * moonOn(up, n) + uMoonLight.rgb * smoothstep(0.0, 0.1, dot(up, uMoon.xyz)) * min(vec3(12.0), specular(n, v, uMoon.xyz, vec3(0.02), max(rough, 0.13)));
        pointLights(vRelative, n, v, water, vec3(0.02), max(rough, 0.2), color);
    } else {
        float relief = uTerrain.z; vec3 n = body;
        if (uTerrain.w > 0.0) n = bend(n, broadSlope, 0.055 * relief);
        float slope = 1.0 - dot(n, d);
        Land land; if (uCover.x > 0.0) land = livingLand(g, d, soil, slope, above, inlets, footprint, metres, n2.w, n3.w); else land = barrenLand(g, d, soil, slope, share, latitude, footprint, n1.w, n2.w, n3.w);
        float smoothness = max(land.snow * 0.55, land.kind.x * 0.45);
        vec3 bumps = soil.slope * relief * mix(0.85, 0.60, dusty) * (1.0 - smoothness) * mix(1.0, 1.8, land.bare) * mix(1.0, 0.5, smoothstep(60.0, 1500.0, footprint) * (1.0 - uTerrain.w)) * (uCover.x > 0.0 ? 0.62 + 0.9 * land.wood : 1.0), albedo = land.albedo; float dents = 0.0, shine = 0.0;
        // Stronger from orbit, where the terrain has lost its own.
        if (uFeatures.x > 0.0) { Grain pits = grain(lie, CRATERS, 26.0, 9.0, 2, 1); float fresh = uFeatures.x * (1.0 - 0.7 * land.kind.x) * mix(1.0, 2.8, smoothstep(20.0, 300.0, footprint)); bumps += pits.slope * fresh; dents = (pits.height - 0.5) * fresh; float bright = pits.mark;
#ifndef LOW
            if (downward > 0.0) { broader.fine = lie.fine * 3.2; Grain large = grain(broader, CRATERS, 26.0, 9.0, 3, 1); bumps += large.slope * fresh * downward * 0.6; dents += (large.height - 0.5) * fresh * downward * 0.6; bright = max(bright, large.mark * downward); }
#endif
            albedo *= 1.0 + 0.28 * bright * fresh;
        }
        if (uCover.x > 0.0) {
            float vary = 0.28; albedo *= clamp(1.0 + vary * (soil.patchy * 0.55 - 0.28 + soil.value * 0.35 + n3.w * 0.22 + n2.w * 0.18), 0.25, 1.5);
            albedo = mix(albedo, albedo * vec3(1.10, 0.98, 0.86), vary * saturate(soil.value * 1.2 + n3.w));
        } else { albedo *= clamp(1.0 + 0.16 * (soil.patchy - 0.5) + 0.10 * soil.value + 0.14 * n3.w + 0.14 * n2.w, 0.4, 1.6); albedo = mix(albedo, albedo * vec3(1.12, 1.0, 0.86), 0.4 * saturate(0.5 + soil.broad + n3.w)); }
        // Long cracks: where warped noise crosses its mean, sampled without its grit, which would cross everywhere.
        vec3 emission = vec3(0.0); float hot = 0.0, near = 0.0, seam = 0.0;
        if (uFeatures.y > 0.0) {
            vec3 q = d + 0.010 * textureLod(uGroundNoise, d * 1.1 + uSeedOffset, 3.0).xyz + 0.0012 * textureLod(uGroundNoise, d * 5.3 + uSeedOffset, 2.5).xyz; float crack = 0.0, warm = 0.0, scale = 0.21, mean = textureLod(uGroundNoise, vec3(0.5), 7.0).w;
            for (int i = 0; i < 4; i++) {
                vec4 s = textureLod(uGroundNoise, (i % 2 == 0 ? q.zxy : q.yzx) * scale + uSeedOffset, 3.5); float steep = max(0.4, length(s.xyz - d * dot(s.xyz, d))) * scale, far = abs(s.w - mean) / steep;   // roughly radians to the crossing
                float width = max(0.0075 / (1.0 + 1.6 * float(i)), footprint / (radius * 1000.0) * 1.2); crack = max(crack, smoothstep(width, width * 0.2, far) * (1.0 - 0.17 * float(i))); warm = max(warm, smoothstep(width * 5.0, width, far) * (1.0 - 0.17 * float(i))); scale *= 2.15;
            }
            if (uFeatures.w == 4.0) {
                // Molten rock breaks through on the plains and in the summit craters, not on old high ground.
                float molten = uTerrain.w > 0.0 ? smoothstep(0.05, 0.42, n1.w + n2.w * 0.35) : max(smoothstep(0.35, 0.95, g.rock.y) * 0.9, smoothstep(0.70, 1.0, g.rock.w) * 0.5);
                float pool = smoothstep(0.93, 1.0, g.rock.w) * smoothstep(0.05, 0.40, n2.w + 0.4 * n3.w); hot = saturate(crack * molten + pool) * uFeatures.y; near = saturate(max(warm * molten, pool)) * uFeatures.y;
                // A crust has formed on it, black where it is thick. The heat shows in the seams, and from far away as a dull red.
                if (near > 0.01) { Grain crust = grain(lie, CRUST, 22.0, 12.0, 3, 0); seam = crust.mark * crust.mark; bumps += crust.slope * near; }
            } else albedo = mix(albedo, uCliff, crack * 0.85 * uFeatures.y * (uCrack.w > 0.0 ? 0.35 : 1.0));
        }
        float drift = 0.5, clear = 1.0 - smoothstep(0.45, 0.75, near);   // nothing of the old ground shows through a crust
        if (uPatchy > 0 && footprint < 3.0 && clear > 0.0) {
#ifdef LOW
            float patches = sheets(lie, SOIL, 110.0, 3).mark;
#else
            float patches = sheets(lie, SOIL, 210.0, 3).mark * 0.62 + sheets(lie, SOIL, 47.0, 1).mark * 0.38;
#endif
            drift = mix(patches, 0.5, smoothstep(0.6, 3.0, footprint));
        }
        for (int i = 0; i < min(uPatternCount, PATTERNS); i++) {
            float here = shareOf(int(uPattern[i].w), land) * (1.0 - 0.6 * land.snow * float(int(uPattern[i].w) != 8)) * clear, bare = uPatternExtra[i].w; if (bare > 0.0) here *= smoothstep(-0.07, 0.07, drift - 0.26 - 0.48 * bare); if (here < 0.02) continue;
            Grain s = grain(lie, int(uPattern[i].x), uPattern[i].y, uPatternExtra[i].y, i + 1, 0); bumps = mix(bumps, bumps * 0.6, here) + s.slope * uPattern[i].z * here; float high = s.height - 0.5; dents += high * here;
            albedo *= max(0.2, 1.0 + 2.0 * high * uPatternExtra[i].x * here); albedo = mix(albedo, uPatternPaint[i].rgb, saturate(s.mark * uPatternPaint[i].w * here)); shine += s.mark * uPatternExtra[i].z * here;
        }
        if (near > 0.01) { albedo = mix(albedo, uCliff * 0.45, near * 0.9); emission = uGlow * (hot * hot * (0.012 + 0.030 * soil.patchy + 0.9 * seam) + near * near * (0.08 * seam + 0.5 * min(shine, 1.0))); }
        n = normalize(n + d * clamp(land.ledge, -0.45, 0.45));
        n = bend(n, bumps, hasAir() ? mix(0.4, 1.0, smoothstep(0.0, 0.40, sunCos)) : 1.0);
#ifdef LOW
        n = normalize(n + (body - d) * 0.25);   // coarser maps have averaged steep slopes away
#endif
        vec3 normal = toWorld * n; float nv = saturate(dot(normal, v)), cavity = saturate(1.0 + soil.value * 0.25 + dents * 0.8);
        color = albedo * ambient * cavity + emission + sunOnLand(sun, albedo, normal, geometric, up, v, nv, dusty, land.wood, shelter.y);
#ifdef TWIN
        turnTo(1); color += sunOnLand(sun2, albedo, normal, geometric, up, v, nv, dusty, land.wood, shelter.y); turnTo(0);
#endif
        if (uFeatures.z > 0.0) {
            float night = smoothstep(0.05, -0.12, sunCos), people = smoothstep(0.02, 0.30, n2.w + n1.w * 0.6) * smoothstep(0.5, 0.1, share) * smoothstep(1.15, 0.85, latitude) * (1.0 - land.snow) * smoothstep(0.22, 0.45, g.cover.x);
            if (night * people > 0.0) color += cityLights(d, footprint, n3.w) * uFeatures.z * night * people;
        }
        color += albedo * moonOn(up, normal) * shelter.y;
#ifdef MOLTEN
        color += albedo * melt.shine * cavity;
#endif
        if (uGloss > 0.0) color += uGloss * ambient * 0.05 * pow(1.0 - nv, 4.0);
        if (uMirror > 0.0) {
            vec3 smoothed = normalize(mix(up, normal, 0.22)), seen = reflect(-v, smoothed); float level = uPlain.w > 0.0 ? g.rock.y : 1.0;
            color += uMirror * level * cavity * (0.06 + 1.1 * pow(1.0 - saturate(dot(smoothed, v)), 3.0)) * textureLod(uGalaxy, seen, 2.6).rgb * smoothstep(-0.02, 0.05, dot(seen, up));
        }
        pointLights(vRelative, normal, v, albedo, vec3(0.03), 0.8, color);
    }
#ifdef MOLTEN
    color = mix(color + 0.02 * melt.shine, crust, melt.share) + melt.light;
    oColor = vec4(min(color * vThrough + sooty, vec3(400.0)), 1.0);
#else
    oColor = vec4(min(color * vThrough + vHaze, vec3(400.0)), 1.0);
#endif
}
