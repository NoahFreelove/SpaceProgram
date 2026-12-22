#include "body.glsl"
// A ribbon that always turns its flat side to the camera.
layout(location = 0) in vec4 aPlace;    // from the camera, km; w = radius
layout(location = 1) in vec4 aAlong;    // unit direction; w = distance along the trail, km
layout(location = 2) in vec4 aLook;     // optical depth, kelvin, side, raggedness 0..1
out vec3 vPoint;
out vec3 vSide;
out vec4 vLook;
out vec2 vAlong;
void main() {
    vec3 side = cross(aAlong.xyz, normalize(aPlace.xyz)); float s = length(side); side = s > 1e-4 ? side / s : uRight.xyz / length(uRight.xyz);
    float least = 0.6 * uQuality.w * length(aPlace.xyz), radius = max(aPlace.w, least); vPoint = aPlace.xyz + side * aLook.z * radius; vSide = side;
    vAlong = vec2(aAlong.w, aPlace.w);
    vLook = vec4(aLook.x * aPlace.w / radius, aLook.y, aLook.z, aLook.w); gl_Position = uViewProj * vec4(vPoint * 1000.0, 1.0);
}
