#include "common.glsl"
layout(binding = 0) uniform sampler2D uScene;
out vec2 vUv;
flat out vec3 vGlare;      // colour of the visible sun, zero when hidden
flat out vec2 vSunAt;
#ifdef TWIN
flat out vec3 vGlare2;
flat out vec2 vSunAt2;
#endif
uniform float uDisc;
void glare(vec4 sun, out vec3 light, out vec2 at) {
    light = vec3(0.0); at = vec2(-9.0);
    vec4 p = uViewProj * vec4(sun.xyz, 0.0); if (p.w <= 0.0) return;
    at = p.xy / p.w * 0.5 + 0.5; if (any(lessThan(at, vec2(-0.02))) || any(greaterThan(at, vec2(1.02)))) return;
    // Reading the finished picture accounts for craft, planets, clouds and air in one go.
    float radius = max(1.4, sun.w / uQuality.w); vec3 sum = vec3(0.0);
    for (int i = 0; i < 24; i++) { float r = sqrt((float(i) + 0.5) / 24.0) * 0.85, a = float(i) * 2.39996; vec2 uv = at + vec2(cos(a), sin(a)) * r * radius * uViewport.zw; if (all(greaterThan(uv, vec2(0.0))) && all(lessThan(uv, vec2(1.0)))) sum += max(vec3(0.0), textureLod(uScene, uv, 0.0).rgb - uDisc * 0.004); }
    light = sum / 24.0 / uDisc * smoothstep(0.35, 0.05, sun.w);
}
void main() {
    vUv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2); gl_Position = vec4(vUv * 2.0 - 1.0, 0.0, 1.0); glare(uSun, vGlare, vSunAt);
#ifdef TWIN
    glare(uSun2, vGlare2, vSunAt2);
#endif
}
