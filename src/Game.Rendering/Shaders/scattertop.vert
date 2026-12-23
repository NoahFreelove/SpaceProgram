#include "body.glsl"
#include "relief.glsl"
#include "scatter.glsl"
// Trees seen from straight above, so that they throw shadows like any other hill.
layout(location = 0) in vec3 aPosition;
uniform vec4 uTarget;   // centre, 1 / width
out vec2 vTop;
void main() {
    vec3 root, form; mat3 frame; float size; place(uThings[gl_BaseInstance + gl_InstanceID], uBatches[uFirstBatch + gl_DrawID], root, frame, size, form); vec3 rel = root + frame * aPosition * size; vTop = vec2(dot(uReliefZ.xyz, rel) + uReliefZ.w, -1e9);
    gl_Position = vec4((vec2(dot(uReliefU.xyz, rel) + uReliefU.w, dot(uReliefV.xyz, rel) + uReliefV.w) - uTarget.xy) * uTarget.z * 2.0, 0.5, 1.0);
}
