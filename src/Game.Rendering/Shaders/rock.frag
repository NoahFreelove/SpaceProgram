#include "body.glsl"
#include "events.glsl"
in vec3 vPoint;
in vec3 vNormal;
in vec3 vStone;
in vec3 vAxes;
flat in vec4 vLook;
flat in vec4 vTurn;
flat in vec3 vTint;
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform sampler3D uCraterNoise;
vec3 turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
vec3 lightOn(vec3 at, vec3 n) {
    vec3 light = uLight.rgb * sunlightAt(at, 1.0) * saturate(dot(n, uToSun.xyz)), home = at / max(1e-3, length(at));
    return light + uGround.rgb * uLight.rgb * saturate(dot(home, uToSun.xyz)) * saturate(0.5 - 0.5 * dot(n, home)) * pow(uCenter.w / max(uCenter.w, length(at)), 2.0) * 0.8;
}
void main() {
    vec3 v = normalize(vPoint), n = normalize(vNormal), at = vPoint - uCenter.xyz; float km = length(vPoint), px = fwidth(length(vStone)) * 128.0;
    float near = smoothstep(1.2, 0.2, px);
    vec4 grit = texture(uGroundNoise, vStone * 7.0), pits = texture(uCraterNoise, vStone * 1.9 + 0.31);
    vec3 bump = turn(vTurn, grit.xyz * 0.30 + pits.xyz * 0.55) * near;
    n = normalize(n - (bump - n * dot(bump, n)) * 0.5);
    float albedo = 1.0 + 0.30 * textureLod(uGroundNoise, vStone * 2.3 + 0.7, 1.0).w + 0.18 * grit.w;
    vec3 light = lightOn(at, n);
#ifdef TWIN
    turnTo(1); light += lightOn(at, n); turnTo(0);
#endif
    vec3 color = vTint * albedo * (light + uAmbient.rgb) * vLook.z;
    if (vLook.x > 700.0) {
        // Skin goes dark first; the inside stays bright in the cracks.
        float crack = 1.0 - smoothstep(0.0, 0.10, abs(textureLod(uGroundNoise, vStone * 1.7 + 0.13, 0.0).w + 0.3 * grit.w));
        color += blackbody(vLook.x * (0.62 + 0.42 * crack + 0.12 * grit.w)) * min(vLook.z, 1.0);
    }
    if (hasAir() && length(at) < uLight.w * 1.4) { Haze haze = airTo(v, km, AIR_STEPS, 1.0); color = color * haze.through + haze.light; }
    oColor = vec4(color, 1.0);
}
