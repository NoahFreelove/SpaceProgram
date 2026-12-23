#include "body.glsl"
#include "lighting.glsl"
#include "relief.glsl"
// The sea near the camera. The ground below it and whatever floats in it are drawn already and are seen through it.
in vec3 vRelative;
in vec3 vLocal;
in vec3 vDirection;
in vec3 vSun;
in vec3 vSky;
in vec3 vHaze;
in vec3 vThrough;
#ifdef TWIN
in vec3 vSun2;
#endif
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform sampler2DArray uPatterns;
layout(binding = 28) uniform sampler2D uBehind;        // the picture so far
layout(binding = 29) uniform sampler2D uBehindDepth;
uniform vec3 uShallow, uDeep, uSeedOffset;
uniform vec4 uOcean;
uniform vec3 uSink;
#include "sea.glsl"

float distanceAt(vec2 uv, vec3 ray) { float z = textureLod(uBehindDepth, uv, 0.0).r; return z <= 0.0 ? 1e9 : uForward.w / (z * max(1e-4, dot(ray, uForward.xyz))); }
vec3 arriving(vec3 sun, vec3 up, float metres, float footprint) {
    if (metres < 20000.0) sun *= craftShadow(vRelative, up);
    if (dot(sun, vec3(1.0)) > 0.0) sun *= cloudShadow(vRelative * 0.001 - uCenter.xyz, log2(max(footprint, 88.0) / 88.0));
    return sun;
}
void main() {
    vec3 d = normalize(vDirection), view = normalize(vRelative), v = -view; mat3 toWorld = mat3(uBodyToWorld); vec3 up = toWorld * d, dx = dFdx(vLocal), dy = dFdy(vLocal); float metres = length(vRelative), radius = uCenter.w * 1000.0;
    float a = length(dx), b = length(dy), footprint = pow(max(a, b), 0.8) * pow(min(a, b) + 1e-5, 0.2), fine = max(min(a, b), max(a, b) / uReads) + 1e-6, charted = seaDepth(vRelative, uOcean.y);
    vec4 n1 = textureLod(uGroundNoise, d * 0.83 + uSeedOffset, 0.0), n3 = textureLod(uGroundNoise, d * 17.0 + uSeedOffset, 0.0); vec3 base[GROUPS]; for (int i = 0; i < GROUPS; i++) base[i] = uSeaBase[i].xyz;
    Swell w = swellAt(base, vLocal, d, dx, dy, fine, radius, smoothstep(-0.2, 0.2, n3.w)); float calm = shoal(charted), wind = windOver(d) * (1.0 + 0.8 * ruffled(d, footprint, radius));

    // What is behind the surface: the bed where it is shallow, a hull, or nothing for a long way.
    vec2 uv = gl_FragCoord.xy * uViewport.zw; float c = max(dot(up, v), 0.02), path = max(0.0, distanceAt(uv, view) - metres), below = path * c; vec3 behind;
    vec2 bent = vec2(dot(toWorld * w.slope, normalize(uRight.xyz)), dot(toWorld * w.slope, normalize(uUp.xyz))) * calm * min(1.0, below * 0.5) * 0.10 / (1.0 + metres * 0.05); float path2 = distanceAt(uv - bent, view) - metres; if (path2 > 0.05) { path = path2; below = path * c; } else bent = vec2(0.0);
    behind = max(vec3(0.0), textureLod(uBehind, uv - bent, 0.0).rgb - vHaze) / max(vThrough, vec3(0.02)); float bottom = min(charted, uSink.x); bool thing = below < bottom * 0.8 - 0.15; float depth = thing ? max(charted, below) : max(below, charted > uSink.x * 0.8 ? charted : 0.0); if (!thing) path = max(path, pathFrom(depth, c));

    vec4 net = textureGrad(uPatterns, vec3(0.0), vec2(0.0), vec2(0.0));
    SeaPoint s; s.up = up; s.view = v; s.slope = toWorld * w.slope * calm; s.unseen = max(1e-5, slopes(wind) - w.seen) * mix(0.3, 1.0, calm); s.lift = w.height / max(0.3, uSeaNow.z) * calm; s.depth = depth; s.path = path; s.behind = behind; s.tint = n1.w; s.mirrored = vec3(0.0); s.mirrors = 0.0;
    s.foam = 0.8 * whitecaps(w, wind);
    vec3 ambient = vSky + uAmbient.rgb, sun = arriving(vSun, up, metres, footprint), second = vec3(0.0);
#ifdef TWIN
    turnTo(1); second = arriving(vSun2, up, metres, footprint); turnTo(0);
#endif
    SeaLook k; vec3 color = seaColor(s, Bright(sun, vSky), Bright(second, vSky), ambient, vSky, length(uCenter.xyz) - uCenter.w, k); pointLights(vRelative, k.n, v, k.water, vec3(0.02), max(k.rough, 0.2), color);
    // The last centimetres of water on a beach are not there at all.
    color = mix(textureLod(uBehind, uv, 0.0).rgb, color * vThrough + vHaze, smoothstep(0.0, 0.05, below));
    oColor = vec4(min(color, vec3(400.0)), 1.0);
}
