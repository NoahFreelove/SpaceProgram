// Plants and stones: one record each, one entry per batch drawn.
struct Thing { vec3 offset; float size; float yaw, tint, rank, lush; };   // offset in metres from the patch origin, body axes
struct Batch { vec4 origin; vec4 body; };                                 // camera-relative metres, reach; km from the centre in body axes, kind
layout(std430, binding = 6) readonly buffer Things { Thing uThings[]; };
layout(std430, binding = 7) readonly buffer Batches { Batch uBatches[]; };
uniform int uFirstBatch;

// Share of things still shown at a distance; the rest stand in for the missing by being larger. Mirrors ScatterField.Kept.
float kept(float t) { return 1.0 / (1.0 + 9.0 * t * t); }
float grown(float t, float rank) { float k = kept(t); return pow(k, -0.28) * smoothstep(0.0, 0.10, k - rank * 0.98 + 0.02) * smoothstep(1.0, 0.84, t); }

// Object space to camera-relative metres.
void place(Thing thing, Batch batch, out vec3 root, out mat3 frame, out float size) {
    mat3 toWorld = mat3(uBodyToWorld); vec3 up = normalize(batch.body.xyz + thing.offset * 0.001), east = normalize(cross(abs(up.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0), up)), north = cross(up, east); float c = cos(thing.yaw), s = sin(thing.yaw);
    root = batch.origin.xyz + toWorld * thing.offset; frame = toWorld * mat3(east * c + north * s, up, east * s - north * c); size = thing.size * grown(length(root) / batch.origin.w, thing.rank);
}
