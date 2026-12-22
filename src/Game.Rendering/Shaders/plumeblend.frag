#include "common.glsl"
// Lays the reduced exhaust over the picture, choosing for every sample between the light in front of the nearest solid
// around it and the light in front of the farthest.
out vec4 oColor;
layout(binding = 0) uniform sampler2D uFar;
layout(binding = 1) uniform sampler2D uNear;
layout(binding = 2) uniform sampler2D uRange;
layout(binding = 3) uniform sampler2DMS uSolid;
uniform int uSamples;
void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy), base = pixel >> 1; bvec2 between = equal(pixel & 1, ivec2(1)); int count = 0; ivec2 at[4]; vec2 range[4];
    float gap = 0.0;
    for (int i = 0; i < 4; i++) {
        if ((i & 1) != 0 && !between.x || (i & 2) != 0 && !between.y) continue;
        at[count] = base + ivec2(i & 1, i >> 1); range[count] = texelFetch(uRange, at[count], 0).rg; gap = max(gap, 1.0 - range[count].y / range[count].x);
        count++;
    }
    vec4 sum = vec4(0.0);
    if (gap < 0.002) { for (int i = 0; i < min(count, 4); i++) sum += texelFetch(uFar, at[i], 0); }
    else {
        float share[4] = float[4](0.0, 0.0, 0.0, 0.0); int samples = min(uSamples, 8);
        for (int s = 0; s < min(samples, 8); s++) {
            float metres = 1.0 / max(texelFetch(uSolid, pixel, s).r, 1e-20);
            for (int i = 0; i < min(count, 4); i++) { float front = 1.0 / range[i].x, back = 1.0 / range[i].y; share[i] += back > front ? clamp((metres - front) / (back - front), 0.0, 1.0) : 1.0; }
        }
        for (int i = 0; i < min(count, 4); i++) sum += mix(texelFetch(uNear, at[i], 0), texelFetch(uFar, at[i], 0), share[i] / float(samples));
    }
    sum /= float(count); if (max(sum.a, max(sum.r, max(sum.g, sum.b))) < 0.0004) discard; oColor = sum;
}
