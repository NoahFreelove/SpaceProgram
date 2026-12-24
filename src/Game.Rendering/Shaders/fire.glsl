// The fire that runs round a world after another one has come down on it: how far it is from a place, and the light it throws ahead of itself.
// Ground and sea ask the same function. Needs uGroundNoise and uCenter.
uniform mat4 uMeltTurn;    // from the axes of the ground to those the melt is painted in
uniform vec4 uMeltSite;    // where it was struck, in those; w = angle the front has come from there, rad
uniform vec4 uMelt;        // kelvin, angle beyond which the ground stays what it is, seed, clock of the currents

vec4 current(vec3 d, float scale, float footprint) { return textureLod(uGroundNoise, d * scale + uMelt.z, max(0.0, log2(footprint * scale * 0.128 / uCenter.w) + 1.3)); }

struct Front { float angle, behind, reach, young, small; vec3 line, shine; vec4 wide, middle; };   // rad from the site; rad the fire is past this place; 0 where the ground stays what it is; how fierce; light of the wall itself, and on what lies before it
Front frontAt(vec3 d, float footprint) {
    float angle = acos(clamp(dot(d, uMeltSite.xyz), -1.0, 1.0)), behind = uMeltSite.w - angle; if (behind < -0.5) return Front(angle, behind, 0.0, 0.0, 1.0, vec3(0.0), vec3(0.0), vec4(0.0), vec4(0.0));
    // The melt in a basin is a small sea: everything in it is finer than on a whole world of it.
    float small = uMelt.y > 3.0 ? 1.0 : clamp(0.42 / uMelt.y, 1.0, 5.0), blur = footprint * small; vec3 e = d * small;
    vec4 wide = current(e, 0.61, blur), middle = current(e, 2.3, blur); behind += 0.010 * wide.w + 0.006 * middle.w;
    float reach = uMelt.y > 3.0 ? 1.0 : 1.0 - smoothstep(0.80, 1.0, angle / uMelt.y + 0.45 * middle.w + 0.25 * wide.w);
    // The front is a wall of fire, hottest where it has only just begun.
    float young = mix(1.0, 0.45, saturate(angle / PI)), line = exp(-pow((behind - 0.004) / 0.007, 2.0)) * step(uMeltSite.w, 4.0) * reach;
    // It lights the land before it.
    return Front(angle, behind, reach, young, small, vec3(1.0, 0.72, 0.40) * 7.0 * line * young, vec3(1.0, 0.42, 0.13) * 3.6 * young * exp(min(0.0, behind) / 0.07) * step(uMeltSite.w, 3.6) * reach, wide, middle);
}
