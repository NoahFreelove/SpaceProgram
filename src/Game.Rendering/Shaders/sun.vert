#include "common.glsl"
uniform vec4 uStar;      // direction, angular radius
uniform float uExtent;   // half size in radii
out vec2 vOffset;
flat out vec3 vRight, vUp;
void main() {
    vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 2.0 - 1.0; vOffset = corner * uExtent;
    vec3 axis = abs(uStar.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0); vRight = normalize(cross(axis, uStar.xyz)); vUp = cross(uStar.xyz, vRight);
    vec4 p = uViewProj * vec4(uStar.xyz + (vRight * corner.x + vUp * corner.y) * tan(min(1.4, uStar.w * uExtent)), 0.0); gl_Position = vec4(p.xy, 0.0, p.w);
}
