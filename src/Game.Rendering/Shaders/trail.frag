#include "body.glsl"
#include "events.glsl"
in vec3 vPoint;
in vec3 vSide;
in vec4 vLook;
in vec2 vAlong;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uDepth;
layout(binding = 3) uniform sampler2D uCloudLight;
layout(binding = 4) uniform sampler2D uCloudDistance;
uniform float uVeiled;
uniform vec3 uTint;
uniform float uSunset;
#include "highsun.glsl"
void main() {
    float km = length(vPoint), radius = max(vAlong.y, 1e-5), v = vLook.z; vec3 d = vPoint / km;
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r; if (z > 0.0 && uForward.w / z < dot(vPoint, uForward.xyz) * 1000.0) discard;
    vec3 q = vec3(vAlong.x * 0.21, v * mix(0.10, 0.34, vLook.w), vAlong.x * 0.043 + v * 0.07);
    float lod = max(0.0, log2(km * uQuality.w / radius * 20.0)), broad = textureLod(uCloudNoise, q, lod).r,
        fine = textureLod(uCloudNoise, q * 3.1 + 0.4, lod + 1.0).g;
    // Young smoke is a clean rod; as it ages the wind tears lumps out of it.
    float body = 1.0 - v * v, torn = mix(1.0, smoothstep(0.0, 0.75, body * 0.9 + (broad - 0.66) * 3.4 + (fine - 0.5) * 1.1), vLook.w); if (body <= 0.0) discard;
    float tau = vLook.x * sqrt(body) * smoothstep(0.0, 0.25, body) * torn, alpha = 1.0 - exp(-tau);
    vec3 n = normalize(vSide * v - d * sqrt(body)), at = vPoint - uCenter.xyz;
    float wrap = saturate(0.55 + 0.45 * dot(n, uToSun.xyz)), ahead = 0.8 + 1.2 * pow(saturate(dot(d, uToSun.xyz)), 6.0);
    vec3 light = uTint * uLight.rgb * (highSun(at, uSunset) * wrap * ahead + skyIrradiance(dot(normalize(at), uToSun.xyz)) + uAmbient.rgb) * mix(1.0,
        0.30 + broad * 0.95, vLook.w) * alpha;
    if (vLook.y > 650.0) light += blackbody(vLook.y * (0.62 + 0.38 * body) * (0.93 + 0.14 * broad)) * body;
    Haze haze = airTo(d, km, AIR_STEPS, 1.0); vec4 c = vec4(light * haze.through + haze.light * alpha, alpha);
    if (uVeiled > 0.0) { float far = textureLod(uCloudDistance, gl_FragCoord.xy * uViewport.zw, 0.0).r;
        if (far > 0.0) c *= mix(1.0, textureLod(uCloudLight, gl_FragCoord.xy * uViewport.zw, 0.0).a, smoothstep(km * 1.05, km * 0.95, far)); }
    oColor = min(c, vec4(vec3(120.0), 1.0));
}
