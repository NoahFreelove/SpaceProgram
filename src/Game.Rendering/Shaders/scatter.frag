#include "body.glsl"
#include "lighting.glsl"
in vec3 vRelative;
in vec3 vNormal;
in vec3 vObject;
in vec3 vSun;
in vec3 vSky;
in vec3 vHaze;
in vec3 vThrough;
flat in vec4 vThing;
in vec2 vShade;
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec3 uMid, uHigh, uCliff, uForest, uGrass, uSteppe;
uniform int uLiving;
uniform vec4 uStone;      // colour of stones, 1 when it is given
uniform float uDust, uFacets;
void main() {
    vec3 n = normalize(vNormal), v = -normalize(vRelative), l = uToSun.xyz; float metres = length(vRelative), pixel = metres * uQuality.w, alpha = 1.0; int material = int(vThing.w + 0.5); if (!gl_FrontFacing) n = material == 0 ? n : -n;
    vec4 grain = textureLod(uGroundNoise, vObject / 4.1, max(0.0, log2(pixel * 128.0 / 4.1))); vec3 albedo, sun = vSun, ground = vec3(0.0); float lit, through = 0.0;
    if (metres < 1500.0) sun *= craftShadow(vRelative, vec3(0.0));
    if (material == 2) {
        // Leaves: sprays that fray into single leaves towards their edge.
        vec4 spray = textureLod(uGroundNoise, vObject / 1.15 + 0.3, max(0.0, log2(pixel * 128.0 / 1.15))); float hole = 1.0 - vShade.y + spray.w * 1.5 + grain.w * 0.5, soft = max(0.08, pixel * 2.0); alpha = metres > 900.0 ? 1.0 : saturate((hole - 0.12) / soft + 0.5); if (alpha < 0.05) discard;
        grain = vec4(grain.xyz + spray.xyz * 0.8, grain.w * 0.6 + spray.w * 0.7);
        n = normalize(n - grain.xyz * 0.13); float needle = vThing.x == 1.0 ? 1.0 : 0.0; albedo = mix(uForest * mix(2.6, 1.8, needle), uGrass * vec3(0.72, 0.80, 0.70), 0.55 * vThing.y * (1.0 - needle)); albedo = mix(albedo, uSteppe * 0.55, 0.45 * smoothstep(0.5, 0.25, vThing.z));
        albedo *= vShade.x * (0.85 + 0.9 * grain.w); lit = saturate(dot(n, l) * 0.62 + 0.38); lit *= lit * 1.35; through = pow(saturate(dot(-v, l) * 0.5 + 0.5), 4.0) * 0.55;
    } else if (material == 3) {
        albedo = mix(uSteppe * 0.9, uGrass * mix(vec3(0.9, 1.0, 0.8), vec3(1.7, 1.45, 1.2), vThing.y), smoothstep(0.24, 0.46, vThing.z)) * (0.55 + 0.75 * vShade.x) * 1.15; lit = saturate(dot(n, l) * 0.55 + 0.45); through = pow(saturate(dot(-v, l) * 0.5 + 0.5), 4.0) * 0.6 * vShade.x;
    } else if (material == 1) { albedo = (vThing.x == 2.0 ? vec3(0.21, 0.17, 0.12) : vec3(0.085, 0.064, 0.045)) * (0.8 + grain.w); lit = saturate(dot(n, l)); }
    else {
        // Broken rock is flat between its edges, whatever the mesh interpolates.
        vec3 across = cross(dFdx(vRelative), dFdy(vRelative)); if (dot(across, across) > 0.0) { vec3 flat_ = normalize(across); n = normalize(mix(n, dot(flat_, v) < 0.0 ? -flat_ : flat_, uFacets)); }
        vec4 fine = textureLod(uGroundNoise, vObject / 1.3, max(0.0, log2(pixel * 128.0 / 1.3))); vec3 up = normalize(vRelative * 0.001 - uCenter.xyz), dust = mix(uMid, uHigh, 0.35); n = normalize(n - (grain.xyz * 0.7 + fine.xyz) * 0.026);
        albedo = uStone.w > 0.0 ? uStone.rgb * (0.75 + 0.5 * vThing.y) : mix(uCliff, mix(uMid, uHigh, vThing.y), uLiving == 1 ? 0.0 : 0.75) * (uLiving == 1 ? 1.5 : 1.0) * (0.85 + 0.35 * vThing.y); albedo *= 1.0 + 0.30 * grain.w + 0.20 * fine.w;
        albedo = mix(albedo, dust, (uLiving == 1 ? 0.0 : uDust) * smoothstep(0.45, 0.95, dot(n, up) + 0.25 * grain.w)); lit = saturate(dot(n, l)); ground = sun * saturate(dot(up, l)) * dust * (0.5 - 0.5 * dot(n, up)) * 1.3;
    }
    // The sunlit ground around a stone lights its lower half.
    vec3 color = albedo * (sun * (lit + through) + ground + vSky * (0.45 + 0.55 * vShade.x) * (0.75 + 0.25 * dot(n, normalize(-uCenter.xyz))));
    pointLights(vRelative, n, v, albedo, vec3(0.03), 0.8, color);
    oColor = vec4(min(color * vThrough + vHaze, vec3(400.0)), alpha);
}
