#include "body.glsl"
#include "scatter.glsl"
// Stones seen from the sun.
layout(location = 0) in vec3 aPosition;
uniform vec4 uTarget[3];   // camera-relative metres -> place on the map and depth, all 0..1
void main() {
    vec3 root, form; mat3 frame; float size; place(uThings[gl_BaseInstance + gl_InstanceID], uBatches[uFirstBatch + gl_DrawID], root, frame, size, form); if (size <= 0.0) { gl_Position = vec4(0.0, 0.0, -2.0, 1.0); return; }
    vec4 rel = vec4(root + frame * aPosition * size, 1.0); gl_Position = vec4(dot(uTarget[0], rel) * 2.0 - 1.0, dot(uTarget[1], rel) * 2.0 - 1.0, dot(uTarget[2], rel), 1.0);
}
