#include "body.glsl"
#include "events.glsl"
in vec4 vPlace;
in vec4 vLight;
in vec3 vHaze;
in vec3 vThrough;
in vec3 vAt;
in float vKelvin;
out vec4 oColor;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec3 uStuff;
uniform vec4 uOnward;
uniform vec4 uThrown;
void main() {
    if (vLight.w < 0.002) discard;
    // Drawn out along the way it flies: many threads side by side, few changes along each.
    vec2 way = normalize(vPlace.xy); float s = vPlace.z, seed = uOnward.w + vPlace.w * 0.29;
    float broad = textureLod(uGroundNoise, vec3(way * 0.62, s * 0.30 + seed), 0.0).w, threads = textureLod(uGroundNoise, vec3(way * 3.1, s * 0.42 + seed * 1.7), 0.0).w, fine = textureLod(uGroundNoise, vec3(way * 11.0, s * 1.3 + seed), 0.5).w, lumps = textureLod(uGroundNoise, vec3(way * 2.3, s * 3.1 + seed), 0.0).w;
    float thin = smoothstep(0.55, 0.02, vLight.w), cover = smoothstep(-0.42 + 0.50 * thin, 0.40 + 0.34 * thin, broad * 0.7 + threads * 0.75 + fine * 0.35 + lumps * 0.45);
    vec3 face = normalize(cross(dFdx(vAt), dFdy(vAt))); float edge = max(0.16, abs(dot(face, normalize(vAt)))), depth = vLight.w * cover * 1.5 / edge * smoothstep(0.0, vPlace.w < 0.5 ? 0.40 : 0.06, s) * smoothstep(1.0, 0.86, s + 0.10 * threads), alpha = 1.0 - exp(-depth);
    if (alpha < 0.003) discard;
    // Thick parts keep their heat.
    float jet = step(vPlace.w, 0.5) * step(1.2, uThrown.x), kelvin = vKelvin * (1.0 + 0.18 * jet) * (0.80 + 0.26 * saturate(cover * vLight.w * 1.3) + 0.12 * fine); vec3 light = uStuff * vLight.rgb * (0.7 + 0.5 * lumps) * mix(1.0, 0.22, smoothstep(1100.0, 1900.0, kelvin) * smoothstep(0.3, 1.0, uThrown.w)) + embers(kelvin) * (0.35 + 0.75 * cover);   // drops of melt are dark; it is their own light that is seen
    oColor = vec4(min(light * vThrough + vHaze, vec3(300.0)), 1.0) * alpha;
}
