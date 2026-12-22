#include "common.glsl"
layout(location = 0) in vec3 aA;
layout(location = 1) in vec3 aB;
layout(binding = 0) uniform sampler2D uExposure;
uniform float uHalfWidth;
noperspective out float vAcross;
flat out float vScale;
void main() {
    vScale = 1.0 / max(1e-4, texelFetch(uExposure, ivec2(0), 0).r);
    vec4 a = uViewProj * vec4(aA, 1.0), b = uViewProj * vec4(aB, 1.0); const float eps = 1e-4;
    if (a.w < eps && b.w < eps) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); vAcross = 0.0; return; }
    if (a.w < eps) a = mix(a, b, (eps - a.w) / (b.w - a.w));
    if (b.w < eps) b = mix(b, a, (eps - b.w) / (a.w - b.w));
    vec2 along = (b.xy / b.w - a.xy / a.w) * 0.5 * uViewport.xy; float l = length(along); along = l > 1e-6 ? along / l : vec2(1.0, 0.0);
    bool end = (gl_VertexID & 2) != 0; float side = (gl_VertexID & 1) != 0 ? 1.0 : -1.0; vec4 p = end ? b : a;
    p.xy += (vec2(-along.y, along.x) * side + along * (end ? 1.0 : -1.0)) * uHalfWidth * 2.0 * uViewport.zw * p.w; gl_Position = p; vAcross = side * uHalfWidth;
}
