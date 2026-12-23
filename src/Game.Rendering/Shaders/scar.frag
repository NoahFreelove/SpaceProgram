#include "body.glsl"
#include "events.glsl"
// What a strike leaves on the ground, laid over whatever terrain is there. Scales what was drawn and adds to it.
in vec2 vUv;
out vec4 oColor;   // rgb added; a = what survives of the ground
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec4 uSpot;    // camera -> crater centre, km; w = crater radius
uniform vec4 uZenith;      // w = kelvin of the melt
uniform vec4 uAlong;   // w = seed
uniform vec4 uAge;     // 0..1 how much of the ejecta has come down, how fresh the soot is, front of settling ejecta in crater radii, radius left open for a lake of melt
void main() {
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r; if (z <= 0.0) discard;
    vec3 d = viewRay(vUv); float km = uForward.w / z / dot(d, uForward.xyz) * 0.001; vec3 p = d * km - uSpot.xyz; float up = dot(p, uZenith.xyz);
    vec3 flat_ = p - uZenith.xyz * up; float R = uSpot.w, x = length(flat_) / R;
    if (x > 9.0 || abs(up) > R * 5.0) discard;
    float pixel = km * uQuality.w / R; vec3 q = flat_ / R, dir = flat_ / max(1e-6, length(flat_)); vec3 seed = vec3(uAlong.w);
    vec4 broad = textureLod(uGroundNoise, q * 0.11 + seed, max(0.0, log2(pixel * 14.0)));
#if DETAIL > 0
    vec4 grit = textureLod(uGroundNoise, q * 0.47 + seed, max(0.0, log2(pixel * 60.0)));
#else
    vec4 grit = broad.yzxw * 0.6;
#endif
    // Rays: thin in angle, long in radius, longer the way the rock was going.
    float reach = 1.0 + 0.55 * dot(dir, uAlong.xyz), rays = textureLod(uGroundNoise, dir * 0.55 + seed + x * 0.012, 0.0).w
        + 0.7 * textureLod(uGroundNoise, dir * 1.9 + seed + x * 0.02, 0.5).w, far = x / reach;
    float blanket = smoothstep(2.6, 1.1, far + broad.w * 1.6 + grit.w * 0.5), spokes = smoothstep(0.02, 0.35, rays + 0.25 * grit.w) * smoothstep(8.0,
        1.5, far) * smoothstep(0.8, 1.6, far), cover = saturate(max(blanket, spokes * 0.75)) * smoothstep(uAge.z + 0.4, uAge.z - 0.4, x) * uAge.x * smoothstep(uAge.w * 0.8, uAge.w * 1.1 + 0.001, x + 0.25 * grit.w);
    vec3 ground = uSpot.xyz + p - uCenter.xyz, light = uLight.rgb * sunlightAt(ground, 1.0) * saturate(dot(uZenith.xyz, uToSun.xyz) * 1.2);
    Haze haze = airTo(d, km, AIR_STEPS, uRingColor.w); float clear = luminance(haze.through); vec3 add = vec3(0.0); float keep;
    if (hasAir()) keep = 1.0 - cover * mix(0.55, 0.88, uAge.y) * clear;   // burnt and buried
    // fresh powder from below is brighter than old ground
    else { keep = 1.0 - 0.35 * cover; add += vec3(0.34, 0.33, 0.32) * light * cover * (0.75 + 0.8 * broad.w); }
    if (uZenith.w > 650.0) {
        float bowl = smoothstep(1.0, 0.35, x + broad.w * 0.9), crust = smoothstep(0.02, 0.20, abs(grit.w + 0.5 * broad.w)),
            specks = smoothstep(0.30, 0.42, grit.w + 0.4 * broad.w) * smoothstep(3.2, 0.9, x);
        float hot = max(bowl * mix(1.0, 0.70, crust), specks * 0.78); add += blackbody(uZenith.w * hot) * smoothstep(0.35, 0.6, hot) * haze.through;
    }
    if (keep > 0.998 && max(add.r, add.b) < 1e-4) discard;
    oColor = vec4(add, keep);
}
