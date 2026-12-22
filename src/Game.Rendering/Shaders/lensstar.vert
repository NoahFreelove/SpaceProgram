#include "common.glsl"
// The star catalogue drawn into one face of a cube map.
layout(location = 0) in vec4 aStar;
layout(location = 1) in vec3 aColor;
out vec3 vColor;
uniform int uFace;
uniform float uGain;
uniform float uTexels;   // cube texels per reference pixel
void main() {
    vec3 d = aStar.xyz, p;
    switch (uFace) { case 0: p = vec3(-d.z, -d.y, d.x); break; case 1: p = vec3(d.z, -d.y, -d.x); break; case 2: p = vec3(d.x, d.z, d.y); break;
        case 3: p = vec3(d.x, -d.z, -d.y); break; case 4: p = vec3(d.x, -d.y, d.z); break; default: p = vec3(-d.x, -d.y, -d.z); }
    gl_Position = vec4(p.xy, 0.0, p.z); gl_PointSize = clamp(1.6 + 1.5 * pow(aStar.w, 0.33), 1.6, 4.5) * 2.0 * uTexels; vColor = aColor * aStar.w * uGain;
}
