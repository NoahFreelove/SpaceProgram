#include "common.glsl"
in vec2 vUv;
flat in vec3 vGlare;
flat in vec2 vSunAt;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uScene;
layout(binding = 1) uniform sampler2D uBloom;
layout(binding = 2) uniform sampler2D uExposure;
uniform float uBloomAmount;
uniform float uManualExposure;

// ACES film response, fit by Stephen Hill: strong blacks, clean highlights.
vec3 aces(vec3 v) {
    v = mat3(0.59719, 0.07600, 0.02840, 0.35458, 0.90834, 0.13383, 0.04823, 0.01566, 0.83777) * mix(vec3(luminance(v)), v, 1.05) * 1.45;
    v = (v * (v + 0.0245786) - 0.000090537) / (v * (0.983729 * v + 0.4329510) + 0.238081);
    v = saturate(mat3(1.60475, -0.10208, -0.00327, -0.53108, 1.10813, -0.07276, -0.07367, -0.00605, 1.07602) * v);
    return mix(v * 12.92, 1.055 * pow(v, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, v));
}
float triangular(vec2 p) { float n = gradientNoise(p) * 2.0 - 1.0; return sign(n) * (1.0 - sqrt(1.0 - abs(n))); }

void main() {
    vec3 color = mix(texture(uScene, vUv).rgb, texture(uBloom, vUv).rgb, uBloomAmount); float exposure = texelFetch(uExposure, ivec2(0), 0).r * uManualExposure;
    float strength = max(vGlare.r, max(vGlare.g, vGlare.b));
    if (strength > 1e-4) {
        vec2 o = (vUv - vSunAt) * vec2(uViewport.x * uViewport.w, 1.0); float r = length(o) + 1e-4, a = atan(o.y, o.x);
        float halo = 0.0011 / (r * r + 0.0016) + 0.0045 / (r + 0.05), spikes = pow(abs(cos(a * 3.0 + 0.4)), 90.0) * 0.010 / (r + 0.015) * exp(-r * 5.0), ring = 0.005 * exp(-pow((r - 0.31) / 0.02, 2.0));
        color += vGlare * (halo + spikes + ring * vec3(0.7, 0.9, 1.2)) / max(0.6, exposure);
    }
    // Eyes used to the dark see little colour, and that little is blue.
    color *= exposure; float grey = dot(color, vec3(0.20, 0.55, 0.25)); color = mix(color, grey * vec3(0.72, 0.95, 1.35), 0.55 * smoothstep(3.5, 10.0, exposure) * smoothstep(0.14, 0.02, grey));
    color = aces(color); color += triangular(gl_FragCoord.xy) / 255.0; oColor = vec4(saturate(color), 1.0);
}
