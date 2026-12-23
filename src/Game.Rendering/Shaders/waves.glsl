// The shape of the sea: where its surface is, and how it slopes. Vertices and pixels ask the same functions.
// Needs body.glsl.
#include "seablock.glsl"
layout(binding = 26) uniform sampler2DArray uWaveShift;   // to the east, to the north, up
layout(binding = 27) uniform sampler2DArray uWaveSlope;   // slope to the east and north, how far the water is stretched there
layout(binding = 30) uniform sampler2DArray uReliefBed;   // height of the solid ground, laid out like the heights that throw shadows
uniform vec4 uWater;     // mean wind m/s, foam, metres one can see into it, 1 where the waves above belong to this body
uniform float uReads;    // places along a pixel's strip of water that are read

// ---- the surface ----------------------------------------------------------

// Which way east and north run on one side of a cube around the world. SeaSwell.Lay does the same for hulls.
void seaAxes(vec3 d, int axis, out vec3 east, out vec3 north) {
    float s = d[axis] < 0.0 ? -1.0 : 1.0;
    if (axis == 0) { east = vec3(0.0, 0.0, -s); north = vec3(0.0, 1.0, 0.0); } else if (axis == 1) { east = vec3(1.0, 0.0, 0.0); north = vec3(0.0, 0.0, -s); } else { east = vec3(s, 0.0, 0.0); north = vec3(0.0, 1.0, 0.0); }
}
struct Laid { int first, next; float second; };
Laid laid(vec3 d, float radius) {
    vec3 m = abs(d); int most = m.x >= m.y && m.x >= m.z ? 0 : m.y >= m.z ? 1 : 2, next = most == 0 ? (m.y >= m.z ? 1 : 2) : most == 1 ? (m.x >= m.z ? 0 : 2) : (m.x >= m.y ? 0 : 1);
    return Laid(most, next, 0.5 * smoothstep(SEAM / radius, 0.0, m[most] - m[next]));
}
// Wind over a place, m/s. SeaSwell.WindOf does the same.
float windOver(vec3 d) {
    float gust = 0.0; for (int i = 0; i < 4; i++) gust += sin(dot(uSeaGust[i].xyz, d) + uSeaGust[i].w);
    return uWater.x * (0.30 + 1.45 * pow(0.5 + 0.5 * clamp(gust / 2.6, -1.0, 1.0), 1.25));
}

struct Swell { vec3 slope; float height, crest, seen, capped; };   // body axes; crest: how far the water is pushed together; seen: mean square slope as drawn; capped: that of what makes the crest
const float CAP = 0.4;   // share of the shortest waves that count for it: a breaker is as long as the wave that carries it
const mat2 TURN = mat2(12.0, 5.0, -5.0, 12.0) / 13.0;
// Surface at a pixel. `base` is where the origin of `local` lies in each square.
Swell swellAt(vec3 base[GROUPS], vec3 local, vec3 d, vec3 dx, vec3 dy, float footprint, float radius) {
    Swell w = Swell(vec3(0.0), 0.0, 0.0, 0.0, 0.0); if (uWater.w == 0.0 || uSeaNow.y <= 0.0) return w; Laid lie = laid(d, radius);
    for (int g = 0; g < GROUPS; g++) {
        float per = uSeaPer[g], halved = log2(max(1.0, footprint * per * WAVE_TEXELS)); if (halved > float(HALVINGS - 1)) continue;
        int h = int(halved); float seen = mix(uSeaSeen[h][g], uSeaSeen[min(h + 1, HALVINGS - 1)][g], halved - float(h)); w.seen += seen; w.capped += g < 2 ? seen : g == 2 ? seen * CAP * CAP : 0.0;
        // Many repeats of a square in one picture would be seen. From further off half of the water is therefore the same square turned by
        // an angle whose sides are 5, 12 and 13: the two together only repeat after 13 squares.
        float from = g == 0 ? 0.10 : g == 1 ? 0.035 : 0.010, other = 0.5 * (g < 3 ? smoothstep(from, from * 3.0, footprint) : 1.0);
        for (int k = 0; k < 2; k++) {
            if (k == 1 && lie.second <= 0.002) break;
            vec3 e, n; seaAxes(d, k == 0 ? lie.first : lie.next, e, n); vec3 at = base[g] + local * per; vec2 uv = vec2(dot(e, at), dot(n, at)), ux = vec2(dot(e, dx), dot(n, dx)) * per, uy = vec2(dot(e, dy), dot(n, dy)) * per; float share = k == 0 ? 1.0 - lie.second : lie.second;
            vec4 s = textureGrad(uWaveSlope, vec3(uv, float(g)), ux, uy); if (other > 0.0) { vec4 t = textureGrad(uWaveSlope, vec3(TURN * uv + vec2(0.37, 0.54), float(g)), TURN * ux, TURN * uy); t.xy = t.xy * TURN; s = mix(s, t, other) / sqrt(other * other + (1.0 - other) * (1.0 - other)); }
            w.slope += (e * s.x / max(0.4, 1.0 + s.z) + n * s.y / max(0.4, 1.0 + s.w)) * share; w.crest -= g < 3 ? (s.z + s.w) / STRETCH * share * (g == 2 ? CAP : 1.0) : 0.0;
            if (g < 2) w.height += textureGrad(uWaveShift, vec3(uv, float(g)), ux, uy).z * share;
        }
    }
    // Close to the eye the shortest waves carry smaller ones, five times as fine.
    float close = smoothstep(0.03, 0.008, footprint);
    if (close > 0.0) {
        vec3 e, n; seaAxes(d, lie.first, e, n); float per = uSeaPer.w * 5.0; vec3 at = base[3] * 5.0 + local * per; vec2 s = textureGrad(uWaveSlope, vec3(dot(n, at), dot(e, at), 3.0), vec2(dot(n, dx), dot(e, dx)) * per, vec2(dot(n, dy), dot(e, dy)) * per).yx * 0.8 * close;
        w.slope += e * s.x + n * s.y; w.seen += 0.64 * close * close * uSeaSeen[0].w;
    }
    w.slope -= d * dot(w.slope, d); return w;
}
// How far the surface has gone from its place, body axes. `cell`: distance between two vertices.
vec3 shiftAt(vec3 local, vec3 d, float cell, float radius) {
    vec3 sum = vec3(0.0); Laid lie = laid(d, radius);
    for (int g = 0; g < 3; g++) {
        float per = uSeaPer[g], halved = log2(max(1.0, cell * per * WAVE_TEXELS)); if (halved > 7.0) continue;
        for (int k = 0; k < 2; k++) {
            if (k == 1 && lie.second <= 0.002) break;
            vec3 e, n; seaAxes(d, k == 0 ? lie.first : lie.next, e, n); vec3 at = uSeaBase[g].xyz + local * per, s = textureLod(uWaveShift, vec3(dot(e, at), dot(n, at), float(g)), halved).xyz, along = e * s.x + n * s.y, over = cross(e, n);
            sum += (d * s.z + along - over * (dot(along, d) / dot(over, d))) * (k == 0 ? 1.0 - lie.second : lie.second);
        }
    }
    return sum;
}

// Waves lie down where the water is shallower than they are high.
float shoal(float depth) { return 1.0 - exp(-max(0.0, depth) / (1.2 + 0.9 * uSeaNow.z)); }
// Metres of water below a place, from the maps that the relief of the land is kept in. Needs relief.glsl.
float seaDepth(vec3 rel, float level) {
    vec2 p = vec2(dot(uReliefU.xyz, rel) + uReliefU.w, dot(uReliefV.xyz, rel) + uReliefV.w);
    for (int i = 0; i < min(uReliefInfo.x, MAX_RELIEF); i++) { vec4 at = uReliefLevel[i]; vec2 off = (p - at.xy) * at.z; if (max(abs(off.x), abs(off.y)) > 0.49) continue; float solid = textureLod(uReliefBed, vec3(off + 0.5, at.w), 0.0).r; return solid < -1e8 ? 300.0 : level - solid; }
    return 300.0;
}
