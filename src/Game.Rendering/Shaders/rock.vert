#include "body.glsl"
layout(location = 0) in vec3 aPosition;      // on the unit sphere
layout(location = 1) in vec4 aPlace;         // centre from the camera and radius, km
layout(location = 2) in vec4 aTurn;          // quaternion
layout(location = 3) in vec4 aLook;          // kelvin, seed, brightness, elongation
layout(location = 4) in vec4 aTint;
layout(binding = 2) uniform sampler3D uGroundNoise;
out vec3 vPoint;       // from the camera, km
out vec3 vNormal;
out vec3 vStone;       // place within the rock's own noise
out vec3 vAxes;
flat out vec4 vLook;
flat out vec4 vTurn;
flat out vec3 vTint;
vec3 turn(vec4 q, vec3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
void main() {
    vec3 d = aPosition, stone = d * 0.30 + vec3(aLook.y, aLook.y * 1.7, aLook.y * 2.3), shape = mix(vec3(1.0), vec3(1.18, 0.86, 0.96), aLook.w);
    // A ball broken by a dozen flat cuts, then roughened.
    float cut = 1.12, sharp = 0.0; vec3 facet = d; ivec3 key = ivec3(int(aLook.y * 65521.0), 17, 5);
    for (int i = 0; i < ROCK_CUTS; i++) {
        vec3 h = hash3(key + ivec3(0, i, i * 7)), n = normalize(h * 2.0 - 1.0 + 1e-4);
        float at = mix(0.66, 0.98, fract(h.x * 7.3 + h.y * 3.1)) / max(1e-3, dot(n, d));
        if (at > 0.0 && dot(n, d) > 0.2 && at < cut) { cut = at; facet = n; sharp = 1.0; }
    }
    vec4 broad = textureLod(uGroundNoise, stone, 2.0), fine = textureLod(uGroundNoise, stone * 3.1, 1.0);
    float rough = 0.20, height = cut * (1.0 + rough * (broad.w * 1.1 + fine.w * 0.25));
    vec3 slope = rough * (broad.xyz * 1.1 * 0.30 + fine.xyz * 0.25 * 0.93); slope -= facet * dot(slope, facet);
    vec3 p = d * height * shape, n = normalize((mix(d, facet, sharp) - slope) / shape);
    float least = 0.75 * uQuality.w * length(aPlace.xyz), size = max(aPlace.w, least);   // never thinner than a pixel, only fainter
    vPoint = aPlace.xyz + turn(aTurn, p) * size; vNormal = turn(aTurn, n); vStone = stone; vAxes = d;
    vLook = vec4(aLook.xy, aLook.z * min(1.0, aPlace.w * aPlace.w / (least * least)), aPlace.w); vTurn = aTurn; vTint = aTint.rgb;
    gl_Position = uViewProj * vec4(vPoint * 1000.0, 1.0);
}
