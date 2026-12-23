#include "body.glsl"
#include "tile.glsl"
#include "relief.glsl"
// Terrain seen from straight above.
layout(location = 0) in vec3 aOffset;
layout(location = 1) in vec3 aHeights;
uniform vec4 uTarget;   // centre, 1 / width
uniform vec2 uFrozen;   // level of the sea, Celsius below which it freezes
layout(binding = 15) uniform sampler2DArray uCoverSheet;
out vec2 vTop;   // in the frame of the map; solid ground above the datum
void main() {
    Draw draw = uDraws[gl_BaseInstance]; vec3 rel = draw.origin.xyz + mat3(uBodyToWorld) * aOffset; vTop = vec2(dot(uReliefZ.xyz, rel) + uReliefZ.w, aHeights.x);
    // Ice counts as land, and towards it the water gets shallow (SeaSwell.Thawed).
    if (uFrozen.y > -300.0) { bool hanging; vec2 at = vec2(gridOf(gl_VertexID - gl_BaseVertex, hanging)) / float(GRID); float t = thawed(textureLod(uCoverSheet, onSheet(draw.slot.x, at, textureSize(uCoverSheet, 0).x), 0.0).y, uFrozen.y); if (t < 1.0) vTop.y = max(vTop.y, uFrozen.x - (t <= 0.0 ? -1.0 : min(uFrozen.x - aHeights.x, 9.0) * t)); }
    gl_Position = vec4((vec2(dot(uReliefU.xyz, rel) + uReliefU.w, dot(uReliefV.xyz, rel) + uReliefV.w) - uTarget.xy) * uTarget.z * 2.0, 0.5, 1.0);
}
