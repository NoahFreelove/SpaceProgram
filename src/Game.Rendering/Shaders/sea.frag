#include "body.glsl"
#include "lighting.glsl"
#include "relief.glsl"
// The sea near the camera. The ground below it and whatever floats in it are drawn already and are seen through it.
centroid in vec3 vRelative;
in vec3 vLocal;
centroid in vec3 vDirection;
centroid in vec3 vSun;
centroid in vec3 vSky;
centroid in vec3 vHaze;
centroid in vec3 vThrough;
#ifdef TWIN
centroid in vec3 vSun2;
#endif
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform sampler2DArray uPatterns;
layout(binding = 28) uniform sampler2D uBehind;        // the picture so far
layout(binding = 29) uniform sampler2D uBehindDepth;
uniform vec3 uShallow, uDeep, uSeedOffset;
uniform vec4 uOcean;
uniform vec3 uSink;
#include "sea.glsl"
#include "fire.glsl"

float distanceAt(vec2 uv, vec3 ray) { float z = textureLod(uBehindDepth, uv, 0.0).r; return z <= 0.0 ? 1e9 : uForward.w / (z * max(1e-4, dot(ray, uForward.xyz))); }
// The same of whatever is closest to the eye around a place in the picture.
float nearest(vec2 uv, vec3 ray) { vec4 z = textureGather(uBehindDepth, uv); float most = max(max(z.x, z.y), max(z.z, z.w)); return most <= 0.0 ? 1e9 : uForward.w / (most * max(1e-4, dot(ray, uForward.xyz))); }
vec3 arriving(vec3 sun, vec3 up, float metres, float footprint) {
    if (metres < 20000.0) sun *= craftShadow(vRelative, up);
    if (dot(sun, vec3(1.0)) > 0.0) sun *= cloudShadow(vRelative * 0.001 - uCenter.xyz, log2(max(footprint, 88.0) / 88.0));
    return sun;
}
// A hull next to this water, seen in it: a few looks along the mirrored ray at what is in the picture.
vec4 mirrorOf(vec3 from, vec3 way, vec3 up, float metres) {
    float close = 0.0; for (int i = 0; i < min(uSeaCount.x, HULLS); i++) close = max(close, 1.0 - smoothstep(6.0, 14.0, length(from - uHull[i].xyz) - length(uHullAlong[i].xyz) - uHull[i].w)); if (close <= 0.0) return vec4(0.0);
    way = normalize(way + up * max(0.0, 0.12 - dot(way, up))); float t = 0.10, before = 0.0;
    for (int i = 0; i < 26; i++) {
        vec3 at = from + way * t; vec4 p = uViewProj * vec4(at, 1.0); if (p.w <= 0.0) break; vec2 uv = p.xy / p.w * 0.5 + 0.5; if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) break;
        float behind = length(at) - distanceAt(uv, normalize(at));
        if (behind > 0.0 && behind < 0.25 + (t - before) * 1.5) {
            // Between this look and the one before it is where the ray went in.
            for (int k = 0; k < 4; k++) { float half_ = (before + t) * 0.5; at = from + way * half_; p = uViewProj * vec4(at, 1.0); vec2 mid = p.xy / p.w * 0.5 + 0.5; if (length(at) > distanceAt(mid, normalize(at))) { t = half_; uv = mid; } else before = half_; }
            return vec4(textureLod(uBehind, uv, 0.0).rgb, close * smoothstep(9.0, 4.0, t));
        }
        before = t; t = t * 1.15 + 0.07;
    }
    return vec4(0.0);
}
void main() {
    vec3 d = normalize(vDirection), view = normalize(vRelative), v = -view; mat3 toWorld = mat3(uBodyToWorld); vec3 up = toWorld * d, dx = dFdx(vLocal), dy = dFdy(vLocal); float metres = length(vRelative), radius = uCenter.w * 1000.0;
    float a = length(dx), b = length(dy), footprint = pow(max(a, b), 0.8) * pow(min(a, b) + 1e-5, 0.2), fine = max(min(a, b), max(a, b) / uReads) + 1e-6, charted = seaDepth(vRelative, uOcean.y);
    vec4 n1 = textureLod(uGroundNoise, d * 0.83 + uSeedOffset, 0.0), n3 = textureLod(uGroundNoise, d * 17.0 + uSeedOffset, 0.0); vec3 base[GROUPS]; for (int i = 0; i < GROUPS; i++) base[i] = uSeaBase[i].xyz;
    Swell w = swellAt(base, vLocal, d, dx, dy, fine, radius); float calm = shoal(charted), wind = windOver(d) * (1.0 + 0.8 * ruffled(d, footprint, radius));

    // What is behind the surface: the bed where it is shallow, a hull, or nothing for a long way. Light is bent at the surface, so ripples shake the picture;
    // nothing that stands out of the water may get into it that way.
    vec2 uv = gl_FragCoord.xy * uViewport.zw; float c = max(dot(up, v), 0.02), path = distanceAt(uv, view) - metres, first = path * c; vec3 lean = toWorld * w.slope * calm;
    vec2 bent = uv - vec2(dot(lean, normalize(uRight.xyz)), dot(lean, normalize(uUp.xyz))) * saturate(path * c) * 0.12 / (1.5 + metres * 0.1); float path2 = nearest(bent, view) - metres; bool shaken = path > 0.0 && path2 > 0.02; if (shaken) path = path2; else bent = uv;
    vec3 behind = path > 0.0 ? max(vec3(0.0), textureLod(uBehind, bent, 0.0).rgb - vHaze) / max(vThrough, vec3(0.02)) : vec3(0.0); if (path <= 0.0) path = 1e6;
    float below = path * c, bottom = min(charted, uSink.x); bool thing = metres < 700.0 && below < bottom * 0.8 - 0.15 - metres * 0.004; float depth = thing ? charted : max(min(below, 300.0), charted > uSink.x * 0.8 ? charted : 0.0); if (!thing) path = max(min(path, 300.0), pathFrom(depth, c));

    float wild = n3.w + w.height * 0.3 + dot(w.slope, vec3(3.0)); Stir stir = stirred(vRelative, up, footprint, wild); lean += stir.slope;
    SeaPoint s; s.up = up; s.view = v; s.slope = lean; s.unseen = max(1e-5, slopes(wind) - w.seen) * mix(0.3, 1.0, calm); s.lift = w.height / max(0.3, uSeaNow.z) * calm; s.depth = depth; s.path = path; s.sunken = thing ? below : 0.0; s.behind = behind; s.tint = n1.w; vec3 bright = normalize(up - lean * 0.4); vec4 image = mirrorOf(vRelative, reflect(view, dot(bright, v) < 0.02 ? up : bright), up, metres); s.mirrored = image.rgb; s.mirrors = image.a;
    s.foam = netted(max(max(whitecaps(w, wind), surf(charted - w.height * calm * 0.5, footprint, textureLod(uGroundNoise, d * (radius / 1900.0) + uSeedOffset, max(0.0, log2(footprint * 0.07))).w * 3.0, n3.w)), stir.foam * min(1.0, uWater.y * 1.2)), footprint > 0.6 ? 0.5 : laceAt(base, vLocal, d, dx, dy), footprint);
    vec3 ambient = (vSky + uAmbient.rgb) * stir.shelter, sun = arriving(vSun, up, metres, footprint), second = vec3(0.0);
#ifdef TWIN
    turnTo(1); second = arriving(vSun2, up, metres, footprint); turnTo(0);
#endif
    SeaLook k; vec3 color = seaColor(s, Bright(sun, vSky), Bright(second, vSky), ambient, vSky, length(uCenter.xyz) - uCenter.w, k); pointLights(vRelative, k.n, v, k.water, vec3(0.02), max(k.rough, 0.2), color);
    if (uMeltSite.w > 0.0) { Front f = frontAt(mat3(uMeltTurn) * d, footprint); color += 0.02 * f.shine + f.line; }   // as planet.frag does on water further away
    // The last centimetres of water on a beach are not there at all. Far away the ground knows its shores better than its corners do, which lie a hundred metres apart.
    vec4 there = textureLod(uBehind, uv, 0.0); float shown = charted > 2.0 ? 1.0 : smoothstep(0.0, 0.05, below);
    if (metres > 120.0 && first < 6.0 + metres * 0.01) shown *= 1.0 - smoothstep(0.3, 0.7, there.a) * smoothstep(120.0, 400.0, metres); color = mix(there.rgb, color * vThrough + vHaze, shown);
    oColor = vec4(min(color, vec3(400.0)), 1.0);
}
