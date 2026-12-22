#include "body.glsl"
layout(location = 0) in vec4 aStar;    // direction, visual flux
layout(location = 1) in vec3 aColor;
out vec3 vColor;
uniform float uGain;
uniform float uPixelScale;             // output pixels per 1080-line reference pixel
void main() {
    vec4 p = uViewProj * vec4(aStar.xyz, 0.0); gl_Position = vec4(p.xy, 0.0, p.w);
    float size = clamp(1.6 + 1.5 * pow(aStar.w, 0.33), 1.6, 4.5) * uPixelScale; gl_PointSize = size * 2.0;
    vColor = aColor * aStar.w * uGain;
    // Stars drown in a bright sky; found by actually looking through the air.
    if (hasAir()) {
        vec3 origin = -uCenter.xyz; vec2 air = hitSphere(origin, aStar.xyz, uLight.w);
        if (air.y > max(0.0, air.x)) { Haze h = integrateAir(origin, aStar.xyz, max(0.0, air.x), air.y, 5, 0.0, 1.0); vColor *= exp(-luminance(h.light) * 260.0); }
    }
    if (luminance(vColor) < 1e-6) gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
}
