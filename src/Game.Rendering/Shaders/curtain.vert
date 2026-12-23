#include "body.glsl"
#include "events.glsl"
#include "curtain.glsl"
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec2 uGrid;   // round the wound, from slow to fast
out vec4 vPlace;       // turn as a direction, share of the greatest speed, batch
out vec4 vLight;       // what falls on it; w = how thickly it still hangs
out vec3 vHaze;
out vec3 vThrough;
out vec3 vAt;          // km from the camera
out float vKelvin;
void main() {
    int sheetNumber = gl_BaseInstance;
    int cell = gl_VertexID / 6, corner = gl_VertexID % 6; ivec2 grid = ivec2(uGrid), at = ivec2(cell % grid.x, cell / grid.x) + ivec2(corner == 1 || corner == 2 || corner == 4 ? 1 : 0, corner == 2 || corner == 4 || corner == 5 ? 1 : 0);
    vec4 batch = uBatch[sheetNumber]; float turn = float(at.x % grid.x) / float(grid.x) * 2.0 * PI, share = float(at.y) / float(grid.y), since = uToSite.w - batch.x;
    vec2 way = vec2(cos(turn), sin(turn)); float ragged = textureLod(uGroundNoise, vec3(way * 0.31, uOnward.w + float(sheetNumber) * 0.37), 0.0).w + 0.6 * textureLod(uGroundNoise, vec3(way * 1.1, uOnward.w + float(sheetNumber) * 0.61), 0.0).w;
    float fast = held(uThrown.x * favour(turn) * (1.0 + 0.42 * ragged) * mix(0.10, 1.0, pow(share, 1.25)) * (1.0 - 0.07 * float(sheetNumber))), steep = mix(1.02, 0.70, share) + 0.10 * ragged;
    if (sheetNumber == 0 && uThrown.x > 1.2) fast = max(1.40, uThrown.x * favour(turn) * (1.0 + 0.30 * ragged) * mix(1.15, 2.0, share));   // the jet
    Flown p = fly(batch, turn, fast, lift(steep, batch.x), max(0.0, since)); vec3 km = uMiddle.xyz + p.at * uMiddle.w; vAt = km; float distance = length(km); gl_Position = uViewProj * vec4(km * 1000.0, 1.0);
    float gone = length(p.at - p.from) / max(0.05, sin(batch.y));
    vLight = vec4(sunlightAt(p.at * uCenter.w, 4.0) * uLight.rgb + uAmbient.rgb + vec3(1.0, 0.40, 0.12) * uThrown.w * 0.35 / dot(p.at, p.at), batch.w * smoothstep(0.0, 4.0, since) * (1.0 - smoothstep(mix(0.90, 0.40, smoothstep(0.3, 1.0, uThrown.w)), 1.0, p.share)) / (1.0 + (sheetNumber == 0 ? 0.25 : 0.55) * gone * gone) * (sheetNumber == 0 ? exp(-since / (0.32 * uForming)) : 1.0) * stays(uToSite.w));
    vKelvin = uThrown.z / pow(1.0 + since / 170.0, 0.42); vPlace = vec4(way, share, float(sheetNumber)); Haze haze = airTo(km / distance, distance, 4, 1.0); vHaze = haze.light; vThrough = haze.through;
}
