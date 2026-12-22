#include "body.glsl"
#include "tile.glsl"
#include "relief.glsl"
// Terrain seen from straight above.
layout(location = 0) in vec3 aOffset;
layout(location = 1) in vec3 aHeights;
uniform vec4 uTarget;   // centre, 1 / width
out float vTop;
void main() {
    Draw draw = uDraws[gl_BaseInstance]; vec3 rel = draw.origin.xyz + mat3(uBodyToWorld) * aOffset; vTop = dot(uReliefZ.xyz, rel) + uReliefZ.w;
    gl_Position = vec4((vec2(dot(uReliefU.xyz, rel) + uReliefU.w, dot(uReliefV.xyz, rel) + uReliefV.w) - uTarget.xy) * uTarget.z * 2.0, 0.5, 1.0);
}
