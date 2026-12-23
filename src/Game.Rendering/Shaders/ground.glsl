// Repeating ground patterns: flat textures laid along the two body axes that lie closest to the ground.
// Unlike a volume, the hardware can filter them along the strip of ground that a pixel near the horizon covers.
layout(binding = 3) uniform sampler2DArray uPatterns;   // slope, height, what the pattern paints
const float STEEP = 1.5, TEXELS = 512.0;                 // as in patterns.comp; checked by a test
const float NEAR = 4096.0, FAR = 4194304.0;              // metres after which a tile's position starts over; every pattern fits a whole number of times
const int SOIL = 0, CRATERS = 1, CRUST = 3;
// Whole numbers, so that a turned pattern still repeats with the metres above.
const mat2 SPINS[4] = mat2[4](mat2(2.0, 1.0, -1.0, 2.0), mat2(3.0, -1.0, 1.0, 3.0), mat2(1.0, -2.0, 2.0, 1.0), mat2(3.0, 2.0, -2.0, 3.0));

struct Grain { vec3 slope; float height, mark; };
// Where this pixel lies: position from the two starting points, how that changes to the next pixel, the ground a
// pixel covers across the strip, and which axes to look along.
struct Lie { vec3 near, far, dx, dy; float fine; ivec2 axes; float second; };

vec2 flatten(vec3 p, int axis) { return axis == 0 ? p.yz : axis == 1 ? p.zx : p.xy; }
vec3 raise(vec2 s, int axis) { return axis == 0 ? vec3(0.0, s) : axis == 1 ? vec3(s.y, 0.0, s.x) : vec3(s, 0.0); }

Lie lieOf(vec3 near, vec3 far, vec3 local, vec3 d, vec3 dx, vec3 dy, float radius, float reads) {
    float a = length(dx), b = length(dy); vec3 m = abs(d); int most = m.x >= m.y && m.x >= m.z ? 0 : m.y >= m.z ? 1 : 2, next = most == 0 ? (m.y >= m.z ? 1 : 2) : most == 1 ? (m.x >= m.z ? 0 : 2) : (m.x >= m.y ? 0 : 1);
    float band = max(60.0, max(a, b) * 24.0) / radius; return Lie(near + local, far + local, dx, dy, max(min(a, b), max(a, b) / reads) + 1e-6, ivec2(most, next), 0.5 * smoothstep(band, 0.0, m[most] - m[next]));
}
Grain sheet(Lie lie, int layer, float period, int spin, int axis) {
    bool close = period < 900.0; float whole = close ? NEAR : FAR; mat2 turn = SPINS[spin & 3]; float size = length(turn[0]), count = max(1.0, round(whole / (period * size))) / whole;
    vec4 s = textureGrad(uPatterns, vec3(turn * flatten(close ? lie.near : lie.far, axis) * count, float(layer)), turn * flatten(lie.dx, axis) * count, turn * flatten(lie.dy, axis) * count);
    return Grain(raise((s.xy * 2.0 - 1.0) * STEEP * turn / size, axis), s.z, s.w);
}
Grain sheets(Lie lie, int layer, float period, int spin) {
    Grain g = sheet(lie, layer, period, spin, lie.axes.x); if (lie.second <= 0.002) return g;
    Grain o = sheet(lie, layer, period, spin, lie.axes.y); return Grain(mix(g.slope, o.slope, lie.second), mix(g.height, o.height, lie.second), mix(g.mark, o.mark, lie.second));
}
// A pattern of the wanted size, and as seen from farther away the same pattern four times larger, up to `echoes` times.
// Only two sizes are read. Each shows its finest marks at about a pixel; whatever is broad belongs to the terrain.
Grain grain(Lie lie, int layer, float period, float echoes, int spin, int turning) {
    float level = clamp(log2(lie.fine * TEXELS / period) * 0.5, 0.0, echoes), whole = min(floor(level), echoes), part = level - whole; Grain g = Grain(vec3(0.0), 0.5, 0.0);
    // Noise may overlap with itself for long; two sizes of cracks on top of each other are a tangle. A short overlap also saves reads.
#ifdef LOW
    float a = 1.0 - smoothstep(0.50, 0.75, part), b = smoothstep(0.40, 0.65, part),
#else
    float a = turning == 1 ? 1.0 - smoothstep(0.35, 1.0, part) : 1.0 - smoothstep(0.55, 0.95, part), b = turning == 1 ? smoothstep(0.0, 0.65, part) : smoothstep(0.45, 0.85, part),
#endif
        first = period * exp2(whole * 2.0); int k = int(whole);
    if (a > 0.0) { Grain s = sheets(lie, layer, first, spin + k * turning); g.slope += a * s.slope; g.height += a * (s.height - 0.5); g.mark += a * s.mark; }
    if (b > 0.0) { Grain s = sheets(lie, layer, first * 4.0, spin + (k + 1) * turning); g.slope += b * s.slope; g.height += b * (s.height - 0.5); g.mark = max(g.mark, b * s.mark); }
    return g;
}
