#include "body.glsl"
#include "relief.glsl"
#include "waves.glsl"
// The sea around the camera: rings around the point below it, narrow near by and wide towards the horizon, so that a crest near by has
// many vertices and the whole reaches beyond the edge of the world.
centroid out vec3 vRelative;
out vec3 vLocal;       // where this water would lie in a calm, metres from the point below the camera, body axes
centroid out vec3 vDirection;
#define EDGE centroid
#include "shine.glsl"
uniform vec4 uOcean;
uniform vec4 uGrid;    // rings, spokes, spokes in one batch, metres from the camera to the calm sea
uniform vec3 uRings;   // radius r = x (exp(y i) - 1); z = share of the waves that stand up
uniform vec3 uFootEast, uFootNorth, uFootUp;   // body axes
uniform float uFirst;  // batch
#include "heave.glsl"
void main() {
    int across = int(uGrid.z) + 1, ring = gl_VertexID / across, spoke = gl_VertexID % across + (int(uFirst) + gl_InstanceID) * int(uGrid.z); float angle = 2.0 * PI * float(spoke % int(uGrid.y)) / uGrid.y, grown = exp(uRings.y * float(ring)), r = uRings.x * (grown - 1.0), radius = uCenter.w * 1000.0 + uOcean.y;
    vec3 out_ = uFootEast * cos(angle) + uFootNorth * sin(angle); float a = r / radius, dip = sin(a * 0.5); vLocal = out_ * (radius * sin(a)) - uFootUp * (2.0 * radius * dip * dip); vDirection = normalize(uFootUp * cos(a) + out_ * sin(a));
    mat3 toWorld = mat3(uBodyToWorld); vec3 lying = toWorld * (vLocal - uFootUp * uGrid.w); float depth = seaDepth(lying, uOcean.y), longer = uRings.x * uRings.y * grown, wider = r * 2.0 * PI / uGrid.y, cell = max(longer, wider);
    vec3 shift = uRings.z > 0.0 ? shiftAt(vLocal, vDirection, cell, radius) * uRings.z * shoal(depth) : vec3(0.0);
    // A straight edge between two corners dips below a round world. Lifted by that much, the sea hides its bed out to the horizon.
    float dips = (longer * longer + wider * wider) / (8.0 * radius);
    // Under land the sea keeps out of the way.
    vRelative = lying + toWorld * (shift + vDirection * (dips + (uMeltSite.w > 0.0 ? heaved(vDirection, uOcean.y) : 0.0) - 3.0 * smoothstep(-0.5, -3.0, depth))); gl_Position = uViewProj * vec4(vRelative, 1.0);
    lightVertex(vRelative, vRelative * 0.001 - uCenter.xyz, toWorld * vDirection);
}
