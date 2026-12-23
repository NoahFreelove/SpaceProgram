// A galaxy as a cloud of light and dust with a shape. One function for all of it: the sky of a world inside it, the wheel seen from
// outside and the smudge from far away. Lengths are in radii of its disc, with y along the axis it turns about.
layout(binding = 3) uniform sampler3D uClouds;   // x: billows, y and z: cells, w: soft noise
uniform vec3 uGalaxyEye;
uniform vec3 uGalaxyX, uGalaxyY, uGalaxyZ;   // its own axes in the world
uniform vec4 uGalaxyShape;    // arms, windings per e-fold, bar, bulge
uniform vec4 uGalaxyBody;     // thickness, dust, flatness, 1 for an elliptical one
uniform vec3 uGalaxyYoung, uGalaxyOld;
const float GALAXY_EDGE = 1.02;

vec4 galaxyNoise(vec3 p, float foot) { return textureLod(uClouds, p, clamp(log2(max(1e-6, foot * 128.0)), 0.0, 6.0)); }

// The plan of the disc, without anything small in it. x: an arm, y: the dark lane along its inner side, z: how strong the arm is here.
// Arms are waves in a disc that turns, so logarithmic spirals. A slow noise makes them wander, widen, fade away and begin again.
vec3 galaxyPlan(vec2 p, float r) {
    vec4 slow = galaxyNoise(vec3(p.x, 0.37, p.y) * 0.62 + 0.21, 0.02); float start = max(0.05, uGalaxyShape.z * 0.9), around = r > 1e-4 ? atan(p.y, p.x) : 0.0, wind = log(max(r, 0.02) / start) * uGalaxyShape.y;
    float wander = (0.42 * sin(3.3 * p.x + 1.8 * sin(2.4 * p.y + 1.0)) + 0.34 * sin(4.6 * p.y + 1.9 * sin(2.9 * p.x + 2.0) + 0.6) + (slow.w - 0.5) * 0.9) * uGalaxyShape.x * 0.27, phase = uGalaxyShape.x * (around - wind) + wander, other = uGalaxyShape.x * (around - wind * 0.74) + 1.9 - wander * 1.6;
    float strong = 0.22 + 1.35 * smoothstep(0.24, 0.62, slow.y), sharp = mix(1.0, 3.6, smoothstep(0.15, 0.60, slow.x));
    float arm = pow(0.5 + 0.5 * cos(phase), sharp) * strong, branch = pow(0.5 + 0.5 * cos(other), 5.0) * smoothstep(0.20, 0.42, r) * smoothstep(0.40, 0.60, slow.w * 0.5 + slow.y * 0.5) * 1.0;
    return vec3(max(arm, branch) + 0.25 * min(arm, branch), pow(0.5 + 0.5 * cos(phase - 1.05), 6.0) * (0.45 + 0.55 * strong), strong);
}
float galaxyEnds(float r) { float t = smoothstep(GALAXY_EDGE, 0.42, r); return t * t; }

// Light given off and light taken away for each unit of length. foot = what a pixel covers here.
void galaxyMatter(vec3 p, float foot, out vec3 light, out float dark) {
    float r = length(p.xz), thick = uGalaxyBody.x * (0.75 + 0.9 * r), y = abs(p.y); light = vec3(0.0); dark = 0.0; if (r > GALAXY_EDGE || y > thick * 4.0) return;
    // The second sample is turned and bent by the first, so that no pattern is seen to repeat. Noise only makes things brighter or darker: were it to push the arms about, they would grow hair.
    vec4 near = galaxyNoise(p * vec3(4.3, 9.0, 4.3) + 0.73, foot * 4.3); vec3 q = vec3(0.79 * p.x - 0.61 * p.z, p.y * 1.5, 0.61 * p.x + 0.79 * p.z) + (near.xwy - 0.5) * 0.03; vec4 fine = galaxyNoise(q * 17.0 + 0.17, foot * 17.0);
    float start = max(0.05, uGalaxyShape.z * 0.9), ends = galaxyEnds(r), disc = smoothstep(start * 0.7, start * 1.7, r) * ends, h = thick * 0.42, thin = exp(-p.y * p.y / (h * h)); vec3 plan = galaxyPlan(p.xz, r);
    // Old stars everywhere, whiter the farther out; young ones where the arms are.
    vec3 aged = mix(uGalaxyOld, mix(uGalaxyOld, vec3(0.86, 0.93, 1.08), 0.75), smoothstep(0.08, 0.55, r)); float soft = 0.62 + 0.76 * near.w, lumps = (0.50 + 1.10 * near.x) * (0.72 + 0.62 * fine.x);
    light = aged * (1.10 * exp(-r * 3.6) + 0.17 * exp(-r * 1.2)) * exp(-y / thick) * soft * ends + uGalaxyYoung * disc * thin * exp(-r * 0.95) * (0.05 + 2.3 * plan.x) * lumps;
    if (uGalaxyShape.z > 0.0) { vec3 q = vec3(p.x, p.y / max(0.25, uGalaxyBody.z) * 1.6, p.z * 2.7) / uGalaxyShape.z; light += uGalaxyOld * exp(-dot(q, q) * 1.9) * 1.6; }
    float g = thick * 0.26; dark = uGalaxyBody.y * exp(-p.y * p.y / (g * g)) * smoothstep(0.015, 0.07, r) * ends * exp(-r * 1.1) * (0.07 + 2.9 * plan.y * mix(0.45, 1.0, smoothstep(0.32, 0.66, near.w)) + 0.35 * plan.x) * smoothstep(0.24, 0.66, near.x * 0.52 + fine.x * 0.48) * 3.0;
}

// Clusters of young stars and the clouds they were born in: points in the plane of the disc, as small as a pixel and never smaller, and dimmer instead.
vec3 galaxyPoints(vec3 eye, vec3 d, float t, float foot) {
    vec3 at = eye + d * t, sum = vec3(0.0); float r = length(at.xz); if (r > GALAXY_EDGE) return sum; float pixel = foot * t, slope = max(1e-4, abs(d.y)), count = 23.0; vec3 plan = galaxyPlan(at.xz, r); float here = galaxyEnds(r) * smoothstep(0.05, 0.16, r) * exp(-r * 0.8);
    for (int layer = 0; layer < 4; layer++, count *= 2.35) {
        float shown = smoothstep(0.42, 0.16, pixel / slope * count); if (shown <= 0.0) continue; vec2 q = at.xz * count; ivec2 base = ivec2(floor(q));
        for (int i = 0; i < 9; i++) {
            ivec2 cell = base + ivec2(i % 3 - 1, i / 3 - 1); vec3 h = hash3(ivec3(cell, layer * 7 + 3)), k = hash3(ivec3(cell, layer * 7 + 4)); vec2 v = (vec2(cell) + h.xy - q) / count; float along = dot(v, d.xz), miss = max(0.0, dot(v, v) - along * along);
            // Many faint ones and few bright. One in five of the largest is a pink cloud.
            bool pink = layer < 2 && k.x < 0.22; float bright = (pow(h.z, 7.0) * 9.0 + 0.5) * (pink ? 1.0 : 3.0), size = (pink ? 0.06 + 0.04 * k.y : 0.016 + 0.016 * k.y) / count, drawn = max(size, pixel * 0.75), spot = exp(-miss / (drawn * drawn)) * size * size / (drawn * drawn);
            float chance = pink ? smoothstep(0.35, 0.9, plan.x) : 0.10 + 1.1 * plan.x; vec3 color = pink ? vec3(1.6, 0.34, 0.55) * 0.8 : k.z < 0.25 ? uGalaxyOld * 1.2 : mix(uGalaxyYoung, vec3(1.0), 0.35) * 1.5;
            sum += color * spot * bright * chance * shown;
        }
    }
    return sum * here * 1.6;
}

// Light of a round cloud that thins out as (1 + d*d)^-2.5, from -infinity to the place s along a ray that passes it at distance b. All lengths in its radius.
float galaxyBall(float s, float b) { float a = 1.0 + b * b, q = sqrt(a + s * s); return (s * (3.0 * a + 2.0 * s * s) / (q * q * q) + 2.0) / (3.0 * a * a); }

// What a ray meets. foot = radii covered by a pixel at distance 1; jitter 0..1 hides the steps.
vec3 galaxyLight(vec3 direction, float foot, float jitter, int steps) {
    vec3 d = vec3(dot(direction, uGalaxyX), dot(direction, uGalaxyY), dot(direction, uGalaxyZ)), eye = uGalaxyEye, sum = vec3(0.0), through = vec3(1.0); float flat_ = uGalaxyBody.z;
    // The middle, worked out exactly: a dense core in a wide halo, squashed.
    vec3 e = vec3(eye.x, eye.y / flat_, eye.z), w = vec3(d.x, d.y / flat_, d.z); float stretch = length(w); w /= stretch; float closest = -dot(e, w); vec3 pass_ = e + w * closest; float miss = length(pass_);
    if (uGalaxyBody.w > 0.5) {
        float all = 0.0, size = 0.05, share = 9.0;
        for (int i = 0; i < 4; i++) { all += (galaxyBall(1e3, miss / size) - galaxyBall(-closest / size, miss / size)) * share; size *= 2.1; share *= 0.30; }
        float redder = saturate(all * 0.5); return mix(uGalaxyOld * vec3(0.92, 0.98, 1.08), uGalaxyOld, redder) * all * smoothstep(1.25, 0.6, miss) * 0.60;
    }
    float reach = uGalaxyBody.x * 1.65 * 3.0, first = 0.0, last = 0.0;
    // The disc is a slab inside a drum.
    vec2 slab = abs(d.y) > 1e-5 ? vec2(-reach - eye.y, reach - eye.y) / d.y : (abs(eye.y) < reach ? vec2(-1e6, 1e6) : vec2(1.0, -1.0)); if (slab.x > slab.y && abs(d.y) > 1e-5) slab = slab.yx;
    float a = dot(d.xz, d.xz), b = dot(eye.xz, d.xz), c = dot(eye.xz, eye.xz) - GALAXY_EDGE * GALAXY_EDGE; vec2 drum = vec2(1.0, -1.0); float root = b * b - a * c;
    if (a < 1e-7) { if (c < 0.0) drum = vec2(-1e6, 1e6); } else if (root > 0.0) drum = vec2(-b - sqrt(root), -b + sqrt(root)) / a;
    first = max(0.0, max(slab.x, drum.x)); last = min(slab.y, drum.y); bool meets = last > first;
    // The ball of the middle is added piece by piece, in front of the dust, within it and behind it.
    bool ball = uGalaxyShape.w > 0.0; float size = max(1e-3, uGalaxyShape.w * 0.42), far = ball ? galaxyBall(1e3, miss / size) : 0.0, seen = ball ? galaxyBall(-closest / size, miss / size) : 0.0;
    vec3 middle = uGalaxyOld * 1.35;
    if (meets) {
        // Clouds close by are far finer than the disc is thick. From inside they are drawn by where they stand in the sky.
        vec4 q0 = galaxyNoise(d * 0.83 + 0.4, foot * 0.83); vec3 bend = (q0.xwy - 0.5) * 0.16; vec4 q1 = galaxyNoise(d * 1.55 + bend + 0.13, foot * 1.55), q2 = galaxyNoise(d * 5.3 + bend * 2.0 + 0.61, foot * 5.3), q3 = galaxyNoise(d * 17.0 + bend * 4.0, foot * 17.0);
        float tufts = q1.x * 0.46 + q1.w * 0.22 + q2.x * 0.22 + q3.x * 0.10, smoke = 0.03 + 0.95 * smoothstep(0.40, 0.80, tufts), haze = 0.62 + 0.55 * q1.w + 0.25 * q2.w, inside = exp(-first * 60.0);
        // Steps grow with distance, so that near clouds have a shape and far ones cost nothing.
        float plane = abs(d.y) > 1e-4 ? -eye.y / d.y : -1.0; vec3 points = plane > max(first, 0.03) && plane < last ? galaxyPoints(eye, d, plane, foot) * smoothstep(0.03, 0.12, plane) : vec3(0.0);
        float near = first + 0.004, ratio = pow((last + 0.004) / near, 1.0 / float(steps)), t = first; if (ball) { float to = galaxyBall((first * stretch - closest) / size, miss / size); sum += middle * max(0.0, to - seen); seen = to; }
        for (int i = 0; i < min(steps, 64); i++) {
            float next = (t + 0.004) * ratio - 0.004, step_ = next - t, at = t + step_ * jitter; vec3 light; float dark; galaxyMatter(eye + d * at, max(foot * at, step_ * 0.18), light, dark); float close = inside * exp(-at * 4.0); dark *= mix(1.0, smoke, close); light *= mix(1.0, haze, close) * mix(1.0, 2.3 * at / (at + 0.085), inside);   // the nearest stars are stars, not haze; eyes among them are used to less light
            // Measured in thicknesses of the disc, so that a thin one shows as much as a thick one. Dust takes the blue away first.
            float share = step_ / uGalaxyBody.x; vec3 gone = exp(-vec3(0.72, 1.0, 1.32) * dark * share); light *= share * 0.42; if (ball) { float to = galaxyBall((next * stretch - closest) / size, miss / size); light += middle * max(0.0, to - seen); seen = to; }
            sum += (light + (plane >= t && plane < next ? points : vec3(0.0))) * through * mix(vec3(1.0), gone, 0.5); through *= gone; if (through.r < 0.01) break; t = next;
        }
    }
    if (ball) sum += middle * max(0.0, far - seen) * through;
    return sum;
}
