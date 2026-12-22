#include "common.glsl"
layout(location = 0) in vec4 aCenter;   // camera-relative nozzle; w = its radius, the unit of everything below
layout(location = 1) in vec4 aAxis;     // the way the gas goes; w = throttle
layout(location = 2) in vec4 aCore;     // w = expansion
layout(location = 3) in vec4 aEdge;     // w = soot
layout(location = 4) in vec4 aShape;    // length, radius at the far end, kind + ignition, seed
layout(location = 5) in vec4 aExtra;    // burning length, shock diamonds, turbulence, floor or length of the craft
layout(location = 6) in vec3 aHull;     // radius at the nozzle, widening, length if nothing stands in the way
flat out vec3 vOrigin;                  // camera in plume space
flat out mat3 vBasis;
flat out vec4 vCore, vEdge, vShape, vExtra;
flat out vec4 vHull;                    // radius at the nozzle, widening, start of the gas, metres per nozzle radius
flat out float vThrottle, vLength;
const int faces[36] = int[36](0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5);
void main() {
    vec3 d = aAxis.xyz, t = normalize(cross(d, abs(d.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0))), b = cross(d, t); mat3 basis = mat3(t, b, d);
    int i = faces[gl_VertexID];
    float start = int(aShape.z) == 0 ? -1.2 : -2.5, z = (i & 4) != 0 ? aShape.x : start, wide = int(aShape.z) == 0 && aExtra.w > 0.0 ? aShape.y : aHull.x + aHull.y * z;
    vec3 corner = vec3((i & 1) != 0 ? wide : -wide, (i & 2) != 0 ? wide : -wide, z), at = aCenter.xyz + basis * corner * aCenter.w;
    vBasis = basis; vOrigin = transpose(basis) * -aCenter.xyz / aCenter.w; vHull = vec4(aHull.xy, start, aCenter.w); vLength = aHull.z;
    vCore = aCore; vEdge = aEdge; vShape = aShape; vExtra = aExtra; vThrottle = aAxis.w; gl_Position = uViewProj * vec4(at, 1.0);
}
