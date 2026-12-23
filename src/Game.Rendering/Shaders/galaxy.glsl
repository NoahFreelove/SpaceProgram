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

// Light given off and light taken away for each unit of length. foot = what a pixel covers here.
void galaxyMatter(vec3 p, float foot, out vec3 light, out float dark) {
    float r = length(p.xz), thick = uGalaxyBody.x * (0.75 + 0.9 * r), y = abs(p.y); light = vec3(0.0); dark = 0.0; if (r > GALAXY_EDGE || y > thick * 4.0) return;
    // Each finer sample is turned and bent by the coarser one, so that no pattern is seen to repeat.
    vec4 wide = galaxyNoise(p * vec3(1.7, 5.0, 1.7) + 0.31, max(foot * 1.7, 0.034)); vec3 q = vec3(0.79 * p.x - 0.61 * p.z, p.y * 2.0, 0.61 * p.x + 0.79 * p.z) + (wide.xwy - 0.5) * 0.12;
    vec4 near = galaxyNoise(q * 6.1 + 0.73, foot * 6.1); q = vec3(0.28 * q.x - 0.96 * q.z, q.y, 0.96 * q.x + 0.28 * q.z) + (near.xwy - 0.5) * 0.014; vec4 fine = galaxyNoise(q * 23.0 + 0.17, foot * 23.0);
    // Arms are waves in a disc that turns: a logarithmic spiral, ragged by noise.
    float around = r > 1e-4 ? atan(p.z, p.x) : 0.0, bar = uGalaxyShape.z, start = max(0.05, bar * 0.9), wind = log(max(r, 0.02) / start) * uGalaxyShape.y;
    float phase = uGalaxyShape.x * (around - wind) + 0.55 * sin(5.3 * p.x + 1.9 * sin(3.1 * p.z + 1.0)) + 0.40 * sin(8.7 * p.z + 2.3 * sin(4.7 * p.x + 2.0) + 0.6) + (wide.w - 0.5) * 2.0 + (near.w - 0.5) * 1.6, crest = 0.5 + 0.5 * cos(phase), disc = smoothstep(start * 0.7, start * 1.5, r) * smoothstep(GALAXY_EDGE, 0.62, r);
    float arm = crest * crest * crest, lane = pow(0.5 + 0.5 * cos(phase + 1.25), 7.0), spur = smoothstep(0.62, 0.90, near.y) * crest, clumps = 0.06 + 1.9 * near.x * near.x + 2.6 * fine.x * fine.x * fine.x;
    float old = exp(-r * 3.3) * 1.15 * exp(-y / thick), h = thick * 0.42, thin = exp(-p.y * p.y / (h * h));
    light = uGalaxyOld * old * (0.7 + 0.6 * near.w) * smoothstep(GALAXY_EDGE, 0.55, r) + uGalaxyYoung * disc * thin * exp(-r * 1.3) * (0.10 + 3.6 * arm + 0.8 * spur) * clumps * (0.25 + 1.9 * wide.x);
    // Where stars are being born: blue knots and pink clouds along the arms.
    float birth = smoothstep(0.50, 0.70, fine.y) * smoothstep(0.20, 0.6, near.x) * (arm + 0.25 * spur) * disc * thin; light += mix(uGalaxyYoung * 6.0, vec3(5.0, 0.75, 1.5), smoothstep(0.44, 0.56, near.z)) * birth * exp(-r * 1.0) * 1.8;
    if (bar > 0.0) { vec3 q = vec3(p.x, p.y / max(0.25, uGalaxyBody.z) * 1.6, p.z * 2.7) / bar; light += uGalaxyOld * exp(-dot(q, q) * 1.9) * 1.6; }
    float g = thick * 0.26; dark = uGalaxyBody.y * exp(-p.y * p.y / (g * g)) * smoothstep(0.015, 0.07, r) * smoothstep(GALAXY_EDGE, 0.62, r) * exp(-r * 1.25) * (0.10 + 2.0 * lane + 0.40 * arm) * smoothstep(0.30, 0.72, wide.x * 0.35 + near.x * 0.45 + fine.x * 0.30) * 3.4;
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
        vec4 q0 = galaxyNoise(d * 0.83 + 0.4, foot * 0.83); vec3 bend = (q0.xwy - 0.5) * 0.30; vec4 q1 = galaxyNoise(d * 1.55 + bend + 0.13, foot * 1.55), q2 = galaxyNoise(d * 5.3 + bend * 2.0 + 0.61, foot * 5.3), q3 = galaxyNoise(d * 17.0 + bend * 4.0, foot * 17.0);
        float tufts = q1.x * 0.46 + q1.w * 0.22 + q2.x * 0.22 + q3.x * 0.10, smoke = smoothstep(0.43, 0.68, tufts) * 1.7, haze = 0.45 + 1.4 * q1.w * q2.w + 0.7 * q2.x * q3.x, inside = exp(-first * 60.0);
        // Steps grow with distance, so that near clouds have a shape and far ones cost nothing.
        float near = first + 0.004, ratio = pow((last + 0.004) / near, 1.0 / float(steps)), t = first; if (ball) { float to = galaxyBall((first * stretch - closest) / size, miss / size); sum += middle * max(0.0, to - seen); seen = to; }
        for (int i = 0; i < min(steps, 64); i++) {
            float next = (t + 0.004) * ratio - 0.004, step_ = next - t, at = t + step_ * jitter; vec3 light; float dark; galaxyMatter(eye + d * at, max(foot * at, step_ * 0.18), light, dark); float close = inside * exp(-at * 4.0); dark *= mix(1.0, smoke, close); light *= mix(1.0, haze, close) * mix(1.0, at / (at + 0.035), inside);   // the nearest stars are stars, not haze
            // Measured in thicknesses of the disc, so that a thin one shows as much as a thick one. Dust takes the blue away first.
            float share = step_ / uGalaxyBody.x; vec3 gone = exp(-vec3(0.72, 1.0, 1.32) * dark * share); light *= share * 0.42; if (ball) { float to = galaxyBall((next * stretch - closest) / size, miss / size); light += middle * max(0.0, to - seen); seen = to; }
            sum += light * through * mix(vec3(1.0), gone, 0.5); through *= gone; if (through.r < 0.01) break; t = next;
        }
    }
    if (ball) sum += middle * max(0.0, far - seen) * through;
    return sum;
}
