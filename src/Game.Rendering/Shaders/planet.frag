#include "body.glsl"
#include "lighting.glsl"
#include "tile.glsl"
#include "relief.glsl"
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
out vec4 oColor;

layout(binding = 14) uniform sampler2DArray uSlopeMap;
layout(binding = 15) uniform sampler2DArray uCoverMap;   // moisture, warmth, wood, wildness
layout(binding = 16) uniform sampler2DArray uRockMap;    // sand, plain, cracks, volcano
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform sampler3D uCraterNoise;
uniform vec3 uLow, uMid, uHigh, uCliff, uPole, uGlow, uShallow, uDeep;
uniform vec4 uPlain, uSand, uCrack, uVolcano;                            // colours of landforms; w = present
uniform vec3 uForest, uGrass, uSteppe, uDesert, uBeach, uTundra;
uniform vec4 uTerrain;    // height range m, polar latitude rad, relief, painted heights
uniform vec4 uFeatures;   // craters, fractures, city lights, kind
uniform vec4 uOcean;      // present, level m, roughness, sea floor known
uniform vec4 uCover;      // has a climate, rock layers, distance to which trees are drawn, unused
uniform vec3 uSeedOffset;
uniform float uWaveClock;
uniform vec2 uTypical;    // mean height and usual distance from it, m
uniform float uGrain;     // places along a pixel's strip of ground that are read
uniform int uSheltered;   // terrain shadows are known for this body

// Must match DetailBase, DetailRatio and Turns in TerrainTile; a test compares them.
const float BASE = 7.0, RATIO = 3.1;
const mat3 TURN[3] = mat3[3](
    mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6),
    mat3(0.6, 0.0, 0.8, 0.64, 0.6, -0.48, -0.48, 0.8, 0.36),
    mat3(0.8, -0.36, 0.48, 0.6, 0.48, -0.64, 0.0, 0.8, 0.6));

struct Ground { vec3 normal; vec4 cover, rock; };
vec3 onSheet(int slot, vec2 at) {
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

struct Detail { vec3 slope; float value; float patchy; };

#ifdef LOW
const int LAYERS = 3, TAPS = 1;
#else
const int LAYERS = 4, TAPS = 4;
#endif
// Neighbouring octaves chosen from the pixel footprint: the same visual density at
// 2 m and at 200 km, for a constant cost. Octaves shorter than `gentle` metres lose relief.
// A pixel that looks along the ground covers a long strip of it: `strip` is that strip, read in `taps` places.
Detail detail(sampler3D volume, float footprint, float finest, float gentle, vec3 strip, float finer) {
    Detail d = Detail(vec3(0.0), 0.0, 0.0);
    float level = max(finest, log(max(footprint, 1e-4) * 56.0 / BASE) / log(RATIO)), whole = floor(level), part = level - whole;
    const int count = LAYERS;
    for (int i = 0; i < LAYERS; i++) {
        int k = int(whole) + i; if (k >= OCTAVES) break;
        float weight = i == 0 ? 1.0 - part : i == count - 1 ? part : 1.0, period = BASE * pow(RATIO, float(k));
        mat3 turn = TURN[k % 3]; vec3 at = turn * vLocal / period + uTiles[uDraws[vDraw].slot.x].detail[k].xyz;
        // Only the finer half is small enough to be smeared.
        int taps = i < 2 ? int(ceil(finer)) : 1; vec3 along = turn * strip / period; vec4 s = vec4(0.0); float lod = log2(footprint * (i < 2 ? 1.0 : finer) * 128.0 / period);
        for (int j = 0; j < min(taps, TAPS); j++) s += textureLod(volume, at + along * ((float(j) + 0.5) / float(taps) - 0.5), lod) / float(taps);
        s.xyz *= smoothstep(gentle * 0.02, gentle, period);
        d.slope += weight * (transpose(turn) * s.xyz); d.value += weight * s.w; d.patchy += weight * smoothstep(-0.22, 0.26, s.w) / float(count - 1);
    }
    return d;
}

vec4 broad(vec3 d, float scale) { return textureLod(uGroundNoise, d * scale + uSeedOffset, 0.0); }

vec3 bend(vec3 n, vec3 slope, float strength) { slope -= n * dot(n, slope); return normalize(n - slope * strength); }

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
vec3 layered(vec3 rock, float height, float footprint, float fold) {
    float y = height + fold * 26.0, coarse = textureLod(uGroundNoise, vec3(0.37, y / 1900.0, 0.61), max(0.0, log2(footprint * 128.0 / 1900.0))).w, fine = textureLod(uGroundNoise, vec3(0.11, y / 310.0, 0.83), max(0.0, log2(footprint * 128.0 / 310.0))).w;
    float tone = coarse * 1.5 + fine * 0.9; return rock * clamp(1.0 + uCover.y * tone * vec3(1.5, 1.75, 1.9), 0.35, 2.2);
}

struct Land { vec3 albedo; float snow; float wood; };

// A living world: plants follow moisture, warmth and slope.
Land livingLand(Ground g, vec3 d, Detail soil, float slope, float above, float footprint, float metres, float n2, float n3) {
    float ragged = soil.value * 0.5 + n3 * 0.25, wet = g.cover.x + ragged * 0.16, warm = mix(COLDEST, WARMEST, g.cover.y) + ragged * 5.0;
    vec3 steppe = mix(uSteppe, uSteppe * vec3(0.80, 0.86, 0.80), soil.patchy), grass = mix(uGrass, uGrass * vec3(1.35, 1.10, 1.0), smoothstep(0.35, 0.75, soil.patchy + n2 * 0.5));
    vec3 desert = uDesert * (0.88 + 0.24 * soil.patchy) * mix(vec3(1.0), vec3(0.70, 0.66, 0.64), smoothstep(-0.12, 0.30, n2 + n3 * 0.6 + soil.value * 0.3)), albedo = mix(desert, steppe, smoothstep(0.17, 0.31, wet)); albedo = mix(albedo, grass, smoothstep(0.31, 0.47, wet + soil.value * 0.10));
    albedo = mix(albedo, uTundra * (0.8 + 0.5 * soil.patchy), smoothstep(6.0, 0.5, warm));
    // Trees drawn one by one near the camera stand on a forest floor that still shows some grass.
    float wood = g.cover.z * smoothstep(0.62, 0.30, slope * 4.0), far = uCover.z > 0.0 ? smoothstep(uCover.z * 0.35, uCover.z, metres) : 1.0; vec3 canopy = uForest * (0.62 + 0.9 * soil.patchy + 0.4 * n2);
    wood *= smoothstep(-0.55, 0.25, soil.value + g.cover.z * 0.9 - 0.35); albedo = mix(albedo, mix(mix(albedo, uForest * 2.2, 0.55), canopy, far), wood);
    vec3 rock = layered(uCliff, vHeight, footprint, n3 + soil.value) * (0.8 + 0.45 * soil.patchy);
    float bare = smoothstep(0.055, 0.15, slope + soil.value * 0.03 + smoothstep(8.0, -6.0, warm) * 0.03); albedo = mix(albedo, rock, bare); wood *= 1.0 - bare;
    albedo = mix(albedo, uDesert * mix(vec3(1.10, 1.06, 1.0), vec3(1.0, 0.86, 0.72), smoothstep(-0.2, 0.25, n2 - n3 * 0.7)) * (0.92 + 0.2 * soil.patchy), g.rock.x * smoothstep(0.2, 0.7, g.rock.x + ragged * 0.4));
    if (uOcean.x > 0.0) { float beach = smoothstep(9.0, 3.0, above + soil.value * 5.0 + n3 * 2.0) * (1.0 - bare); albedo = mix(albedo, uBeach * mix(0.62, 1.0, smoothstep(0.2, 1.6, above)) * (0.9 + 0.2 * soil.patchy), beach); wood *= 1.0 - beach; }
    // Built-up ground is mown and evenly worn.
    albedo = mix(mix(uGrass * vec3(1.5, 1.2, 1.2), uBeach * 0.7, smoothstep(0.5, 0.95, soil.patchy) * 0.35), albedo, max(g.cover.w, smoothstep(30.0, 300.0, footprint)));
    float snow = smoothstep(-1.5, -5.5, warm + n3 * 5.0) * smoothstep(0.34, 0.14, slope + soil.value * 0.05); return Land(mix(albedo, uPole * (0.94 + 0.12 * soil.value), snow), snow, wood * (1.0 - snow));
}

// Rock, dust and ice: colour follows height and the landforms the terrain reports.
Land barrenLand(Ground g, vec3 d, Detail soil, float slope, float share, float latitude, float footprint, float n1, float n2, float n3) {
    // Low ground collects dark material, heights are bare; wind or splashes paint wide patches over both.
    float lift = uTerrain.w > 0.0 ? share : clamp((vHeight - uTypical.x) / uTypical.y * 0.24, -0.42, 0.60), ragged = n3 * 0.6 + soil.value * 0.35, tone = 0.5 + lift + n1 * 0.32 + n2 * 0.26 + ragged * 0.16 + (soil.patchy - 0.5) * 0.18;
    vec3 albedo = mix(uLow, uMid, smoothstep(0.12, 0.52, tone)); albedo = mix(albedo, uHigh, smoothstep(0.66, 1.05, tone)); albedo *= mix(1.0, 0.74, smoothstep(0.06, 0.30, n1 * 0.7 - n2 * 0.6));
    vec4 kind = smoothstep(vec4(0.25, 0.25, 0.25, 0.02), vec4(0.75, 0.75, 0.75, 0.98), g.rock + (ragged * 0.30 + vec4(n2 * 0.45, 0.0, 0.0, n2 * 0.3)) * step(0.02, g.rock)) * vec4(uSand.w, uPlain.w, uCrack.w, uVolcano.w);
    // Sand lies in sheets with bare ground between, so that a dune field frays out instead of ending.
    kind.x *= smoothstep(-0.06, 0.20, (broad(d, 0.23).w - 0.12) * 1.1 + (n1 - 0.16) * 0.8 + (n2 - 0.16) * 0.5 + (n3 - 0.16) * 0.25 - 0.7 * (1.0 - g.rock.x));
    albedo = mix(albedo, uVolcano.rgb * (0.8 + 0.4 * soil.patchy + 0.5 * n3), kind.w * 0.85); albedo = mix(albedo, uPlain.rgb * (0.85 + 0.3 * soil.patchy + 0.5 * n2), kind.y); albedo = mix(albedo, uSand.rgb * (0.92 + 0.16 * soil.patchy), kind.x);
    albedo = mix(albedo, layered(uCliff, vHeight, footprint, n3 + soil.value), smoothstep(0.045, 0.16, slope + soil.value * 0.015)); albedo = mix(albedo, uCrack.rgb * (0.75 + 0.5 * soil.patchy), smoothstep(0.12, 0.55, g.rock.z + ragged * 0.12) * uCrack.w);
    float warm = mix(COLDEST, WARMEST, g.cover.y) + ragged * 8.0, cold = max(smoothstep(-1.0, -9.0, warm), smoothstep(-0.015, 0.03, latitude - uTerrain.y + ragged * 0.09 + n2 * 0.05 + saturate(share) * 0.45 * step(uTerrain.y, 1.57)) * uTerrain.w), snow = cold * smoothstep(0.35, 0.12, slope);
    return Land(mix(albedo, uPole, snow), snow, 0.0);
}

void main() {
    vec3 d = normalize(vDirection), view = normalize(vRelative), body = d;
    float metres = length(vRelative), radius = uCenter.w;
    vec3 dx = dFdx(vLocal), dy = dFdy(vLocal); float a = length(dx), b = length(dy), stretch = max(a, b) / (min(a, b) + 1e-5), footprint = pow(max(a, b), 0.8) * pow(min(a, b) + 1e-5, 0.2) * mix(1.0, 2.6, smoothstep(1.5, 14.0, stretch));
    // Seen edge-on, every bump becomes a one-pixel-high dash; real ground blends into its mean there instead.
    // Reading along the strip needs less of either: what is left can be as fine as the ground at one's feet.
    float finer = clamp(stretch * 0.7, 1.0, uGrain), fine = footprint / pow(finer, 0.9); vec3 strip = a > b ? dx : dy;
    float calm = 1.0 / (1.0 + 0.016 * stretch * stretch / finer), dusty = saturate(uFeatures.x * 1.6);
    Ground g = Ground(d, vec4(0.5, 0.7, 0.0, 1.0), vec4(0.0)); if (uTerrain.w == 0.0) { g = ground(); body = g.normal; }
#ifdef PLAIN
    vec3 toSky = mat3(uBodyToWorld) * d; bool wet = uOcean.x > 0.0 && vHeight < uOcean.y; float lift = saturate(vHeight / max(1.0, uTerrain.x)); if (wet) body = d;
    vec3 paint = wet ? uDeep : uCover.x > 0.0 ? mix(uGrass, uHigh, lift) : mix(uMid, uHigh, lift);
    oColor = vec4(min(paint * (vSun * saturate(dot(mat3(uBodyToWorld) * body, uToSun.xyz)) + vSky + uAmbient.rgb + moonOn(toSky, toSky)) * vThrough + vHaze, vec3(400.0)), 1.0); return;
#endif
    float height = vHeight, range = uTerrain.x; vec3 broadSlope = vec3(0.0);
    if (uTerrain.w > 0.0) {
        // No terrain data: paint believable continents on the smooth sphere.
        float sum = 0.0, amp = 1.0, scale = 0.31;
        for (int i = 0; i < 6; i++) { vec4 s = broad(d, scale); sum += s.w * amp; broadSlope += s.xyz * amp * scale; amp *= 0.52; scale *= 2.27; }
        height = (sum * 1.25 + 0.06) * range;
    }
    float level = uOcean.x > 0.0 ? uOcean.y : -range, above = height - level;
    vec4 n1 = broad(d, 0.83), n2 = broad(d, 3.7), n3 = broad(d, 17.0);
    float latitude = asin(clamp(abs(d.y), 0.0, 1.0));
    Detail soil = detail(uGroundNoise, fine, 0.0, mix(1.0, 160.0, dusty), strip, finer); soil.slope *= calm; soil.value *= sqrt(calm); soil.patchy = mix(0.55, soil.patchy, sqrt(calm));
    // Ragged shorelines, scaled to what a pixel can show.
    float share = uOcean.x > 0.0 ? saturate(above / max(1.0, range * 0.8)) : height / max(1.0, range * (uTerrain.w > 0.0 ? 1.0 : 0.7));
    bool sea = uOcean.x > 0.0 && above + (n3.w * 0.6 + soil.value * 0.35) * min(footprint * 2.0, 60.0) < 0.05;
    if (sea) body = d;

    mat3 toWorld = mat3(uBodyToWorld); vec3 up = toWorld * d, geometric = toWorld * body, sun = vSun, sky = vSky, v = -view, color; float sunCos = dot(up, uToSun.xyz);
    if (metres < 20000.0) sun *= craftShadow(vRelative, geometric);
#ifndef LOW
    if (dot(sun, vec3(1.0)) > 0.0) sun *= cloudShadow(vRelative * 0.001 - uCenter.xyz, log2(max(footprint, 88.0) / 88.0));   // clouds have finer edges than the mesh has cells
#endif
    vec3 open = sun; vec2 shelter = uSheltered == 1 && !sea ? terrainLight(vRelative) : vec2(1.0); sun *= shelter.x;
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
        color = water * (sun * saturate(dot(geometric, uToSun.xyz)) + ambient) * (1.0 - f) + reflected * f + sun * min(vec3(60.0), specular(n, v, uToSun.xyz, vec3(0.02), rough));
        // Breakers roll in along lines of equal depth.
        float roll = sin(shore * 3.4 + uWaveClock * 21.0 + n3.w * 30.0 + soil.value * 4.0), surf = smoothstep(2.4, 0.2, shore) * smoothstep(0.35, 0.95, roll) + smoothstep(0.35, 0.0, shore);
        float foam = saturate(surf) * smoothstep(0.0, 0.45, soil.value + 0.30) * smoothstep(30.0, 3.0, footprint);
        color = mix(color, vec3(0.75) * (sun * max(0.0, sunCos) + ambient), foam * 0.8);
        color += water * moonOn(up, n) + uMoonLight.rgb * smoothstep(0.0, 0.1, dot(up, uMoon.xyz)) * min(vec3(12.0), specular(n, v, uMoon.xyz, vec3(0.02), max(rough, 0.13)));
        pointLights(vRelative, n, v, water, vec3(0.02), max(rough, 0.2), color);
    } else {
        float relief = uTerrain.z; vec3 n = body;
        if (uTerrain.w > 0.0) n = bend(n, broadSlope, 0.055 * relief);
        float slope = 1.0 - dot(n, d);
        Land land; if (uCover.x > 0.0) land = livingLand(g, d, soil, slope, above, footprint, metres, n2.w, n3.w); else land = barrenLand(g, d, soil, slope, share, latitude, footprint, n1.w, n2.w, n3.w);
        float smoothness = max(land.snow * 0.55, g.rock.x * 0.45 * max(uSand.w, uCover.x));
        n = bend(n, soil.slope, 0.030 * relief * (1.0 - smoothness) * (1.0 - 0.5 * dusty) * (hasAir() ? mix(0.3, 1.0, smoothstep(0.0, 0.40, sunCos)) : 1.0) * mix(1.0, 0.4, smoothstep(60.0, 1500.0, footprint) * (1.0 - uTerrain.w)) * mix(1.0, 1.8, smoothstep(0.02, 0.2, slope)) * (uCover.x > 0.0 ? 0.62 + 0.9 * land.wood : 1.0));
        Detail pits = Detail(vec3(0.0), 0.0, 0.0);
        if (uFeatures.x > 0.0) { float fresh = uFeatures.x * (1.0 - 0.5 * g.rock.x * uSand.w); pits = detail(uCraterNoise, fine, 1.0, 420.0, strip, finer); pits.slope *= calm; pits.value *= sqrt(calm); n = bend(n, pits.slope, 0.115 * fresh * mix(1.0, 0.6, smoothstep(60.0, 1500.0, footprint))); }

        vec3 albedo = land.albedo; float vary = uCover.x > 0.0 ? 0.28 : 1.0;
        albedo *= clamp(1.0 + vary * (soil.patchy * 0.55 - 0.28 + soil.value * 0.35 + n3.w * 0.22 + n2.w * 0.18), 0.25, 1.5);
        albedo = mix(albedo, albedo * vec3(1.10, 0.98, 0.86), vary * saturate(soil.value * 1.2 + n3.w)); albedo *= 1.0 + saturate(pits.value * 0.6) * 0.35 * uFeatures.x;
        vec3 emission = vec3(0.0);
        if (uFeatures.y > 0.0) {
            // Long cracks: where warped noise crosses its mean, sampled without its grit, which would cross everywhere.
            vec3 q = d + 0.010 * textureLod(uGroundNoise, d * 1.1 + uSeedOffset, 3.0).xyz + 0.0012 * textureLod(uGroundNoise, d * 5.3 + uSeedOffset, 2.5).xyz; float crack = 0.0, scale = 0.21, mean = textureLod(uGroundNoise, vec3(0.5), 7.0).w;
            for (int i = 0; i < 4; i++) {
                vec4 s = textureLod(uGroundNoise, (i % 2 == 0 ? q.zxy : q.yzx) * scale + uSeedOffset, 3.5); float steep = max(0.4, length(s.xyz - d * dot(s.xyz, d))) * scale, far = abs(s.w - mean) / steep;   // roughly radians to the crossing
                float width = max(0.0075 / (1.0 + 1.6 * float(i)), footprint / (radius * 1000.0) * 1.2); crack = max(crack, smoothstep(width, width * 0.2, far) * (1.0 - 0.17 * float(i))); scale *= 2.15;
            }
            if (uFeatures.w == 4.0) {
                // Molten rock breaks through on the plains and in the summit craters, not on old high ground.
                float molten = uTerrain.w > 0.0 ? smoothstep(0.05, 0.42, n1.w + n2.w * 0.35) : max(smoothstep(0.35, 0.95, g.rock.y) * 0.9, smoothstep(0.70, 1.0, g.rock.w) * 0.5);
                float vent = smoothstep(0.30, 0.50, textureLod(uGroundNoise, d * 2.3 + uSeedOffset, 2.5).w + textureLod(uGroundNoise, d * 9.0 + uSeedOffset, 1.5).w * 0.35), lakes = smoothstep(0.90, 1.0, g.rock.w) * smoothstep(0.44, 0.56, broad(d, 13.0).w + 0.35 * broad(d, 61.0).w), hot = saturate(crack * molten + vent * molten + lakes) * uFeatures.y;
                emission = uGlow * hot * hot * (0.2 + 1.2 * soil.patchy * soil.patchy); albedo = mix(albedo, uCliff * 0.4, saturate(max(crack * molten, hot * 2.0) * 1.2));
            } else albedo = mix(albedo, uCliff, crack * 0.85 * uFeatures.y * (uCrack.w > 0.0 ? 0.35 : 1.0));
        }
        // A pixel holds many facets, so light fades out over a range of slopes rather than at one edge.
#ifdef LOW
        n = normalize(n + (body - d) * 0.25);   // coarser maps have averaged steep slopes away
#endif
        vec3 normal = toWorld * n; float raw = dot(normal, uToSun.xyz), spread = mix(0.05, 0.16, dusty), nl = 0.5 * (raw + sqrt(raw * raw + spread * spread)) * smoothstep(-0.45, 0.10, raw), nv = saturate(dot(normal, v));
        // Dust without air scatters straight back, which is why a full moon looks flat and shadows
        // vanish around the point opposite the sun.
        float powder = mix(nl, 1.35 * nl / (nl + nv + 0.1), hasAir() ? 0.15 : 0.55);
        if (!hasAir()) { float opposite = acos(clamp(dot(v, uToSun.xyz), -1.0, 1.0)); powder *= 0.92 + 0.55 / (1.0 + tan(opposite * 0.5) * 14.0); }
        // Bumps must not light up ground the sun has already left.
        powder *= smoothstep(-0.03, 0.05, dot(geometric, uToSun.xyz)) * (1.0 - 0.25 * land.wood);
        float cavity = saturate(1.0 + soil.value * 0.5);
        color = albedo * (sun * powder + ambient * cavity) + emission;
        // Sky and lit ground near the camera also reach shaded faces.
        vec3 lit = normalize(up * 0.35 - uToSun.xyz + up * sunCos); float facing = 0.35 + 0.65 * (0.5 + 0.5 * dot(normal, lit));   // it comes from ground that faces the sun
        color += albedo * (hasAir() ? uGround.rgb * 0.60 : vec3(luminance(uGround.rgb) * 0.75 + 0.05)) * open * mix(0.45, 1.0, shelter.x) * sqrt(saturate(sunCos)) * (1.0 - 0.7 * nl) * facing * mix(0.75, 1.3, shelter.y);
        if (uFeatures.z > 0.0) {
            float night = smoothstep(0.05, -0.12, sunCos), people = smoothstep(0.02, 0.30, n2.w + n1.w * 0.6) * smoothstep(0.5, 0.1, share) * smoothstep(1.15, 0.85, latitude) * (1.0 - land.snow) * smoothstep(0.22, 0.45, g.cover.x);
            if (night * people > 0.0) color += cityLights(d, footprint, n3.w) * uFeatures.z * night * people;
        }
        color += albedo * moonOn(up, normal) * shelter.y;
        pointLights(vRelative, normal, v, albedo, vec3(0.03), 0.8, color);
    }
    oColor = vec4(min(color * vThrough + vHaze, vec3(400.0)), 1.0);
}
