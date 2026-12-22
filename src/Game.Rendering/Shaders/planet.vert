#include "body.glsl"
layout(location = 0) in vec3 aOffset;   // metres from the patch origin, body axes
layout(location = 1) in vec3 aNormal;
layout(location = 2) in float aHeight;  // solid ground above the datum, metres
uniform vec3 uPatchOrigin;              // camera-relative metres, world axes
uniform vec3 uPatchBody;                // km from the centre, body axes
out vec3 vRelative;
out vec3 vLocal;
out vec3 vNormal;
out vec3 vDirection;
out float vHeight;
void main() {
    vLocal = aOffset; vHeight = aHeight; vNormal = aNormal; vDirection = normalize(uPatchBody + aOffset * 0.001);
    vRelative = uPatchOrigin + mat3(uBodyToWorld) * aOffset;
    gl_Position = uViewProj * vec4(vRelative, 1.0);
}
