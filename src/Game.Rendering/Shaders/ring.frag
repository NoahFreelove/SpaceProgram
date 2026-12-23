#include "body.glsl"
in vec3 vPoint;
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform float uHalf;   // -1 draws what lies behind the body, +1 what lies in front
vec3 lightOn(vec3 view, vec3 axis, float density) {
    bool sameSide = dot(view, axis) * dot(uToSun.xyz, axis) < 0.0; float cosSun = dot(view, uToSun.xyz);
    // Reflecting face against the light side, translucent glow and forward sparkle when looking through.
    float lit = sameSide ? 0.62 + 0.35 * pow(saturate(-cosSun), 6.0) : 0.30 * exp(-density * 1.4) + 0.05; lit += 0.45 * pow(saturate(cosSun), 14.0);
    return lit * uLight.rgb * aboveHorizon(vPoint, 1.0) * eclipse(vPoint);
}
void main() {
    vec3 view = normalize(uCenter.xyz + vPoint), axis = uBodyToWorld[1].xyz; if (dot(vPoint, normalize(uCenter.xyz)) * -uHalf < 0.0) discard;
    float radius = length(vPoint); ringPixel = fwidth(radius); float density = ringDensity(radius); if (density <= 0.0) discard;
    float grain = ringPixel; if (grain < 40.0) density *= 1.0 + 0.9 * texture(uGroundNoise, vec3(radius / 260.0, 0.3, 0.7)).w * smoothstep(40.0, 4.0, grain);
    float slant = max(0.05, abs(dot(view, axis))), alpha = 1.0 - exp(-density * 2.6 / slant);
    vec3 light = lightOn(view, axis, density);
#ifdef TWIN
    turnTo(1); light += lightOn(view, axis, density); turnTo(0);
#endif
    vec3 tint = uRingColor.rgb * mix(vec3(0.72, 0.66, 0.60), vec3(1.05, 1.02, 0.98), saturate(density * 1.3));
    vec3 color = tint * (light + uAmbient.rgb);
    oColor = vec4(color * alpha, alpha);
}
