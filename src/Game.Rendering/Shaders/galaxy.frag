#include "common.glsl"
#include "galaxy.glsl"
// A galaxy as it is seen while the map is pulled far out.
in vec2 vUv;
out vec4 oColor;
uniform float uGain;
uniform int uSteps;
void main() { oColor = vec4(max(vec3(0.0), galaxyLight(viewRay(vUv), uQuality.w, gradientNoise(gl_FragCoord.xy), uSteps)) * uGain, 0.0); }
