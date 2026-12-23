#include "body.glsl"
#include "events.glsl"
#include "curtain.glsl"
// The larger pieces among it, one point each.
uniform int uBatches;
out vec4 vColor;
void main() {
    vec3 a = hash3(ivec3(gl_VertexID, 31, int(uOnward.w * 8192.0))), b = hash3(ivec3(gl_VertexID, 97, 5)); vec4 batch = uBatch[gl_VertexID % uBatches]; float bundle = floor(a.x * 41.0), turn = (bundle + (a.y - 0.5) * 1.3 * a.z) / 41.0 * 2.0 * PI, since = uToSite.w - batch.x - b.z * 6.0;
    float fast = held(uThrown.x * favour(turn) * (0.86 + 0.32 * hash3(ivec3(int(bundle), 7, 7)).x) * mix(0.12, 1.12, pow(b.x, 1.3))); Flown p = fly(batch, turn, fast, lift(mix(0.62, 1.15, b.y * b.y), batch.x), max(0.0, since)); vec3 km = uMiddle.xyz + p.at * uMiddle.w; float far = length(km);
    gl_Position = uViewProj * vec4(km * 1000.0, 1.0); float size = uMiddle.w * mix(0.0006, 0.0052, pow(a.z, 6.0)) * mix(0.10, 1.0, uThrown.w), pixels = 2.0 * size / (far * uQuality.w), shown = clamp(pixels, 1.5, 7.0); gl_PointSize = shown;
    float faint = min(1.0, pixels * pixels / (shown * shown) * 4.0 + 0.10) * smoothstep(0.0, 3.0, since) * (1.0 - smoothstep(0.94, 1.0, p.share)) * sqrt(stays(uToSite.w)), kelvin = uThrown.z * mix(0.55, 1.0, a.y) / pow(1.0 + since / 240.0, 0.40);
    vec3 light = uStuff * mix(1.0, 0.22, smoothstep(1100.0, 1900.0, kelvin) * smoothstep(0.3, 1.0, uThrown.w)) * (uLight.rgb * sunlightAt(p.at * uCenter.w, 1.0) + uAmbient.rgb) + embers(kelvin) * 3.0; Haze haze = airTo(km / far, far, 3, 1.0); vColor = vec4(light * haze.through, 1.0) * faint;
    if (since <= 0.0 || p.share >= 1.0 || faint < 0.004) gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
}
