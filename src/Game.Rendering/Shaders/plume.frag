#include "common.glsl"
// Exhaust, re-entry plasma and vapour cones: one marched volume each, clipped by whatever solid stands in it. SCALE 1 draws
// into the picture; SCALE 2 marches every second pixel of every second row and keeps two answers, up to the nearest and up
// to the farthest solid around that pixel, from which plumeblend.frag finds the right one for each pixel in between.
flat in vec3 vOrigin;
flat in mat3 vBasis;
flat in vec4 vCore, vEdge, vShape, vExtra, vHull;
flat in float vThrottle, vLength;
layout(binding = 0) uniform sampler3D uNoise;
#if SCALE == 1
layout(binding = 1) uniform sampler2DMS uSolid;
layout(location = 0) out vec4 oColor;
uniform int uSamples;
#else
layout(binding = 2) uniform sampler2D uRange;
layout(location = 0) out vec4 oFar;
layout(location = 1) out vec4 oNear;
#endif
uniform float uClock;
float seed, ignition, open, lod;

// How wide the gas has spread some way down.
float widthAt(float down) { return 1.0 + mix(0.16, 4.2, open) * (1.0 - exp(-down / mix(3.2, 2.4, open))) + down * mix(0.05, 0.48, open); }

// rgb emission and a extinction, both per nozzle radius travelled.
vec4 exhaust(vec3 p) {
    float z = p.z, r = length(p.xy), reach = vExtra.x * (0.3 + 0.7 * vThrottle), down = max(z, 0.0), bound = widthAt(down) - 0.35 * max(-z, 0.0);
    float splash = vExtra.w > 0.0 ? exp(-max(vExtra.w - z, 0.0) / 1.3) : 0.0; bound *= 1.0 + 2.2 * splash;
    float grow = smoothstep(0.0, 9.0, down), ragged = vExtra.z * mix(0.10, 0.85, grow) * mix(1.0, 0.45, open);
    if (r > bound * (1.05 + 0.62 * ragged)) return vec4(0.0);   // no noise reaches out this far
    vec3 q = vec3(p.xy / bound * 0.23, z * mix(0.045, 0.02, open) - uClock * 1.25) + vec3(seed * 7.0, seed * 3.0, seed);
    float n1 = textureLod(uNoise, q, lod).a, n2 = textureLod(uNoise, q * vec3(3.0, 3.0, 2.0) + 0.21, lod + 1.5).b;
    float rr = r / bound + ((n1 - 0.5) * 1.1 + (n2 - 0.5) * 0.7) * ragged, body = 1.0 - smoothstep(0.45, 1.05, rr); if (body <= 0.0) return vec4(0.0);
    float fade = exp(-down / (reach * mix(0.42, 0.30, open))) * (1.0 - smoothstep(vLength * 0.6, vLength, down));
    float thin = mix(1.0, 1.25 / pow(bound, 1.75), open), core = exp(-rr * rr * mix(4.5, 6.5, open)), hot = core * fade * mix(1.0, 0.8 + 0.6 * n2, grow);
    // Fuel-rich gas leaves the bell dim and lights up as it mixes.
    float mixing = mix(0.45 + 0.55 * smoothstep(0.0, 2.8, down), 1.0, max(open, ignition)), gap = 0.0, diamond = 0.0;

    // Shock cells: a short train of crossing cones with a Mach disk at each waist. Turbulence
    // eats into it from outside, so each cell is fainter and more ragged than the last.
    float cell = 2.6 * (1.0 + 1.6 * open), sharp = (1.0 - open) * (1.0 - open) * vExtra.y * vThrottle, worn = down / cell;
    if (sharp > 0.01 && worn < 7.0) {
        float phase = fract(worn + (n2 - 0.5) * 0.05 * worn), train = exp(-worn * 0.34) * (1.0 - smoothstep(4.5, 7.0, worn)) * smoothstep(0.02, 0.5, down);
        float s = (r + (n1 - 0.5) * 0.12 * worn) / (1.0 + 1.3 * open), cone = abs(phase * 2.0 - 1.0) * 0.74, blur = 0.14 + 0.05 * worn;
        float shell = (s - cone) / blur, near_ = (phase - 0.5) * 2.6;
        float shock = exp(-shell * shell) * 0.42, disk = exp(-near_ * near_ / 0.2116 - s * s * 8.0) * 2.4;
        diamond = (shock + disk) * train * sharp;
        // Between the disks the gas has expanded and cooled, which is what makes the disks stand out.
        gap = clamp(train * sharp * 1.25, 0.0, 1.0) * exp(-s * s * 0.45) * (1.0 - exp(-near_ * near_ / 0.3025));
    }
    vec3 cool = vEdge.rgb, warm = vCore.rgb, glow = mix(mix(cool, warm, clamp(hot * 1.5, 0.0, 1.0)), cool * 1.1, min(gap * 1.1, 0.96));
    // Rarefied gas has little soot left to glow: shift towards a cold blue-white haze.
    glow = mix(glow, vec3(0.30, 0.42, 0.75) * (0.35 + 0.9 * core) + glow * 0.22, open * smoothstep(0.0, 6.0, down) * 0.75);
    float strength = body * fade * mixing * thin * (1.0 - 0.80 * gap) * mix(0.35, 1.0, vThrottle);
    vec3 light = glow * strength * mix(0.55, 1.6, core) + (warm * 0.9 + vec3(0.8, 0.9, 1.3)) * diamond;
    light *= 1.0 + ignition * vec3(0.8, 1.3, 0.5) * exp(-down * 0.35); light += warm * splash * body * 0.40 * sqrt(fade);
    float soot = vEdge.a * body * thin * mix(0.6, 1.0, grow) * fade * mix(0.4, 1.0, vThrottle) * (1.0 - 0.8 * open);
    // Inside the bell only the bright chamber end shows.
    return vec4(light * (z < 0.0 ? 0.9 : 1.0), soot);
}

vec4 plasma(vec3 p) {
    float length_ = vExtra.w, z = p.z + 0.32, r = length(p.xy), back = max(z, 0.0);
    // Bow shock: a paraboloid standing off the nose, bright where the air is stopped dead.
    float shell = sqrt(back * 1.5), ahead = z < 0.0 ? exp(z * 9.0) : 1.0; vec2 round_ = p.xy / max(r, 0.2);
    // Flames are long filaments: stretched along the flow and rushing down it.
    vec3 q = vec3(p.xy * 0.16, p.z * 0.028 - uClock * 1.7) + seed;
    float n = textureLod(uNoise, q, 0.0).a, m = textureLod(uNoise, vec3(round_ * 0.55 + p.xy * 0.10, p.z * 0.022 - uClock * 2.3) + seed, 0.0).b;
    float strand = smoothstep(0.38, 0.72, m * 0.65 + n * 0.45), d = (r - shell) / (0.16 + 0.10 * back) + (n - 0.5) * 1.6 * smoothstep(0.0, 3.0, z);
    float skin = exp(-d * d) * ahead * exp(-back / (0.9 + length_ * 0.10)), cap = exp(-pow(z / 0.30, 2.0)) * exp(-r * r * 1.1);
    // Sheath torn off the shoulders, closing into a ragged wake behind the craft.
    float lane = 1.12 + 0.05 * back - 0.55 * smoothstep(length_, length_ + 7.0, z), f = (r - lane) / (0.34 + 0.05 * back);
    float sheath = exp(-f * f) * smoothstep(0.2, 1.4, z) * exp(-max(z - length_, 0.0) / 4.5) * mix(1.0, 0.35, clamp(back / (length_ + 1.0), 0.0, 1.0)) * strand * strand;
    float wake = smoothstep(length_ * 0.9, length_ + 1.5, z) * exp(-r * r / (0.55 + 0.06 * back)) * exp(-max(z - length_, 0.0) / 4.0) * strand;
    float hot = clamp(cap * 1.2 + skin * exp(-back * 0.8), 0.0, 1.0), level = vThrottle * sqrt(vThrottle);
    vec3 light = mix(vEdge.rgb, vCore.rgb, hot) * (cap * 1.6 + skin * (0.5 + 0.9 * m)) + mix(vEdge.rgb, vCore.rgb, 0.10 * strand) * (sheath * 0.30 + wake * 0.42);
    return vec4(light * level, 0.10 * (cap + skin) * level);
}

vec4 vapour(vec3 p) {
    float z = p.z, r = length(p.xy), n = textureLod(uNoise, vec3(normalize(p.xy + 1e-4) * 0.28, z * 0.06 - uClock * 0.75) + seed, 0.0).r;
    float skirt = 1.04 + 0.78 * max(z + 0.35, 0.0), d = (r - skirt) / (0.17 + 0.20 * max(z + 0.35, 0.0));
    float a = exp(-d * d) * smoothstep(-0.5, -0.1, z) * exp(-max(z, 0.0) * 0.55) * smoothstep(3.4, 0.6, z) * smoothstep(0.05, 0.55, n + 0.25);
    a = (a * 4.2 + exp(-pow((z + 0.28) / 0.16, 2.0)) * smoothstep(3.6, 1.2, r) * step(1.0, r) * 0.9) * vThrottle;
    return vec4(vCore.rgb * a * mix(0.8, 1.1, n), a);
}

// Part of the ray between two heights along the axis.
bool slab(vec3 o, vec3 d, float from, float to, inout float near, inout float far) {
    float s = 1.0 / (abs(d.z) > 1e-6 ? d.z : 1e-6), a = (from - o.z) * s, b = (to - o.z) * s; near = max(near, min(a, b)); far = min(far, max(a, b));
    return far > near;
}
// Part of the ray inside a cylinder or widening cone around the axis.
bool clip(vec3 o, vec3 d, float a, float k, inout float near, inout float far) {
    float w = a + k * o.z, A = dot(d.xy, d.xy) - k * k * d.z * d.z, B = dot(o.xy, d.xy) - k * d.z * w, C = dot(o.xy, o.xy) - w * w, D = B * B - A * C;
    if (abs(A) < 1e-5) return true; if (D <= 0.0) return A < 0.0;
    D = sqrt(D); float first = (-B - D) / A, last = (-B + D) / A;
    // Looking more along the axis than the wall leans, the ray crosses the wall only once on the side that matters.
    if (A > 0.0) { near = max(near, first); far = min(far, last); } else if (d.z > 0.0) near = max(near, first); else far = min(far, last);
    return far > near;
}

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy); vec3 dir = viewRay((vec2(pixel * SCALE) + 0.5) * uViewport.zw), d = transpose(vBasis) * dir, o = vOrigin;
    seed = vShape.w; int mode = int(vShape.z); ignition = fract(vShape.z); open = vCore.a * vCore.a * (3.0 - 2.0 * vCore.a);
    float near = 0.0, far = 1e9; if (!slab(o, d, vHull.z, vShape.x, near, far)) discard; vec2 all = vec2(near, far);
    bool hit = clip(o, d, vHull.x, vHull.y, near, far);
    if (mode == 0 && vExtra.w > 0.0) {
        // Where it meets the ground the gas runs out sideways, wider than the flame that feeds it.
        bool low = slab(o, d, vExtra.w - 4.5, vShape.x, all.x, all.y) && clip(o, d, vShape.y, 0.0, all.x, all.y);
        if (low) { near = hit ? min(near, all.x) : all.x; far = hit ? max(far, all.y) : all.y; hit = true; }
    }
    if (!hit || mode == 1 && !clip(o, d, 3.4, 0.42, near, far)) discard;   // the bow shock hugs the nose
    float metres = uForward.w / max(dot(dir, uForward.xyz), 1e-3) / vHull.w;
#if SCALE == 1
    float solid[8]; int samples = min(uSamples, 8); vec2 range = vec2(0.0, 1.0);
    for (int i = 0; i < min(samples, 8); i++) { solid[i] = texelFetch(uSolid, pixel, i).r; range = vec2(max(range.x, solid[i]), min(range.y, solid[i])); }
#else
    vec2 range = texelFetch(uRange, pixel, 0).rg;
#endif
    float front = metres / max(range.x, 1e-12); far = min(far, metres / max(range.y, 1e-12)); if (far <= near) discard;

    // As many steps as the gas has detail for where the ray passes closest to the axis, no more.
    float closest = clamp(-dot(o.xy, d.xy) / max(dot(d.xy, d.xy), 1e-6), near, far), down = max(o.z + d.z * closest, 0.0), wide = mode == 0 ? widthAt(down) : 0.9 + 0.13 * down;
    lod = max(0.0, log2(closest * uQuality.w * float(SCALE) * 14.7 / wide));
    float wanted = wide * mix(0.15, 0.24, open), sharp = (1.0 - open) * (1.0 - open) * vExtra.y * vThrottle, cells = 1.0 + 1.6 * open;
    // The Mach disks are thinner than the flame is wide, and a ray that runs along it would step over some of them.
    if (mode == 0 && sharp > 0.02 && min(o.z + d.z * near, o.z + d.z * far) < 15.0 * cells) wanted = min(wanted, 0.30 * cells / max(abs(d.z), 0.3));
    int steps = clamp(int(ceil((far - near) / wanted)), 6, PLUME_STEPS); float dt = (far - near) / float(steps);
    // Steps this short need no noise to hide them. Only a ray down the length of the flame runs out of them.
    float jitter = mix(0.5, gradientNoise(vec2(pixel)), clamp(dt / wanted - 1.0, 0.0, SCALE == 1 ? 1.0 : 0.4));
    vec3 sum = vec3(0.0), frontSum = vec3(0.0); float through = 1.0, frontThrough = 1.0; bool passed = false;
    for (int i = 0; i < min(steps, PLUME_STEPS); i++) {
        float t = near + float(i) * dt; vec3 p = o + d * (t + jitter * dt); vec4 s = mode == 0 ? exhaust(p) : mode == 1 ? plasma(p) : vapour(p);
        if (!passed && t + dt > front) { float part = clamp(front - t, 0.0, dt); frontSum = sum + through * s.rgb * part; frontThrough = through * exp(-s.a * part); passed = true; }
        // Emission inside an absorbing step is attenuated by the step itself.
        float keep = exp(-s.a * dt); sum += through * s.rgb * (s.a * dt > 1e-3 ? (1.0 - keep) / s.a : dt); through *= keep; if (through < 0.02) break;
    }
    if (!passed) { frontSum = sum; frontThrough = through; }
    if (max(sum.r, max(sum.g, sum.b)) < 0.0005 && through > 0.999) discard;
    float flicker = 1.0 + 0.36 * (textureLod(uNoise, vec3(uClock * 2.25, seed, 0.5), 0.0).a - 0.5);
    vec4 whole = vec4(sum * flicker, 1.0 - through), part = vec4(frontSum * flicker, 1.0 - frontThrough);
#if SCALE == 1
    // Every sample of the pixel has its own solid behind the gas, so the outline of the craft stays smooth against the flame.
    float share = 0.0; for (int i = 0; i < min(samples, 8); i++) share += front < far ? clamp((metres / max(solid[i], 1e-12) - front) / (far - front), 0.0, 1.0) : 1.0;
    oColor = mix(part, whole, share / float(samples));
#else
    oFar = whole; oNear = part;
#endif
}
