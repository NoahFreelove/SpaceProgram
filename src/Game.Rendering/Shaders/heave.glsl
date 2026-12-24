// Ground that another world has come down on does not lie still, and what lies on it moves along: the ground and its sea ask the same function.
uniform mat4 uMeltTurn;    // from the axes of this ground to those of the melt
uniform vec4 uMeltSite;    // where another world struck; w = angle the front has come
uniform vec4 uMeltNear;    // cosine, sine and angle from there to the point below the camera; how far the front is past that
uniform vec4 uHeave;       // m the front lifts the ground, angle over which it does; m the ground is pressed down at the site, angle over which
uniform vec4 uSwell;       // m by which it lies higher behind the front than it did; m by which everything is drawn lower; share of its heights that has melted away, and the height to which it sinks
// Metres by which a place so high is drawn above that. MoltenWorld.Raised and Sunk do the same.
float heaved(vec3 d, float height) {
    // A card knows an arc cosine to 1e-4 only, which is 60 m on the ground and 3 m on the slope of the wave. So angles are measured from below the camera.
    vec3 at = mat3(uMeltTurn) * d; float c = dot(at, uMeltSite.xyz), s = length(cross(at, uMeltSite.xyz)), x = s * uMeltNear.x - c * uMeltNear.y, on = c * uMeltNear.x + s * uMeltNear.y > 0.9 ? x * (1.0 + x * x * (1.0 / 6.0 + 0.075 * x * x)) : acos(clamp(c, -1.0, 1.0)) - uMeltNear.z;
    float angle = uMeltNear.z + on, off = (uMeltNear.w - on) / uHeave.y, dent = angle / uHeave.w;
    return uHeave.x * exp(-off * off) * mix(1.0, 0.4, angle / PI) - uHeave.z * exp(-dent * dent) * (1.0 - 0.9 * dent * dent) + (uSwell.x - uSwell.z * (height - uSwell.w)) * smoothstep(0.0, 1.5, off) - uSwell.y;
}
