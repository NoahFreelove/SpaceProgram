#include "common.glsl"
// Nearest and farthest solid among the pixels that will look at one reduced pixel, as reversed depths.
out vec2 oRange;
layout(binding = 0) uniform sampler2D uDepth;
uniform vec2 uGas;   // depths of the nearest and farthest gas; what lies beyond either is all the same to it
void main() {
    vec2 texel = 1.0 / vec2(textureSize(uDepth, 0)), p = vec2(ivec2(gl_FragCoord.xy) * 2);
    vec4 a = textureGather(uDepth, p * texel), b = textureGather(uDepth, (p + vec2(1, 0)) * texel), c = textureGather(uDepth, (p + vec2(0, 1)) * texel), d = textureGather(uDepth, (p + 1.0) * texel);
    vec4 hi = max(max(a, b), max(c, d)), lo = min(min(a, b), min(c, d));
    oRange = clamp(vec2(max(max(hi.x, hi.y), max(hi.z, hi.w)), min(min(lo.x, lo.y), min(lo.z, lo.w))), uGas.y, uGas.x);
}
