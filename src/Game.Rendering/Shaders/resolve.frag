#include "common.glsl"
in vec2 vUv;
out vec4 oColor;
layout(binding = 0) uniform sampler2DMS uScene;
layout(binding = 1) uniform sampler2D uExposure;
uniform int uSamples;
// Averages in a compressed space so one very bright sample cannot turn an edge back into a staircase.
void main() {
    float exposure = texelFetch(uExposure, ivec2(0), 0).r; ivec2 p = ivec2(gl_FragCoord.xy); vec3 sum = vec3(0.0); float weight = 0.0;
    for (int i = 0; i < min(uSamples, 16); i++) { vec3 c = texelFetch(uScene, p, i).rgb; float w = 1.0 / (1.0 + luminance(c) * exposure); sum += c * w; weight += w; }
    vec3 c = sum / weight; oColor = vec4(any(isnan(c)) || any(isinf(c)) ? vec3(0.0) : c, 1.0);
}
