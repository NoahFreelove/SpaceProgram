#include "body.glsl"
out vec3 vPoint;   // relative to the body's centre, km, world axes
void main() {
    float a = float(gl_VertexID >> 1) / 256.0 * 2.0 * PI, r = (gl_VertexID & 1) == 0 ? uRing.x * 0.9999 : uRing.y * 1.0002;   // slack for the polygon's flat sides
    vPoint = uBodyToWorld[0].xyz * (cos(a) * r) + uBodyToWorld[2].xyz * (sin(a) * r); gl_Position = uViewProj * vec4((uCenter.xyz + vPoint) * 1000.0, 1.0);
}
