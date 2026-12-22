#include "common.glsl"
in vec2 vUv;
out vec4 oColor;
layout(binding = 1) uniform samplerCube uGalaxy;
uniform float uGain;
void main() { oColor = vec4(texture(uGalaxy, viewRay(vUv)).rgb * uGain, 1.0); }
