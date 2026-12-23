#include "body.glsl"
#include "lighting.glsl"
in vec3 vRelative;
in vec3 vDirection;
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec3 uLow, uMid, uHigh, uPole;
uniform vec4 uTerrain;    // unused, polar latitude rad, storms, bands
uniform vec3 uSeedOffset;

// The step of the noise that suits a pixel: the winds stretch it so far that its finest part would only flicker. `wide` is how far a pixel reaches there.
vec4 noise(vec3 p, float wide) { return textureLod(uGroundNoise, p + uSeedOffset, log2(max(1.0, wide * 128.0))); }
vec3 swirl(vec3 d, float scale, float wide) { vec3 g = noise(d * scale, wide * scale).xyz; return cross(d, g); }
float reach(vec3 v) { return 0.75 * max(length(dFdx(v)), length(dFdy(v))); }

// Light diffuses inside deep cloud: soft terminator, darker limb.
vec3 lightOn(vec3 at, vec3 n, float nv) {
    float nl = dot(n, uToSun.xyz), lit = saturate((nl + 0.06) / 1.06); lit = pow(lit, 0.85) * mix(0.62, 1.0, pow(nv, 0.45));
    return sunlightAt(at, 6.0) * uLight.rgb * ringShadow(at) * lit + skyIrradiance(nl) * uLight.rgb;
}

void main() {
    vec3 d = normalize(vDirection), view = normalize(vRelative); float storms = uTerrain.z, contrast = uTerrain.w;
    // Zonal jets: each latitude slides at its own rate, then eddies fold the edges between them.
    float jets = sin(d.y * 21.0) * 0.6 + sin(d.y * 47.0 + 1.3) * 0.25, spin = jets * 0.55, c = cos(spin), s = sin(spin);
    vec3 q = vec3(d.x * c - d.z * s, d.y, d.x * s + d.z * c), flat3 = q * vec3(0.55, 3.1, 0.55); float wide = reach(q);
    vec3 w = d + storms * (0.0085 * swirl(q * vec3(1.0, 1.8, 1.0), 0.7, wide) + 0.0034 * swirl(q * vec3(1.0, 1.6, 1.0), 2.1, wide) + 0.0011 * swirl(q, 6.3, wide));
    // One great oval and a string of lesser ones.
    float oval = 0.0; 
    for (int i = 0; i < 5; i++) {
        vec3 h = hash3(ivec3(i, 11, int(uSeedOffset.x * 97.0))); float lat = (i == 0 ? -0.38 : mix(-0.9, 0.9, h.y)), lon = h.x * 2.0 * PI, size = i == 0 ? 0.17 : mix(0.03, 0.07, h.z);
        vec3 eye = vec3(cos(lat) * cos(lon), sin(lat), cos(lat) * sin(lon)), off = d - eye; off.y *= 1.9; float r = length(off) / size; if (r > 2.2) continue;
        float turn = 5.0 * exp(-r * r * 1.4), cs = cos(turn), sn = sin(turn); vec3 east = normalize(cross(vec3(0, 1, 0), eye)), north = cross(eye, east); float x = dot(off, east), y = dot(off, north);
        w += storms * ((east * (x * cs - y * sn - x) + north * (x * sn + y * cs - y)) * smoothstep(2.2, 0.6, r)); oval = max(oval, smoothstep(1.15, 0.7, r) * (i == 0 ? 1.0 : 0.6));
    }
    wide = reach(w); float y = w.y, across = reach(vec3(w.y)) * 0.58, belts = sin(y * 15.0 + 0.7) * 0.62 + sin(y * 37.0) * 0.30 + sin(y * 83.0 + 2.0) * 0.13 * smoothstep(3.0, 1.0, across * 83.0) + noise(vec3(0.31, y * 1.3, 0.17), 1.3 * across).w * 0.8;
    float streaks = noise(w * vec3(0.35, 3.1, 0.35), max(wide * 0.35, across * 3.1)).w * 0.42 + noise(w * vec3(1.1, 9.0, 1.1), max(wide * 1.1, across * 9.0)).w * 0.24 + noise(w * 7.0, wide * 7.0).w * 0.14;
    float tone = saturate(0.5 + (belts * 0.50 + streaks * 0.50) * contrast);
    vec3 albedo = mix(uLow, uMid, smoothstep(0.08, 0.52, tone)); albedo = mix(albedo, uHigh, smoothstep(0.48, 0.92, tone));
    albedo = mix(albedo, uLow * vec3(1.25, 0.72, 0.55), oval * 0.75 * storms); albedo *= 1.0 + streaks * 0.22 * contrast;
    albedo = mix(albedo, uPole, smoothstep(uTerrain.y - 0.25, uTerrain.y + 0.12, asin(clamp(abs(d.y), 0.0, 1.0)) + streaks * 0.06));

    mat3 toWorld = mat3(uBodyToWorld); vec3 at = toWorld * d * uCenter.w, n = toWorld * d; float nv = saturate(-dot(n, view));
    ringPixel = reach(at) * 1.33; vec3 light = lightOn(at, n, nv);
#ifdef TWIN
    turnTo(1); light += lightOn(at, n, nv); turnTo(0);
#endif
    vec3 color = albedo * (light + uAmbient.rgb);
    if (hasAir()) { Haze haze = airTo(view, length(vRelative) * 0.001, int(uQuality.y), 1.0); color = color * haze.through + haze.light; }
    oColor = vec4(min(color, vec3(400.0)), 1.0);
}
