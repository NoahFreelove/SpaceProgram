#include "body.glsl"
#include "lighting.glsl"
#include "relief.glsl"
#include "seablock.glsl"
in vec3 vRelative;
in vec3 vNormal;
in vec3 vLocal;
in vec3 vLocalNormal;
in vec2 vUv;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uAlbedoMap;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform mat4 uModel;
uniform vec4 uBase;
uniform vec4 uSurface;    // finish, metallic, roughness, heat
uniform vec3 uEmissive;
uniform vec4 uMeshSun;    // toward the sun at this mesh; w = fraction not hidden by bodies
#ifdef TWIN
uniform vec4 uMeshSun2;
#endif
uniform int uHasAlbedo;

struct Look { vec3 albedo; float metal; float rough; vec3 slope; float shade; float coat; vec3 emission; };

float line(float x, float width, float pixel) { float d = abs(fract(x) - 0.5); d = 0.5 - d; float w = max(width, pixel); return smoothstep(w, w * 0.3, d) * min(1.0, width / w * 1.6); }

// Flattened coordinates in metres: around and along for bodies of revolution, planar for end caps.
vec2 unwrap(vec3 p, vec3 n, out vec3 tangent, out vec3 bitangent) {
    if (abs(n.y) < 0.75) {
        float r = max(0.05, length(p.xz)), around = max(4.0, floor(2.0 * PI * r / 0.9 + 0.5));
        tangent = normalize(vec3(-p.z, 0.0, p.x) + 1e-5); bitangent = vec3(0, 1, 0);
        return vec2(atan(p.z, p.x) / (2.0 * PI) * around, p.y / 0.9);
    }
    tangent = vec3(1, 0, 0); bitangent = vec3(0, 0, 1); return p.xz / 0.9;
}

Look finish(int kind, float pixel) {
    Look s = Look(uBase.rgb, uSurface.y, uSurface.z, vec3(0.0), 1.0, 0.0, vec3(0.0)); vec3 t, b; vec2 uv = unwrap(vLocal, normalize(vLocalNormal), t, b); float px = pixel / 0.9;
    vec4 coarse = texture(uGroundNoise, vLocal / 5.3 + 0.21), fine = texture(uGroundNoise, vLocal.zxy / 0.83 + 0.4);
    if (kind == 1) {                       // painted panels: seams, rivets, uneven weathering
        vec2 cell = floor(uv); float tone = hash3(ivec3(cell, 3)).x, seam = max(line(uv.x, 0.010, px), line(uv.y, 0.010, px));
        vec2 r = fract(uv * vec2(1.0, 1.0)); vec2 edge = min(r, 1.0 - r); float rivetFade = smoothstep(0.012, 0.004, px);
        float rivet = 0.0; if (rivetFade > 0.0) { vec2 g = fract(uv * 14.0) - 0.5; rivet = smoothstep(0.22, 0.12, length(g)) * step(min(edge.x, edge.y), 0.055) * step(0.02, min(edge.x, edge.y)) * rivetFade; }
        s.albedo *= mix(0.93, 1.03, tone) * (1.0 - 0.10 * saturate(coarse.w + 0.2)) * (1.0 - 0.55 * seam) * (1.0 - 0.12 * rivet); s.rough = saturate(s.rough * mix(0.85, 1.12, tone) + fine.w * 0.05);
        s.slope += fine.xyz * 0.0009; s.shade = 1.0 - 0.45 * seam; s.coat = 0.35;
    } else if (kind == 2) {                // bare metal: brushed streaks and heat stain
        float streak = texture(uGroundNoise, vec3(vLocal.xz * 0.6, vLocal.y * 0.05) + 0.13).w, brush = texture(uGroundNoise, vec3(uv.x * 0.07, vLocal.y * 1.9, 0.5)).w;
        s.metal = max(s.metal, 0.9); s.rough = saturate(s.rough * 0.75 + brush * 0.10 + streak * 0.08); s.albedo *= 1.0 + 0.10 * coarse.w + 0.06 * brush; s.slope += b * brush * 0.05;
        s.albedo *= 1.0 - 0.35 * max(line(uv.x * 0.5, 0.006, px), line(uv.y, 0.006, px));
    } else if (kind == 3) {                // crinkled foil blanket
        vec4 crumple = texture(uGroundNoise, vLocal / 1.35), small = texture(uGroundNoise, vLocal.yzx / 0.42);
        s.metal = 0.95; s.rough = 0.24; s.slope += crumple.xyz * 0.055 + small.xyz * 0.022; s.albedo *= 1.0 + 0.25 * crumple.w; s.shade = saturate(0.8 + crumple.w);
    } else if (kind == 4) { s.metal = 0.0; s.rough = 0.05; s.coat = 1.0; s.albedo *= 0.35; }
    else if (kind == 5) {                  // solar cells
        vec2 c = vUv * vec2(4.0, 4.0); if (fwidth(vUv.x) + fwidth(vUv.y) == 0.0) c = uv * 6.0; vec2 q = vLocal.xy * 7.0; q = abs(vLocalNormal.y) > 0.7 ? vLocal.xz * 7.0 : abs(vLocalNormal.x) > 0.7 ? vLocal.zy * 7.0 : q;
        float wire = max(line(q.x, 0.035, pixel * 7.0), line(q.y, 0.035, pixel * 7.0)), bus = line(q.x * 6.0, 0.06, pixel * 42.0) * 0.4;
        s.albedo = mix(s.albedo * mix(0.8, 1.2, hash3(ivec3(floor(q), 5)).x), vec3(0.55), max(wire, bus) * 0.7); s.metal = 0.3; s.rough = 0.16; s.coat = 0.8;
    } else if (kind == 6) {                // charred ablator tiles
        vec2 q = uv * 5.0; q.x += 0.5 * mod(floor(q.y), 2.0); float seam = max(line(q.x, 0.05, px * 5.0), line(q.y, 0.05, px * 5.0));
        s.albedo *= (0.75 + 0.5 * hash3(ivec3(floor(q), 9)).x) * (1.0 + 0.6 * fine.w) * (1.0 - 0.6 * seam); s.rough = 0.92; s.slope += fine.xyz * 0.006; s.metal = 0.0;
    } else if (kind == 7) {                // cast concrete with joints and stains
        vec2 q = abs(vLocalNormal.y) > 0.6 ? vLocal.xz / 6.0 : vec2(vLocal.x + vLocal.z, vLocal.y) / 6.0; float joint = max(line(q.x, 0.006, pixel / 6.0), line(q.y, 0.006, pixel / 6.0));
        vec4 wide = texture(uGroundNoise, vLocal / 41.0); s.albedo *= (1.0 + 0.35 * wide.w + 0.18 * coarse.w + 0.16 * fine.w) * (1.0 - 0.45 * joint); s.rough = 0.88; s.metal = 0.0; s.slope += fine.xyz * 0.005 + coarse.xyz * 0.002;
    } else if (kind == 8) { s.metal = 0.0; s.rough = 0.8; s.albedo *= 1.0 + 0.3 * fine.w; s.slope += fine.xyz * 0.004; }
    else if (kind == 9) {                  // sewn fabric: seams between the gores, tapes across them, slack ripples
        float w = max(fwidth(vUv.x), 0.012), seam = smoothstep(w * 2.0, w, min(vUv.x, 1.0 - vUv.x)), t = fract(vUv.y) * 9.0, tape = line(t, 0.03, max(fwidth(vUv.y), 1e-4) * 9.0);
        s.albedo *= (1.0 - 0.40 * seam) * (1.0 - 0.22 * tape); s.slope += coarse.xyz * 0.007; s.metal = 0.0; s.rough = 0.85;
    }
    return s;
}

// Incandescence: dull red, orange, then yellow-white.
vec3 glow(float heat) { float h = saturate(heat); return vec3(1.0, 0.0, 0.0) * smoothstep(0.08, 0.5, h) * 0.55 + vec3(2.6, 0.75, 0.10) * smoothstep(0.35, 0.8, h) * h + vec3(5.0, 3.4, 1.8) * smoothstep(0.7, 1.0, h); }

// Light of the current sun on the hull. Thin cloth is lit from both sides, and would only show the grain of the shadow map if it shaded itself.
vec3 arriving(vec3 p, float fraction, float shelter, bool cloth) {
    vec3 sun = uLight.rgb * fraction * sunlightAt(p, 1.0);
    if (luminance(sun) > 0.0) sun *= (cloth ? 1.0 : craftShadow(vRelative, normalize(vNormal))) * cloudShadow(p) * shelter;
    return sun;
}
vec3 thrownBack(vec3 sun, vec3 l, vec3 n, vec3 v, vec3 diffuse, vec3 f0, float rough, bool cloth) {
    float nl = saturate(dot(n, l)); return cloth ? sun * diffuse * (nl * (vUv.y > 1.5 ? 0.35 : 1.0) + 0.45 * sqrt(diffuse) * saturate(dot(-n, l))) : sun * (diffuse * nl + specular(n, v, l, f0, rough));
}

// How wet a hull is here that lies in water: all of it below its waterline, and some way above that.
float wetness(vec3 rel) {
    float wet = 0.0;
    for (int i = 0; i < min(uSeaCount.x, HULLS); i++) {
        vec3 to = rel - uHull[i].xyz; float high = dot(to, uHullUp[i].xyz); vec3 flat_ = to - uHullUp[i].xyz * high; if (high > uHullUp[i].w * 2.0 || length(flat_) > length(uHullAlong[i].xyz) + uHull[i].w + 1.5) continue;
        wet = max(wet, smoothstep(1.35, 0.75, high / max(0.01, uHullUp[i].w) + 0.35 * texture(uGroundNoise, vec3(vLocal.x, vLocal.y * 0.25, vLocal.z) / 1.1).w));
    }
    return wet;
}

void main() {
    vec3 view = normalize(vRelative), v = -view, n = normalize(vNormal); float metres = length(vRelative), pixel = metres * uQuality.w / max(0.2, abs(dot(n, v)));
    Look s = finish(int(uSurface.x), pixel); if (uHasAlbedo == 1) s.albedo *= pow(texture(uAlbedoMap, vUv).rgb, vec3(2.2));
    if (uSeaCount.x > 0 && int(uSurface.x) != 9) { float wet = wetness(vRelative); s.albedo *= 1.0 - 0.38 * wet * (1.0 - s.metal); s.rough = mix(s.rough, 0.14, wet * 0.8); s.coat = max(s.coat, 0.9 * wet); s.slope *= 1.0 - 0.6 * wet; }
    mat3 model = mat3(normalize(uModel[0].xyz), normalize(uModel[1].xyz), normalize(uModel[2].xyz));
    float fade = smoothstep(0.35, 0.05, pixel); vec3 slope = model * s.slope * fade * 0.8; n = normalize(n - (slope - n * dot(n, slope))); if (dot(n, v) < 0.0) n = normalize(n - 1.02 * v * dot(n, v));

    vec3 p = vRelative * 0.001 - uCenter.xyz, f0 = mix(vec3(0.04), s.albedo, s.metal), diffuse = s.albedo * (1.0 - s.metal);
    vec2 shelter = terrainLight(vRelative); bool cloth = int(uSurface.x) == 9; float nv = saturate(dot(n, v)), rough = max(0.045, s.rough);
    vec3 l = uMeshSun.xyz, sun = arriving(p, uMeshSun.w, shelter.x, cloth), color = thrownBack(sun, l, n, v, diffuse, f0, rough, cloth);
#ifdef TWIN
    turnTo(1); vec3 l2 = uMeshSun2.xyz, sun2 = arriving(p, uMeshSun2.w, terrainSun2, cloth); turnTo(0); color += thrownBack(sun2, l2, n, v, diffuse, f0, rough, cloth); shelter.x = max(shelter.x, terrainSun2);
#endif
    vec3 mirror = reflect(view, n), grazing = f0 + (max(vec3(1.0 - rough), f0) - f0) * pow(1.0 - nv, 5.0);
    float around = shelter.y * (hasAir() ? 1.0 : mix(0.3, 1.0, shelter.x)); vec3 ambient = environmentDiffuse(n) * around + uAmbient.rgb; float horizon = saturate(1.0 + dot(mirror, normalize(vNormal))); horizon *= horizon;
    color += diffuse * ambient * s.shade + environmentSpecular(mirror, rough) * around * mix(grazing, grazing * 0.75, rough) * horizon * s.shade;
    if (s.coat > 0.0) { float c = (0.04 + 0.96 * pow(1.0 - nv, 5.0)) * s.coat; color = color * (1.0 - c) + environmentSpecular(mirror, 0.12) * c + sun * specular(n, v, l, vec3(0.04), 0.16) * s.coat;
#ifdef TWIN
        color += sun2 * specular(n, v, l2, vec3(0.04), 0.16) * s.coat;
#endif
    }
    vec3 overhead = normalize(p); color += diffuse * moonOn(overhead, n) + uMoonLight.rgb * smoothstep(0.0, 0.1, dot(overhead, uMoon.xyz)) * specular(n, v, uMoon.xyz, f0, max(rough, 0.2));
    pointLights(vRelative, n, v, diffuse, f0, rough, color);
    color += uEmissive + s.emission + glow(uSurface.w * (1.0 + 0.12 * texture(uGroundNoise, vLocal / 2.1).w));
    if (hasAir() && metres > 150.0) { Haze haze = airTo(view, metres * 0.001, 6, uRingColor.w); color = color * haze.through + haze.light; }
    oColor = vec4(min(color, vec3(400.0)), uBase.a);
}
