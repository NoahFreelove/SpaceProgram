#include "common.glsl"
uniform vec3 uPosition;
uniform float uSize;
void main() { gl_Position = uViewProj * vec4(uPosition, 1.0); gl_PointSize = uSize; }
