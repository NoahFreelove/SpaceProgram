#include "common.glsl"
in vec2 vUv;
layout(depth_less) out float gl_FragDepth;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uCloudLight;
layout(binding = 1) uniform sampler2D uCloudDistance;
void main() {
    vec2 uv = vUv + 0.5 / vec2(textureSize(uCloudLight, 0)); vec4 c = texture(uCloudLight, uv); if (c.a > 0.999) discard;
    vec4 z = textureGather(uCloudDistance, uv), have = vec4(greaterThan(z, vec4(0.0))); float n = dot(have, vec4(1.0)); if (n == 0.0) discard;
    oColor = c; gl_FragDepth = depthOf(viewRay(vUv), dot(z, have) / n * 1000.0);
}
