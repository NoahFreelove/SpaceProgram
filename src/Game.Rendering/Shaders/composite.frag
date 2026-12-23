#include "common.glsl"
in vec2 vUv;
flat in vec3 vGlare;
flat in vec2 vSunAt;
#ifdef TWIN
flat in vec3 vGlare2;
flat in vec2 vSunAt2;
#endif
out vec4 oColor;
layout(binding = 0) uniform sampler2D uScene;
layout(binding = 1) uniform sampler2D uBloom;
layout(binding = 2) uniform sampler2D uExposure;
uniform float uBloomAmount;
uniform float uManualExposure;
uniform float uSharpen;   // set when the picture was drawn smaller than the window

// ACES film response, fit by Stephen Hill: strong blacks, clean highlights.
vec3 aces(vec3 v) {
    v = mat3(0.59719, 0.07600, 0.02840, 0.35458, 0.90834, 0.13383, 0.04823, 0.01566, 0.83777) * mix(vec3(luminance(v)), v, 1.05) * 1.45;
    v = (v * (v + 0.0245786) - 0.000090537) / (v * (0.983729 * v + 0.4329510) + 0.238081);
    v = saturate(mat3(1.60475, -0.10208, -0.00327, -0.53108, 1.10813, -0.07276, -0.07367, -0.00605, 1.07602) * v);
    return mix(v * 12.92, 1.055 * pow(v, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, v));
}
float triangular(vec2 p) { float n = gradientNoise(p) * 2.0 - 1.0; return sign(n) * (1.0 - sqrt(1.0 - abs(n))); }

// Enlarging blurs; this gives edges their contrast back, less where there is plenty, and never beyond what stands next to them.
vec3 sharpened(vec3 c, float exposure) {
    vec2 t = 0.75 / vec2(textureSize(uScene, 0)); vec3 e = c * exposure; e /= 1.0 + luminance(e); vec3 sum = vec3(0.0); float low = luminance(e), high = low;
    for (int i = 0; i < 4; i++) { vec3 n = texture(uScene, vUv + (i < 2 ? vec2(float(i * 2 - 1), 0.0) : vec2(0.0, float(i * 2 - 5))) * t).rgb * exposure; n /= 1.0 + luminance(n); float l = luminance(n); sum += n; low = min(low, l); high = max(high, l); }
    float strength = 0.42 * uSharpen * sqrt(saturate(min(low, 1.0 - high) / max(high, 1e-4))), own = luminance(e), wanted = clamp(own + strength * (4.0 * own - luminance(sum)), low * 0.92, min(0.995, high * 1.05));
    e *= wanted / max(own, 1e-5); return e / max(1e-3, 1.0 - luminance(e)) / exposure;
}

// What the lens makes of a sun in the picture.
vec3 lensLight(vec3 glare, vec2 sunAt, float exposure) {
    if (max(glare.r, max(glare.g, glare.b)) <= 1e-4) return vec3(0.0);
    vec2 o = (vUv - sunAt) * vec2(uViewport.x * uViewport.w, 1.0); float r = length(o) + 1e-4, a = atan(o.y, o.x);
    float halo = 0.0011 / (r * r + 0.0016) + 0.0045 / (r + 0.05), spikes = pow(abs(cos(a * 3.0 + 0.4)), 90.0) * 0.010 / (r + 0.015) * exp(-r * 5.0), ring = 0.005 * exp(-pow((r - 0.31) / 0.02, 2.0));
    return glare * (halo + spikes + ring * vec3(0.7, 0.9, 1.2)) / max(0.6, exposure);
}
void main() {
    float exposure = texelFetch(uExposure, ivec2(0), 0).r * uManualExposure; vec3 color = texture(uScene, vUv).rgb; if (uSharpen > 0.0) color = sharpened(color, max(1e-6, exposure)); color = mix(color, texture(uBloom, vUv).rgb, uBloomAmount);
    color += lensLight(vGlare, vSunAt, exposure);
#ifdef TWIN
    color += lensLight(vGlare2, vSunAt2, exposure);
#endif
    // Eyes used to the dark see little colour, and that little is blue.
    color *= exposure; float grey = dot(color, vec3(0.20, 0.55, 0.25)); color = mix(color, grey * vec3(0.72, 0.95, 1.35), 0.55 * smoothstep(3.5, 10.0, exposure) * smoothstep(0.14, 0.02, grey));
    color = aces(color); color += triangular(gl_FragCoord.xy) / 255.0; oColor = vec4(saturate(color), 1.0);
}
