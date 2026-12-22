#include "common.glsl"
// A reduced effect onto the full picture, taking only from neighbours that saw the same depth.
in vec2 vUv;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uHalf;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 3) uniform sampler2D uCloudLight;
layout(binding = 4) uniform sampler2D uCloudDistance;
uniform int uScale;      // screen pixels along the side of one of its own
uniform float uFar;      // km to the effect
uniform float uVeiled;
void main() {
    vec2 at = gl_FragCoord.xy / float(uScale) - 0.5; ivec2 base = ivec2(floor(at)), last = textureSize(uHalf, 0) - 1; vec2 f = at - vec2(base);
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r, total = 0.0; vec4 sum = vec4(0.0);
    for (int i = 0; i < 4; i++) {
        ivec2 o = ivec2(i & 1, i >> 1), p = clamp(base + o, ivec2(0), last);
        float zi = texelFetch(uDepth, p * uScale, 0).r, w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y) + 1e-3;
        w /= 1.0 + 60.0 * abs(z - zi) / max(max(z, zi), 1e-12); sum += texelFetch(uHalf, p, 0) * w; total += w;
    }
    vec4 c = sum / total; if (c.a < 0.002) discard;
    if (uVeiled > 0.0) { float far = textureLod(uCloudDistance, vUv, 0.0).r;
        if (far > 0.0) c *= mix(1.0, textureLod(uCloudLight, vUv, 0.0).a, smoothstep(uFar * 1.05, uFar * 0.95, far)); }
    oColor = c;
}
