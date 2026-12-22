#include "body.glsl"
in vec2 vUv;
layout(depth_less) out float gl_FragDepth;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uCloudLight;
layout(binding = 1) uniform sampler2D uCloudDistance;
// Share of this pixel that looks at the cloud layers. One texel of the reduced picture is several pixels wide, and round a
// small planet the light of those at its edge would spill into space as a square halo.
float within(vec3 d) {
    float top = max(uClouds.y, uCenter.w + (uClouds.x - uCenter.w) * 2.1), away = length(uCenter.xyz); if (away < top) return 1.0;   // cirrus is the highest
    float ahead = dot(uCenter.xyz, d), miss = length(cross(uCenter.xyz, d)), pixel = away * uQuality.w; return ahead > 0.0 ? smoothstep(top + pixel, top - pixel, miss) : 0.0;
}
void main() {
    vec3 d = viewRay(vUv); float share = within(d); if (share <= 0.0) discard;
    vec2 uv = vUv + 0.5 / vec2(textureSize(uCloudLight, 0)); vec4 c = texture(uCloudLight, uv); if (c.a > 0.999) discard;
    vec4 z = textureGather(uCloudDistance, uv), have = vec4(greaterThan(z, vec4(0.0))); float n = dot(have, vec4(1.0)); if (n == 0.0) discard;
    oColor = mix(vec4(0.0, 0.0, 0.0, 1.0), c, share);
    // From far away the curve of the planet across one texel is deeper than the clouds are high, and their mean distance would lie underground.
    float km = dot(z, have) / n, away = length(uCenter.xyz), texel = km * uQuality.w * uViewport.x / float(textureSize(uCloudLight, 0).x);
    vec2 shell = hitSphere(-uCenter.xyz, d, uClouds.y); if (away > uClouds.y && texel > 0.1 * (uClouds.x - uCenter.w) && shell.x <= shell.y) km = min(km, shell.x);
    gl_FragDepth = depthOf(d, km * 1000.0);
}
