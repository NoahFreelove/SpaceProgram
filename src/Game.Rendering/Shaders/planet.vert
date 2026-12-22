#include "body.glsl"
layout(location = 0) in vec3 aOffset;   // metres from the patch origin, body axes
layout(location = 1) in vec3 aNormal;
layout(location = 2) in float aHeight;  // solid ground above the datum, metres
uniform vec3 uPatchOrigin;              // camera-relative metres, world axes
uniform vec3 uPatchBody;                // km from the centre, body axes
uniform float uSkirt;                   // how far the hanging edge drops, metres
uniform vec4 uStretch;                  // world axis along which a tide draws the body out; w = by how much
out vec3 vRelative;
out vec3 vLocal;
out vec3 vNormal;
out vec3 vDirection;
out float vHeight;
void main() {
    vLocal = aOffset; vHeight = aHeight; vNormal = aNormal; vDirection = normalize(uPatchBody + aOffset * 0.001);
    if (gl_VertexID >= 33 * 33) vLocal += vDirection * uSkirt;   // shaded like the rim it hangs from
    vRelative = uPatchOrigin + mat3(uBodyToWorld) * aOffset;
    if (uStretch.w > 0.0) { vec3 p = vRelative - uCenter.xyz * 1000.0; float along = dot(p, uStretch.xyz); vRelative += uStretch.xyz * along * uStretch.w - (p - uStretch.xyz * along) * 0.5 * uStretch.w; }
    gl_Position = uViewProj * vec4(vRelative, 1.0);
}
