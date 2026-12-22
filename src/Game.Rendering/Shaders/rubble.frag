#include "body.glsl"
// A ring of debris with real thickness, so that it is a band and not a hairline to somebody standing in its plane.
in vec2 vUv;
out vec4 oColor;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform int uScale;     // screen pixels along the side of one of these
uniform float uHalf;    // -1 the part beyond the body's centre, +1 the part before it
uniform vec3 uTint;
const float HIGH = DETAIL == 0 ? 1.3 : DETAIL == 1 ? 2.4 : 3.0;   // spreads above the plane in which there is anything to add up
void main() {
    vec3 d = viewRay(vUv), o = -uCenter.xyz, n = uBeltAxis.xyz; float dz = dot(d, n), oz = dot(o, n), thick = uBeltSide.w, middle = -dot(o, d);
    vec3 df = d - n * dz, of = o - n * oz; float a = dot(df, df), b = dot(df, of); if (a < 1e-9) discard;
    float outer = b * b - a * (dot(of, of) - uBelt.y * uBelt.y); if (outer <= 0.0) discard; outer = sqrt(outer);
    float inner = b * b - a * (dot(of, of) - uBelt.x * uBelt.x), from = max(0.0, (-b - outer) / a), to = (-b + outer) / a;
    // The hole in the middle splits the ring; each half of the drawing takes the side that belongs to it.
    float turn = -b / a;
    if (uHalf < 0.0) from = max(from, inner > 0.0 ? (-b + sqrt(inner)) / a : turn); else to = min(to, inner > 0.0 ? (-b - sqrt(inner)) / a : turn);
    if (uHalf < 0.0) from = max(from, min(middle, turn)); else to = min(to, max(middle, turn));
    if (abs(dz) > 1e-7) { float p = (-HIGH * thick - oz) / dz, q = (HIGH * thick - oz) / dz; from = max(from, min(p, q)); to = min(to, max(p, q));
        } else if (abs(oz) > HIGH * thick) discard;
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy) * uScale, 0).r; if (z > 0.0) to = min(to, uForward.w / z / dot(d, uForward.xyz) * 0.001);
    if (to <= from) discard;

    // Evenly spaced samples add up a bell curve almost exactly; noise only has to break up what bands are left, and shows more in large pixels.
    float noisy = DETAIL == 0 ? 0.0 : 0.3 * smoothstep(5.0, 3.0, abs(oz) / thick) / float(uScale);
    float dt = (to - from) / float(RING_STEPS), jitter = mix(0.5, gradientNoise(gl_FragCoord.xy), noisy), depth = 0.0; vec3 light = vec3(0.0);
    float cosSun = dot(d, uToSun.xyz), tilt = dot(uToSun.xyz, n); bool sameSide = dz * tilt < 0.0;
    float back = 0.46 + 0.40 * pow(saturate(-cosSun), 6.0), ahead = 0.55 * pow(saturate(cosSun), 10.0);
    for (int i = 0; i < RING_STEPS; i++) {
        float t = from + (float(i) + jitter) * dt; vec3 p = o + d * t;
        // Seen from its own plane, one step crosses many strands: every picture is read as coarsely as the steps are long.
        vec3 across = normalize(p - n * dot(p, n)); float stride = dt * abs(dot(d, across)) / (uBelt.y - uBelt.x), grown = log2(max(stride * 128.0, 1e-6));
        float h = oz + dz * t, local = beltDensity(p, max(max(0.0, grown + 1.0), log2(t * uQuality.w * max(1.0, 0.2 / max(abs(dz), 0.05)) * 256.0
            / (uBelt.y - uBelt.x))));
        if (local <= 0.0) continue;
        // Fresh rubble travels in knots and threads drawn out along the orbit; an old ring keeps a trace of them.
        float where = (length(p) - uBelt.x) / (uBelt.y - uBelt.x), fresh = 1.0 - uBeltAxis.w;
        float knots = textureLod(uGroundNoise, across * mix(0.22, 0.10, uBeltAxis.w) + n * where * 2.6, max(1.0, grown + 1.4)).w,
            threads = textureLod(uGroundNoise, across * 0.31 + n * where * 11.0, max(1.5, grown + 3.5)).w;
        local *= max(0.0, 1.0 + mix(0.30, 1.5, fresh) * knots + mix(0.35, 1.3, fresh) * threads);
#if DETAIL > 0
        // Each range of radii keeps to a sheet of its own, slightly off the common plane; from inside the plane they part into streaks.
        vec4 sheet = textureLod(uGroundNoise, vec3(where * 3.1, across.x * 0.06 + 0.2, across.z * 0.06 + 0.6), max(0.0, grown + 1.6));
        float thin = thick * mix(0.24, 0.60, saturate(0.5 + sheet.w * 1.6));
        h = (h - thick * 3.4 * textureLod(uGroundNoise, vec3(where * 1.7, 0.31 + across.x * 0.05, across.z * 0.05), max(0.0, grown + 0.8)).w) / thin;
#else
        float thin = thick * 0.42; h /= thin;
#endif
#if DETAIL > 1
        float grain = uQuality.w * t;
        if (grain < 30.0) local *= 1.0 + 1.1 * textureLod(uGroundNoise, p / 170.0, max(0.0, log2(grain))).w * smoothstep(30.0, 3.0, grain);
#endif
        float tau = max(0.0, local) * exp(-0.5 * h * h) / (thin * 2.50663) * dt; if (tau < 1e-5) continue;
        // The face towards the sun reflects; the far face glows faintly where the ring is thin enough.
        float lit = mix(sameSide ? back : 0.34 * exp(-local * 1.2) + 0.06, back * 0.8, saturate(1.0 - abs(dz) * 12.0)) + ahead;
        light += exp(-depth) * (1.0 - exp(-tau)) * (lit * uLight.rgb * aboveHorizon(p, 1.0) * eclipse(p) + uAmbient.rgb) * mix(vec3(0.82, 0.76, 0.70),
            vec3(1.04, 1.01, 0.98), saturate(local * 1.2));
        depth += tau;
    }
    float alpha = 1.0 - exp(-depth); if (alpha < 0.0015) discard;
    // Under a night sky the exposure is set for the dark ground; as bright as in space the ring would burn out. The air also turns its foot
    // orange, where it would pass for a fire on the horizon: eyes see little of that colour at night, and nothing in the murk at the very bottom.
    float r = length(o), day = smoothstep(-0.20, 0.12, dot(o, uToSun.xyz) / r); if (hasAir() && r < uLight.w) {
        float high = dot(o, d) / r, clear = mix(smoothstep(0.02, 0.18, high), 1.0, day);
        light *= mix(0.32, 1.0, day) * clear * mix(mix(vec3(0.72, 1.0, 1.65), vec3(1.0), smoothstep(0.0, 0.45, high)), vec3(1.0), day); alpha *= clear; }
    oColor = vec4(uTint * light, alpha);
}
