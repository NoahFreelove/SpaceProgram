#include "body.glsl"
#include "events.glsl"
// Tides opening a world from the inside: cracks between plates, glowing at their floors.
in vec2 vUv;
out vec4 oColor;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec4 uAxis;      // the line of the tide in body axes; w = damage 0..1
uniform vec4 uStretch;   // the same in world axes; w = how much longer the body is drawn along it
uniform vec2 uHot;       // kelvin at the floor of a crack, noise seed
vec2 plates(vec3 q, out vec3 cell) {
    ivec3 base = ivec3(floor(CRACK_CELLS == 8 ? q - 0.5 : q)); vec3 f = q - vec3(base); float first = 9.0, second = 9.0; cell = vec3(0.0); vec3 nearest = vec3(0.0);
    for (int k = 0; k < CRACK_CELLS; k++) { ivec3 o = CRACK_CELLS == 8 ? ivec3(k & 1, (k >> 1) & 1, k >> 2) : ivec3(k % 3, (k / 3) % 3, k / 9) - 1; vec3 h = hash3(base + o + 1000), r = vec3(o) + h - f;
        float d = dot(r, r); if (d < first) { second = first; first = d; cell = h; nearest = r; } else if (d < second) second = d; }
    return sqrt(vec2(first, second));
}
void main() {
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy), 0).r; if (z <= 0.0) discard;
    vec3 d = viewRay(vUv); float km = uForward.w / z / dot(d, uForward.xyz) * 0.001; vec3 p = d * km - uCenter.xyz; float along = dot(p, uStretch.xyz);
    p = (p - uStretch.xyz * along) / (1.0 - 0.5 * uStretch.w) + uStretch.xyz * along / (1.0 + uStretch.w); float r = length(p) / uCenter.w;
    if (r < 0.93 || r > 1.07) discard;
    vec3 n = transpose(mat3(uBodyToWorld)) * (p / length(p)); float pixel = km * uQuality.w / uCenter.w;
    vec3 warp = (vec3(textureLod(uGroundNoise, n * 0.33 + uHot.y, 3.0).w, textureLod(uGroundNoise, n.zxy * 0.33 + uHot.y + 0.3, 3.0).w,
        textureLod(uGroundNoise, n.yzx * 0.33 + uHot.y + 0.6, 3.0).w) * 0.16
        + vec3(textureLod(uGroundNoise, n * 1.3 + uHot.y, 2.0).w, textureLod(uGroundNoise, n.zxy * 1.3 + uHot.y, 2.0).w,
            textureLod(uGroundNoise, n.yzx * 1.3 + uHot.y, 2.0).w) * 0.075), cell; float damage = uAxis.w, facing = abs(dot(n, uAxis.xyz));
    // The tide pulls hardest at the two ends of its line; cracks start there and run round.
    float local = saturate(damage * 1.9 - (1.0 - facing) * 0.75 - 0.55 * textureLod(uGroundNoise, n * 0.23 + uHot.y, 3.0).w), glow = 0.0, dark = 0.0; int deep = 0;
    for (int i = 0; i < CRACK_SIZES; i++) {
        float scale = i == 0 ? 1.35 : i == 1 ? 3.1 : 7.5, start = float(i) * 0.30, open = saturate((local - start) / 0.6); if (open <= 0.0) break;
        vec2 f = plates((n + warp) * scale + uHot.y, cell);
        float gap = (f.y - f.x) / scale * 0.5, wide = (0.0022 + 0.017 * open * damage * damage) / (1.0 + 2.2 * float(i)), soft = max(wide * 0.45, pixel);
        float crack = smoothstep(wide + soft, max(0.0, wide * 0.15 - soft), gap) * min(1.0, wide / pixel) * smoothstep(0.0, 0.25, open);
        if (crack * (1.0 - 0.25 * float(i)) > glow) {
            glow = crack * (1.0 - 0.25 * float(i)); deep = i; } dark = max(dark, smoothstep(wide * 5.0, wide, gap) * open * 0.75);
    }
    if (max(glow, dark) < 0.003) discard;
    float flow = 0.82 + 0.5 * textureLod(uGroundNoise, n * 6.0 + uHot.y, 1.0).w;
    oColor = vec4(blackbody(uHot.x * mix(0.60, 0.97, glow) * flow) * smoothstep(0.0, 0.35, glow) * (1.0 - 0.28 * float(deep)), 1.0 - max(dark, glow));
}
