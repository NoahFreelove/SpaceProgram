#include "body.glsl"
// The air shell seen against space, or the sky from inside it. Drawn at the depth where the ray
// leaves the air, so terrain and craft inside keep their own haze and distant bodies are covered.
layout(depth_less) out float gl_FragDepth;
in vec2 vUv;
layout(location = 0, index = 0) out vec4 oLight;
layout(location = 0, index = 1) out vec4 oThrough;
uniform float uSolid;   // radius in km that terrain is certain to cover
void main() {
    vec3 d = viewRay(vUv), origin = -uCenter.xyz; vec2 air = hitSphere(origin, d, uLight.w), core = hitSphere(origin, d, uSolid);
    if (air.y <= max(0.0, air.x) || (core.y >= core.x && core.x > 0.0)) discard;
    Haze h = integrateAir(origin, d, max(0.0, air.x), air.y, int(uQuality.x), 0.0, 1.0);
    oLight = vec4(h.light, 0.0); oThrough = vec4(h.through, 1.0); gl_FragDepth = depthOf(d, air.y * 1000.0);
}
