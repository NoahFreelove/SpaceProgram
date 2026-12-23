// Water, from beside a hull up to orbit. The near sea is a mesh of its own that rises and falls (sea.vert, sea.frag), everything else
// belongs to the terrain (planet.frag). Both get their colour here, so nobody can tell where one ends.
// Needs body.glsl, lighting.glsl, relief.glsl, uGroundNoise, uPatterns, uSeedOffset, uShallow, uDeep and uOcean.
#include "waves.glsl"
// Light comes up steeper than it is seen, because it is bent at the surface.
float pathFrom(float depth, float c) { return depth / sqrt(1.0 - (1.0 - c * c) / 1.77); }
// Breakers roll in along lines of equal depth, in sets.
float surf(float depth, float footprint, float ragged, float broadly) {
    if (depth > 3.5 || uSeaNow.y <= 0.0) return 0.0; float roll = sin(depth * 3.4 + uSeaNow.w * 2.0 * PI + broadly * 30.0 + ragged * 3.0), line = smoothstep(2.6, 0.2, depth) * smoothstep(0.35, 0.95, roll) + smoothstep(0.35, 0.0, depth);
    return saturate(line) * smoothstep(0.0, 0.45, ragged + 0.30) * smoothstep(30.0, 3.0, footprint) * uWater.y;
}
// Patches of ruffled and of smooth water, from hundreds of metres to kilometres wide.
float ruffled(vec3 d, float footprint, float radius) { float metre = radius / 128.0; return textureLod(uGroundNoise, d * 210.0 + uSeedOffset, max(0.0, log2(footprint * 210.0 / metre))).w; }

// Which of two parts of its square each group of waves shows at a place, 0..1: patches that are some squares wide.
vec3 patchAt(vec3 d, float footprint, float radius) {
    const vec3 WIDE = vec3(2100.0, 640.0, 170.0); vec3 from = vec3(0.10, 0.035, 0.010), some = smoothstep(from, from * 3.0, vec3(footprint)), sum = vec3(0.0);
    for (int g = 0; g < 3; g++) if (some[g] > 0.0 && footprint < WIDE[g] * 0.02) sum[g] = some[g] * smoothstep(-0.07, 0.07, textureLod(uGroundNoise, d * (radius / WIDE[g]) + vec3(0.37, 0.11, 0.73) * float(g + 1), max(0.0, log2(footprint * 128.0 / WIDE[g]))).w);
    return sum;
}

// ---- what lies in it --------------------------------------------------------

struct Stir { vec3 slope; float foam, shelter; };   // world axes; shelter: share of the sky that a hull does not hide
// Rings around hulls, and what splashes have left behind.
Stir stirred(vec3 rel, vec3 up, float footprint, float ragged) {
    Stir s = Stir(vec3(0.0), 0.0, 1.0); float clock = uSunLight.w;
    for (int i = 0; i < min(uSeaCount.x, HULLS); i++) {
        vec3 p = rel - uHull[i].xyz, along = uHullAlong[i].xyz; p -= up * dot(p, up); float reach = length(along), t = reach > 0.01 ? clamp(dot(p, along) / (reach * reach), -1.0, 1.0) : 0.0; vec3 to = p - along * t; float far = length(to), off = far - uHull[i].w; if (off > 14.0) continue;
        vec3 way = to / max(far, 0.01); float stir = uHullAlong[i].w, out_ = max(off, 0.0), fade = stir * exp(-out_ * 0.42) * smoothstep(14.0, 8.0, off);
        // Two trains of small waves that run outwards; neither is a perfect ring.
        float bent = off + ragged * 0.35; s.slope += way * fade * (0.13 * cos(bent * 5.2 - clock * 6.0) * smoothstep(0.5, 0.1, footprint) + 0.09 * cos(bent * 9.4 - clock * 9.6 + 1.3) * smoothstep(0.28, 0.06, footprint));
        s.foam = max(s.foam, exp(-out_ * out_ * 7.0) * (0.45 + 0.4 * stir) + 0.30 * stir * stir * exp(-out_ * 0.9)); s.shelter *= 1.0 - 0.55 * exp(-out_ / max(0.4, uHull[i].w * 0.7));
    }
    for (int i = 0; i < min(uSeaCount.y, MARKS); i++) {
        vec3 to = rel - uMark[i].xyz; to -= up * dot(to, up); float far = length(to); vec4 ring = uMarkRing[i]; vec3 way = to / max(far, 0.01);
        float x = (far + ragged * 0.4 * min(1.0, ring.z) - ring.x) / ring.z; if (abs(x) < 3.0 && ring.y > 0.0) { s.slope += way * ring.y * cos(x * 4.2) * exp(-x * x * 0.7) * smoothstep(ring.z * 0.7, ring.z * 0.15, footprint); s.foam = max(s.foam, ring.y * 1.4 * exp(-x * x * 2.0)); }
        s.foam = max(s.foam, ring.w * smoothstep(1.15, 0.35, far / max(0.1, uMark[i].w) + ragged * 0.35));
    }
    return s;
}

// ---- its colour ----------------------------------------------------------------

struct Bright { vec3 sun, sky; };   // what arrives at the water of the current sun, and of the sky
// A point of the sea as somebody sees it. All directions in world axes.
struct SeaPoint {
    vec3 up, view;       // away from the ground; from the water to the eye
    vec3 slope;          // of the waves that a pixel can show
    float unseen;        // mean square slope of those it cannot
    float lift;          // height of the water here, as a share of the waves
    float foam;          // share of the pixel under foam
    float depth;         // metres of water below
    float path;          // metres that light comes up through it to the eye
    float sunken;        // metres below the surface of something that is not the bed; 0 for the bed
    vec3 behind;         // what lies down there, lit as if there were no water
    float tint;          // -1..1, uneven colour of the open sea
    vec3 mirrored; float mirrors;   // a hull seen in the water, and how much of it
};
// Light is lost soonest in those colours that shallow water does not have.
vec3 clearness() { vec3 kept = max(uShallow, vec3(1e-3)); return pow(min(vec3(8.0), max(kept.r, max(kept.g, kept.b)) / kept), vec3(1.25)) * (0.72 / max(0.05, uWater.z)); }

struct SeaLook { vec3 n; float nv, f, rough; vec3 water, glass; };
SeaLook lookOf(SeaPoint s) {
    float c = clamp(dot(s.up, s.view), 1e-3, 1.0), across = sqrt(max(1e-6, 1.0 - c * c)); vec3 near = (s.view - s.up * c) / across;
    // Sides of waves that face away are hidden behind their crests. What is seen of a slope is pressed together towards the eye, without an edge.
    float facing = -dot(s.slope, near), least = -c / across, soft = 0.05 + 0.45 * sqrt(s.unseen + 0.004), x = (facing - least) / soft, shown = x > 12.0 ? facing : least + soft * log(1.0 + exp(x)), clear = max(c + shown * across, 1e-3);
    vec3 slope = s.slope + near * (facing - shown); float spread = sqrt(s.unseen), tilt = s.unseen / sqrt(clear * clear + s.unseen * 0.64);   // the unseen ones lean towards the eye for the same reason
    vec3 plain = normalize(s.up - slope), n = normalize(s.up - slope + near * tilt); float nv = clamp(dot(plain, s.view), 1e-3, 1.0);
    // Mean mirror of a rough sea (Bruneton 2010).
    float f = 0.02 + 0.98 * pow(1.0 - nv, 5.0 * exp(-2.69 * spread)) / (1.0 + 22.7 * pow(spread, 1.5));
    vec3 through = exp(-clearness() * max(0.0, s.path)); vec3 water = mix(uShallow, uDeep * (1.0 + 0.35 * s.tint), smoothstep(4.0, 70.0, s.depth)) * (1.0 - through.g);
    return SeaLook(n, nv, f, pow(max(s.unseen, pow(uOcean.z, 4.0)), 0.25), water, s.sunken > 0.0 ? exp(-clearness() * (s.path * 1.6 + s.sunken * 3.5)) * 0.36 : through);   // light has had to get down to a hull, too
}
// Light of the current sun: into the water, through the crests, and thrown back by the surface.
vec3 sunOnWater(SeaPoint s, SeaLook k, vec3 sun) {
    vec3 l = uToSun.xyz; float high = saturate(dot(s.up, l)); vec3 color = k.water * sun * high * (1.0 - k.f);
    // Looking towards a low sun, the thin top of a wave lets its light through.
    float against = saturate(dot(-s.view, l) * 0.5 + 0.5), thin = saturate(0.30 + 0.9 * s.lift) * saturate(0.45 + 1.6 * -dot(s.slope, normalize(l - s.up * dot(l, s.up) + 1e-4)));
    color += uShallow * sun * (1.0 - k.f) * (0.20 * pow(against, 4.0) * thin + 0.05 * saturate(s.lift + 0.2)) * smoothstep(0.0, 0.12, dot(s.up, l)) * smoothstep(1.0, 6.0, s.depth);
    return color + sun * min(vec3(90.0), specular(k.n, s.view, l, vec3(0.02), k.rough)) * smoothstep(-0.02, 0.02, dot(s.up, l));
}
// Whitecaps: the share of the sea that is white in a wind (Monahan 1980), and where the water is pushed together most.
float whitecaps(Swell w, float wind) {
    float share = min(0.25, 3.84e-6 * pow(max(wind, 0.1), 3.41) * 1.3) * uWater.y; if (share < 1e-6) return 0.0;
    float all = uSeaSeen[0].x + uSeaSeen[0].y + uSeaSeen[0].z * CAP * CAP, a = -log(share), over = 1.42 * sqrt(max(0.0, a)) - 0.60;   // so many standard deviations above the mean
    if (uWater.w == 0.0 || uSeaNow.y <= 0.0 || all < 1e-7) return share; float left = max(0.0, all - w.capped), x = (w.crest - over * sqrt(all)) / sqrt(left + 0.06 * all); return 1.0 / (1.0 + exp(-1.7 * clamp(x, -30.0, 30.0)));
}
// Mean square slope of the whole sea in a wind (Cox and Munk 1954).
float slopes(float wind) { return pow(uOcean.z, 4.0) + 0.003 + 0.00512 * wind; }

// Foam is a net of bubbles where it is thin, and white where it is thick. `lace`: 0..1, high on its threads. Too small to see, it only whitens.
const float FOAM = 8.0;   // layer of uPatterns; a test compares it
float netted(float foam, float lace, float footprint) { float there = smoothstep(1.05 - foam, 1.70 - foam, lace) * mix(0.50, 0.92, foam); return mix(there, foam * 0.65, smoothstep(0.10, 0.6, footprint)); }
// `at`: where the origin of `local` lies in the smallest group's square.
float laceAt(vec3 base[GROUPS], vec3 local, vec3 d, vec3 dx, vec3 dy) {
    vec3 m = abs(d), e, n; int axis = m.x >= m.y && m.x >= m.z ? 0 : m.y >= m.z ? 1 : 2; seaAxes(d, axis, e, n); float per = uSeaPer.z * 2.0; vec3 at = base[2] * 2.0 + local * per; vec2 uv = vec2(dot(e, at), dot(n, at)), ux = vec2(dot(e, dx), dot(n, dx)) * per, uy = vec2(dot(e, dy), dot(n, dy)) * per;
    // Meshes as wide as an arm, a hand and a finger. Only together do they look like bubbles and not like scraps of paper.
    const mat2 turn = mat2(2.0, 1.0, -1.0, 2.0), third = mat2(6.0, 5.0, -5.0, 6.0); return textureGrad(uPatterns, vec3(uv, FOAM), ux, uy).a * 0.50 + textureGrad(uPatterns, vec3(turn * uv + 0.3, FOAM), turn * ux, turn * uy).a * 0.38 + textureGrad(uPatterns, vec3(third * uv + 0.7, FOAM), third * ux, third * uy).a * 0.32;
}

vec3 seaColor(SeaPoint s, Bright one, Bright two, vec3 ambient, vec3 sky, float altitude, out SeaLook k) {
    k = lookOf(s); vec3 mirror = reflect(-s.view, k.n); float low = dot(mirror, s.up); mirror = normalize(mirror + s.up * max(0.0, 0.03 - low));
    vec3 reflected = mix(environmentSpecular(mirror, k.rough), sky * vec3(0.75, 0.95, 1.15), smoothstep(4.0, 30.0, altitude)); reflected = mix(reflected, s.mirrored, s.mirrors);
    vec3 color = (k.water * ambient + s.behind * k.glass) * (1.0 - k.f) + reflected * k.f, light = ambient + one.sun * saturate(dot(s.up, uToSun.xyz)); color += sunOnWater(s, k, one.sun);
#ifdef TWIN
    turnTo(1); color += sunOnWater(s, k, two.sun); light += two.sun * saturate(dot(s.up, uToSun.xyz)); turnTo(0);
#endif
    color += k.water * moonOn(s.up, k.n) + uMoonLight.rgb * smoothstep(0.0, 0.1, dot(s.up, uMoon.xyz)) * min(vec3(12.0), specular(k.n, s.view, uMoon.xyz, vec3(0.02), max(k.rough, 0.13)));
    return mix(color, vec3(0.72, 0.76, 0.78) * (0.72 + 0.28 * s.foam) * (light + moonOn(s.up, s.up)), s.foam);
}
