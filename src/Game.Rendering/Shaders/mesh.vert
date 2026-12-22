#include "common.glsl"
layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec2 aUv;
uniform mat4 uModel;   // to camera-relative metres
uniform float uScale;
out vec3 vRelative;
out vec3 vNormal;
out vec3 vLocal;       // metres in the part's own axes
out vec3 vLocalNormal;
out vec2 vUv;
void main() {
    vec4 p = uModel * vec4(aPosition, 1.0); vRelative = p.xyz; vNormal = mat3(uModel) * aNormal; vLocal = aPosition * uScale; vLocalNormal = aNormal; vUv = aUv;
    gl_Position = uViewProj * p;
}
