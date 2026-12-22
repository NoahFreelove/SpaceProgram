#include "common.glsl"
in vec2 vOffset;
flat in vec3 vRight, vUp;
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec4 uStar;
uniform vec3 uTint;
uniform float uDisc;       // radiance of the disc centre
uniform float uStarDepth;
uniform float uExtent;
uniform float uSpin;
void main() {
    float theta = atan(length(vOffset) / uExtent * tan(min(1.4, uStar.w * uExtent))), r = sin(theta) / sin(uStar.w), pixel = max(fwidth(r), 1e-5);
    if (length(vOffset) > uExtent) discard;
    float cover = smoothstep(1.0 + pixel, 1.0 - pixel, r); vec3 color = vec3(0.0);
    if (cover > 0.0) {
        float mu = sqrt(max(0.0, 1.0 - r * r)); vec3 limb = 1.0 - vec3(0.50, 0.70, 0.88) * (1.0 - pow(mu, 0.62)); float boil = 1.0;
        if (pixel < 0.02) {
            vec2 o = vOffset / max(1e-5, length(vOffset)) * r; vec3 s = vRight * o.x + vUp * o.y - uStar.xyz * mu; float c = cos(uSpin), k = sin(uSpin); s = vec3(s.x * c - s.z * k, s.y, s.x * k + s.z * c);
            float near = smoothstep(0.02, 0.004, pixel), grain = texture(uGroundNoise, s * 3.1).w * 0.5 + texture(uGroundNoise, s * 11.0 + uSpin).w * 0.4, spot = smoothstep(0.60, 0.72, textureLod(uGroundNoise, s * 0.55 + 0.2, 2.0).w * 1.4 + 0.22 * texture(uGroundNoise, s * 3.0).w) * smoothstep(0.65, 0.35, abs(s.y));
            boil = mix(1.0, (1.0 + grain * 1.5) * (1.0 - 0.8 * spot), near);
        }
        color = uTint * limb * boil * uDisc;
    }
    // Corona: only seen when the disc itself is hidden or the camera is close.
    float angle = atan(vOffset.y, vOffset.x), rays = texture(uGroundNoise, vec3(cos(angle), sin(angle), 0.2) * 0.42).w * 0.9 + texture(uGroundNoise, vec3(cos(angle), sin(angle), 0.6) * 1.3).w * 0.45;
    float fall = pow(max(1.0, r), -3.2 - 1.6 * rays) * smoothstep(uExtent, uExtent * 0.4, r); color += (1.0 - cover) * fall * vec3(1.0, 0.94, 0.88) * 0.55;
    oColor = vec4(color, cover); gl_FragDepth = cover > 0.5 ? uStarDepth : 0.0;
}
