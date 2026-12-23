#include "events.glsl"
// Ground that another world has come down on. At first it is a sea of light. Then skins form on it, one here and one there, and grow
// into plates; the light goes into the cracks between them, and in the end into nothing. Compiled into planet.frag for such worlds only.
uniform mat4 uMeltTurn;    // from the axes of the ground to those the melt is painted in
uniform vec4 uMeltSite;    // where it was struck, in those; w = angle the front has come from there, rad
uniform vec4 uMelt;        // kelvin, angle beyond which the ground stays what it is, seed, clock of the currents
uniform float uTouch;      // how fiercely the two still grind on each other
uniform vec4 uMeltOther;   // the other world, km from the middle of this one, world axes; w = its radius, 0 once it is gone
#ifdef LOW
const int PLATE_SIZES = 1;
#else
const int PLATE_SIZES = 2;
#endif

vec4 current(vec3 d, float scale, float footprint) { return textureLod(uGroundNoise, d * scale + uMelt.z, max(0.0, log2(footprint * scale * 0.128 / uCenter.w) + 1.3)); }

// A slow push sideways, without the grit that the noise itself has.
vec3 push(vec3 d, float scale) { return textureLod(uGroundNoise, d * scale + uMelt.z + 0.31, 4.0).xyz; }

// Plates grow around seeds. x = how far it is to the next plate, in cells; y and z tell plates apart.
vec3 plateAt(vec3 p) {
    ivec3 c = ivec3(floor(p)); vec3 f = p - vec3(c), near = vec3(9.0), next = vec3(9.0); float a = 64.0, b = 64.0; ivec3 whose = c;
    for (int i = 0; i < 27; i++) {
        ivec3 o = ivec3(i % 3, i / 3 % 3, i / 9) - 1; vec3 s = vec3(o) + 0.1 + 0.8 * hash3(c + o) - f; float q = dot(s, s);
        if (q < a) { b = a; next = near; a = q; near = s; whose = c + o; } else if (q < b) { b = q; next = s; }
    }
    return vec3((b - a) / (2.0 * length(next - near)), hash3(whose + 57).xy);
}

// Deeper in colour than a single coal: so much of it is seen at once.
vec3 lava(float kelvin) { return blackbody(kelvin) * vec3(0.60, 0.25, 0.070); }

struct Melt { vec3 light, albedo, slope; float share; vec3 shine; };   // shine = light of the fire on ground that has not melted yet
Melt meltAt(vec3 d, vec3 fromCentre, Lie lie, float footprint) {
    Melt m = Melt(vec3(0.0), vec3(0.04), vec3(0.0), 0.0, vec3(0.0)); float kelvin = uMelt.x, angle = acos(clamp(dot(d, uMeltSite.xyz), -1.0, 1.0)), behind = uMeltSite.w - angle;
    if (behind < -0.5) return m;
    // The melt in a basin is a small sea: everything in it is finer than on a whole world of it.
    float small = uMelt.y > 3.0 ? 1.0 : clamp(0.42 / uMelt.y, 1.0, 5.0), blur = footprint * small; vec3 e = d * small;
    vec4 wide = current(e, 0.61, blur), middle = current(e, 2.3, blur); behind += 0.010 * wide.w + 0.006 * middle.w;
    float reach = uMelt.y > 3.0 ? 1.0 : 1.0 - smoothstep(0.80, 1.0, angle / uMelt.y + 0.45 * middle.w + 0.25 * wide.w); m.share = smoothstep(0.0, 0.010, behind) * reach * smoothstep(480.0, 760.0, kelvin);
    // The front is a wall of fire, hottest where it has only just begun.
    float young = mix(1.0, 0.45, saturate(angle / PI)), line = exp(-pow((behind - 0.004) / 0.007, 2.0)) * step(uMeltSite.w, 4.0) * reach; vec3 ahead = vec3(1.0, 0.72, 0.40) * 7.0 * line * young;
    m.shine = vec3(1.0, 0.42, 0.13) * 3.6 * young * exp(min(0.0, behind) / 0.07) * step(uMeltSite.w, 3.6) * (1.0 - m.share) * reach;   // it lights the land before it
    if (uMeltOther.w > 0.0) {
        // Where the two touch, rock turns to gas.
        float gap = abs(length(fromCentre - uMeltOther.xyz) - uMeltOther.w) / min(uMeltOther.w, uCenter.w), ragged = 1.0 + 1.4 * middle.w; ahead += uTouch * (vec3(1.0, 0.84, 0.62) * 30.0 * exp(-pow(gap / (0.045 * ragged), 2.0)) + vec3(1.0, 0.50, 0.17) * 0.6 * exp(-gap / 0.12)); m.shine += uTouch * vec3(1.0, 0.56, 0.24) * 16.0 * exp(-gap / 0.22);
    }
    if (m.share > 0.0) {
        float cool = smoothstep(2290.0, 1450.0, kelvin), drift = uMelt.w; vec3 far = push(e, 0.7), q = e + 0.030 * far + 0.009 * push(e, 2.7) + 0.05 * drift * vec3(far.y, far.z, -far.x);
        float grit = smoothstep(2600.0, 500.0, blur); vec4 s1 = current(q, 1.3, blur), s2 = current(q.zxy, 4.3, blur), s3 = current(q.yzx + 0.0040 * push(q, 6.0), 14.0, blur), s4 = current(q + 0.0014 * push(q.zxy, 19.0), 47.0, blur);
        // Bright where it wells up, darker where it has lain in the open for a while; fine bright threads where two currents part.
        float swirl = 1.3 * wide.w + 1.9 * s1.w + 1.2 * s2.w + 0.60 * s3.w + 0.40 * grit * s4.w, thread = pow(saturate(1.0 - abs(s2.w + 0.45 * s3.w + 0.2 * grit * s4.w) * 5.0), 2.0) + 0.7 * grit * pow(saturate(1.0 - abs(s3.w + 0.6 * s4.w) * 5.0), 2.0);
        // For the first hours everything still runs away from where it was struck, and it is hottest there.
        vec3 outward = normalize(d - uMeltSite.xyz * dot(d, uMeltSite.xyz) + 1e-5); vec4 ray = textureLod(uGroundNoise, outward * 0.83 + uMeltSite.xyz * angle * 0.10 + 0.04 * far + uMelt.z, max(0.0, log2(footprint * 0.11 / (uCenter.w * max(0.08, sin(angle)))) + 1.3)), finer = textureLod(uGroundNoise, outward * 2.9 + uMeltSite.xyz * angle * 0.23 + 0.10 * far + uMelt.z, max(0.0, log2(footprint * 0.37 / (uCenter.w * max(0.08, sin(angle)))) + 1.3));
        float rush = (1.0 - smoothstep(0.15, 0.6, cool)) * (uMelt.y > 3.0 ? 1.0 : 0.3), from = (0.11 * exp(-angle / 0.8) - 0.05) * rush; swirl = swirl * (1.0 - 0.35 * rush) + (1.5 * ray.w + 1.0 * finer.w) * rush; swirl = swirl * 0.9 - 0.25; swirl /= 0.55 + abs(swirl);
        float open = kelvin * (0.80 + from + 0.36 * swirl) + kelvin * 0.12 * thread, hot = max(open, kelvin * mix(1.0, 1.42, cool)), solid = 0.0, crack = 0.0, tone = 0.0;
        Grain rough = grain(lie, CRUST, 22.0, 12.0, 3, 0); float cell = 6.2, edge = 1.0; vec3 warped = q + 0.010 * push(q, 4.0);
        for (int i = 0; i < PLATE_SIZES; i++) {
            vec3 plate = plateAt(warped * cell + uMelt.z); float size = i == 0 ? 1.0 : 0.62, pixel = blur * cell * 0.001 / uCenter.w, width = max(mix(0.20, 0.030, cool) * size, pixel * 0.9);
            float set = smoothstep(plate.y * 0.80, plate.y * 0.80 + 0.12, cool + 0.10 * s2.w - (i == 1 ? 0.05 : 0.0)), here = smoothstep(width * 0.35, width * 1.1, plate.x + 0.03 * s3.w * size);
            if (i == 0) { solid = set * here; crack = 1.0 - here; edge = plate.x; tone = plate.z; } else { solid *= mix(1.0, here, 0.75 * set); crack = max(crack, (1.0 - here) * 0.7); }
            cell *= 4.3; warped += 0.0026 * push(q.yzx, 17.0);
        }
        Grain rubble = Grain(vec3(0.0), 0.5, 0.0);
#ifndef LOW
        if (footprint < 1.5) { rubble = grain(lie, SOIL, 2.4, 8.0, 1, 1); float by = 1.0 - smoothstep(0.4, 1.5, footprint); rubble.slope *= by; rubble.height = mix(0.5, rubble.height, by); }   // what one sees standing on it
#endif
        float close = smoothstep(900.0, 60.0, footprint), seam = pow(rough.mark, mix(2.0, 3.0, cool)) * close * (1.0 + 1.1 * (rubble.height - 0.5)), skin = kelvin * mix(0.76, 0.50, cool) * (1.0 + 0.10 * swirl + 0.07 * (tone - 0.5)) + kelvin * 0.26 * exp(-edge / mix(0.16, 0.05, cool)) * (1.0 - 0.4 * cool);
        skin += kelvin * (seam * mix(0.24, 0.56, cool) * smoothstep(-0.35, 0.3, swirl) - 0.05 * (rubble.height - 0.5)); open += kelvin * 0.10 * (seam - 0.3 * close); float fading = smoothstep(640.0, 800.0, kelvin);
        m.light = mix(lava(mix(open, hot, crack * cool)), lava(skin), solid) * mix(1.0, fading, solid * cool) * mix(fading, 1.0, step(800.0, kelvin)) * mix(1.05, 1.5, smoothstep(2250.0, 1500.0, kelvin));   // the eye gets used to a sea of light
        m.light += vec3(1.0, 0.50, 0.17) * (2.6 * exp(-max(behind, 0.0) / 0.035) + 0.7 * exp(-max(behind, 0.0) / 0.16)) * young * step(uMeltSite.w, 4.0);
        m.albedo = mix(vec3(0.013, 0.0105, 0.0095), vec3(0.027, 0.021, 0.0175), tone) * (0.75 + 0.5 * rough.height + 0.9 * (rubble.height - 0.5) * close) * (1.0 + 0.5 * s3.w); m.slope = (rough.slope + 0.9 * rubble.slope) * solid * close;
        // In a basin the dust of the country settles on it, thick here and thin there.
        if (small > 1.0) m.albedo = mix(m.albedo, uLow * (0.62 + 0.55 * tone + 0.9 * s1.w + 0.7 * s2.w + 0.5 * s3.w), 0.72 * smoothstep(1300.0, 800.0, kelvin) * smoothstep(-0.35, 0.35, s2.w + 0.6 * s1.w + 0.4 * s3.w));
    }
    m.light = m.light * m.share + ahead; return m;
}
