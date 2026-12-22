#include "body.glsl"
// Air lit by one overwhelming point of light near the ground, such as the first seconds of an impact: single
// scattering, sampled at equal angles as seen from the light so that few steps catch the glare around it.
in vec2 vUv;
out vec4 oColor;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 3) uniform sampler2D uCloudLight;
layout(binding = 4) uniform sampler2D uCloudDistance;
uniform float uVeiled;
uniform vec4 uSpot;    // camera -> light, km; w = its radius
uniform vec3 uPower;   // light on a surface 1 km away, in suns

// Extinction over a path whose ends lie at two heights.
vec3 thickness(float low, float high, float km) {
    float middle = 0.5 * (low + high);
    return (uRayleigh.rgb * exp(-middle * uRayleigh.w) + uMieExtinct.rgb * exp(-middle * uMieScatter.w)) * km;
}

void main() {
    vec3 d = viewRay(vUv), eye = -uCenter.xyz, source = eye + uSpot.xyz; vec2 shell = hitSphere(eye, d, uLight.w);
    if (shell.y <= 0.0 || shell.x > shell.y) discard;
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r, solid = z > 0.0 ? uForward.w / z / dot(d, uForward.xyz) * 0.001 : 1e9;
    float from = max(0.0, shell.x), to = min(shell.y, solid); if (to <= from) discard;
    float closest = dot(uSpot.xyz, d), miss = max(length(uSpot.xyz - d * closest), uSpot.w);
    float a = atan((from - closest) / miss), b = atan((to - closest) / miss);
    float own = max(0.0, length(eye) - uCenter.w), its = max(0.0, length(source) - uCenter.w);
    float jitter = mix(0.5, gradientNoise(gl_FragCoord.xy), 0.3), deck = 1e9, clear = 1.0;
    if (uVeiled > 0.0) {
        float far = textureLod(uCloudDistance, vUv, 0.0).r;
        if (far > 0.0) { deck = far; clear = textureLod(uCloudLight, vUv, 0.0).a; }
    }
    vec3 sum = vec3(0.0); const float G = 0.72;
    for (int i = 0; i < FLASH_STEPS; i++) {
        float t = closest + miss * tan(mix(a, b, (float(i) + jitter) / float(FLASH_STEPS)));
        vec3 p = eye + d * t, away = p - source;
        float high = max(0.0, length(p) - uCenter.w), far = max(length(away), uSpot.w), c = dot(d, -away) / far;
        // The ground hides the light from low air behind the curve of the world.
        float along = clamp(-dot(source, away) / dot(away, away), 0.0, 1.0), seen = smoothstep(-1.6, 0.8, length(source + away * along) - uCenter.w);
        float mie = 0.25 * (1.0 - G * G) / pow(1.0 + G * G - 2.0 * G * c, 1.5) + 0.12, rayleigh = 3.0 / 16.0 * (1.0 + c * c) + 0.12;
        vec3 scattered = uRayleigh.rgb * exp(-high * uRayleigh.w) * rayleigh + uMieScatter.rgb * exp(-high * uMieScatter.w) * mie;
        // Light scattered more than once gets through where a single path would not.
        vec3 through = exp(-0.7 * (thickness(high, its, far) + thickness(high, own, t)));
        sum += scattered * through * mix(0.12, 1.0, seen) * mix(1.0, clear, smoothstep(deck * 0.9, deck * 1.1, t));
    }
    oColor = vec4(min(sum * uPower * (b - a) / (miss * float(FLASH_STEPS)), vec3(300.0)), 1.0);
}
