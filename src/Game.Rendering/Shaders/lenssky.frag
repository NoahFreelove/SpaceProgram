#include "common.glsl"
// The unresolved sky at its final brightness, into one face of the map that light rays bent by a black hole look up.
in vec2 vUv;
out vec4 oColor;
layout(binding = 1) uniform samplerCube uGalaxy;
uniform float uGain;
uniform int uFace;
void main() {
    vec2 c = vUv * 2.0 - 1.0; vec3 d;
    switch (uFace) { case 0: d = vec3(1, -c.y, -c.x); break; case 1: d = vec3(-1, -c.y, c.x); break; case 2: d = vec3(c.x, 1, c.y); break;
        case 3: d = vec3(c.x, -1, -c.y); break; case 4: d = vec3(c.x, -c.y, 1); break; default: d = vec3(-c.x, -c.y, -1); }
    oColor = vec4(textureLod(uGalaxy, d, 0.0).rgb * uGain, 1.0);
}
