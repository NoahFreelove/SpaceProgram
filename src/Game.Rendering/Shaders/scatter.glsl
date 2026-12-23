// Plants and stones: one record each, one entry per batch drawn.
struct Thing { vec3 offset; float size; float yaw, tint, rank, lush; };   // offset in metres from the patch origin, body axes
struct Batch { vec4 origin; vec4 body; };                                 // camera-relative metres, reach; km from the centre in body axes, kind
layout(std430, binding = 6) readonly buffer Things { Thing uThings[]; };
layout(std430, binding = 7) readonly buffer Batches { Batch uBatches[]; };
uniform int uFirstBatch;
uniform vec4 uClearing;   // camera-relative place without loose stones, and its radius; 0 = none

bool isStone(float kind) { return kind == 3.0 || kind == 5.0 || kind == 7.0; }
// Share of things still shown at a distance; the rest stand in for the missing by being larger, or are the larger ones already. Mirrors ScatterField.Kept.
float kept(float t) { return 1.0 / (1.0 + 9.0 * t * t); }
float grown(float t, float rank, bool stone) { float k = kept(t); return (stone ? 1.0 : pow(k, -0.28)) * smoothstep(0.0, 0.10, k - rank * 0.98 + 0.02) * smoothstep(1.0, 0.84, t); }

// Object space to camera-relative metres. No two stones have the same proportions: `form` stretches them.
void place(Thing thing, Batch batch, out vec3 root, out mat3 frame, out float size, out vec3 form) {
    mat3 toWorld = mat3(uBodyToWorld); vec3 up = normalize(batch.body.xyz + thing.offset * 0.001), east = normalize(cross(abs(up.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0), up)), north = cross(up, east); float c = cos(thing.yaw), s = sin(thing.yaw); bool stone = isStone(batch.body.w);
    root = batch.origin.xyz + toWorld * thing.offset; form = vec3(1.0); size = thing.size * grown(length(root) / batch.origin.w, thing.rank, stone); vec3 a = east * c + north * s, b = east * s - north * c;
    if (stone) {
        vec3 h = fract(thing.lush * vec3(1.0, 17.0, 289.0)); form = vec3(0.78 + 0.55 * h.x, 0.62 + 0.62 * h.y, 1.18 - 0.48 * h.x); float lean = (h.z - 0.5) * 0.7, cl = cos(lean), sl = sin(lean); vec3 u = up * cl + a * sl; a = a * cl - up * sl; up = u;
        if (uClearing.w > 0.0) size *= smoothstep(0.0, 0.35, length(root - uClearing.xyz) / uClearing.w - 0.8 - 0.5 * thing.size / uClearing.w);
    }
    frame = toWorld * mat3(a * form.x, up * form.y, b * form.z);
}
