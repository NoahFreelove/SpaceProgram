#include "body.glsl"
#include "events.glsl"
// Blocks on ballistic arcs, each found from its number and the time.
layout(binding = 1) uniform sampler2D uDepth;
uniform vec4 uSpot;    // camera -> ground zero, km; w = seconds
uniform vec4 uZenith;      // w = 1 in air
uniform vec4 uAlong;   // w = seed
uniform vec4 uThrow;   // fastest km/s, gravity km/s2, crater radius km, kelvin at the start
uniform vec3 uTint;
out vec4 vColor;
void main() {
    vec3 a = hash3(ivec3(gl_VertexID, 71, int(uAlong.w * 8192.0))), b = hash3(ivec3(gl_VertexID, 173, 9));
    float t = uSpot.w, bundle = floor(a.x * 23.0), turn = (bundle + (a.y - 0.5) * 0.7 * a.z) / 23.0 * 2.0 * PI;
    vec3 side = normalize(uAlong.xyz - uZenith.xyz * dot(uAlong.xyz, uZenith.xyz)), other = cross(uZenith.xyz, side), out_ = side * cos(turn) + other * sin(turn);
    float favoured = 0.72 + 0.28 * cos(turn), speed = uThrow.x * favoured * mix(0.18, 1.0, pow(b.x, 1.7)), rise = mix(0.62, 0.95, b.y);
    float g = uThrow.y, flight = 2.0 * speed * rise / g; vec3 v = out_ * sqrt(1.0 - rise * rise) + uZenith.xyz * rise;
    vec3 p = uSpot.xyz + out_ * uThrow.z * 0.6 * b.z + v * speed * t - uZenith.xyz * (0.5 * g * t * t);
    float km = length(p), size = uThrow.z * mix(0.004, 0.030, pow(a.z, 5.0));
    gl_Position = uViewProj * vec4(p * 1000.0, 1.0); float pixels = 2.0 * size / (km * uQuality.w), shown = clamp(pixels, 1.6, 9.0);
    gl_PointSize = shown; float faint = min(1.0, pixels * pixels / (shown * shown) * 3.0 + 0.12);
    float kelvin = uThrow.w * mix(0.55, 1.0, a.y) / pow(1.0 + t / (uZenith.w > 0.0 ? 14.0 : 40.0), 0.40);
    vec3 light = uTint * (uLight.rgb * sunlightAt(p - uCenter.xyz, 1.0) * 0.5 + uAmbient.rgb) + blackbody(kelvin) * 2.0; Haze haze = airTo(normalize(p), km, AIR_STEPS, 1.0);
    vColor = vec4(light * haze.through, 1.0) * faint * (1.0 - smoothstep(0.92, 1.0, t / flight));
    if (t >= flight || vColor.a < 0.003) gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
}
