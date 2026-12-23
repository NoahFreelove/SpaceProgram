#include "common.glsl"
in vec2 vOffset;
flat in vec3 vRight, vUp;
out vec4 oColor;
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform sampler3D uCells;   // y: seething cells in three sizes, bright in the middle
uniform vec4 uStar;
uniform vec3 uTint, uPlaceTint;   // from afar, and where the disc is a place
uniform float uDisc;       // radiance of the disc centre
uniform float uStarDepth;
uniform float uExtent;
uniform float uSpin;
uniform vec4 uKind;        // spots, size of the grain, prominences, corona
uniform float uHeat;       // temperature, the Sun's being 1
uniform float uSimmer;     // slow clock of the surface
uniform float uRuddy;      // how much of the red of a cool star shows even from afar
uniform float uClose;      // 0 for a point of light, 1 where the disc is a place

// Everything is read at the level of detail that fits the pixel, so that whatever is too fine to see has faded into its mean.
float ground(vec3 p, float foot) { return textureLod(uGroundNoise, p, clamp(log2(max(1e-9, foot * 128.0)), 0.0, 7.0)).w; }
float cells(vec3 p, float foot) { return textureLod(uCells, p, clamp(log2(max(1e-9, foot * 128.0)), 0.0, 7.0)).y - textureLod(uCells, vec3(0.5), 7.0).y; }
vec3 turned(vec3 v) { float c = cos(uSpin), k = sin(uSpin); return vec3(v.x * c - v.z * k, v.y, v.x * k + v.z * c); }

// Brightness of the surface at a point, about 1 on average. foot = radii covered by a pixel there.
float surface(vec3 s, float foot, float mu) {
    float f = 1.3 / uKind.y; vec3 drift = vec3(0.0, uSimmer, uSimmer * 0.7);
    float coarse = cells(s * f + drift, foot * f), fine = cells(s * f * 4.7 - drift * 2.0, foot * f * 4.7), finest = cells(s * f * 23.0 + drift * 5.0, foot * f * 23.0), last = cells(s * f * 110.0, foot * f * 110.0);
    float grain = coarse * 0.9 + fine * 1.0 + finest * 0.9 + last * 0.7;
    // Spots come in groups: on a star like the Sun in two belts and few of them, on a restless one large and anywhere.
    float restless = smoothstep(0.35, 1.0, uKind.x), height = abs(s.y), belt = mix(smoothstep(0.04, 0.16, height) * smoothstep(0.60, 0.40, height), 1.0, restless);
    float busy = smoothstep(mix(0.42, 0.10, restless), mix(0.80, 0.70, restless), ground(s * 0.55 + 0.23, max(foot * 0.55, 0.012)) + 0.5) * belt;
    float size = mix(1.15, 0.42, restless), level = cells(s * size + 0.37, foot * size) * 1.6 + cells(s * size * 3.3 + 0.11, foot * size * 3.3) * 0.45 + fine * 0.20 + finest * 0.16 + last * 0.10 + busy * mix(0.10, 0.24, uKind.x) - 0.50;
    float shade = smoothstep(0.0, 0.03, level) * smoothstep(0.0, 0.04, uKind.x) * saturate(busy * 6.0), core = smoothstep(0.05, 0.10, level) * shade;
    // Bright net round the groups, best seen towards the edge.
    float veins = busy * (1.0 - shade) * saturate(0.35 + fine * 3.0 + finest * 2.0);
    return max(0.03, 1.0 + grain + veins * mix(0.25, 0.75, 1.0 - mu)) * (1.0 - (0.42 - finest * 0.5) * shade) * (1.0 - 0.60 * core);
}

// Arches of glowing gas on the edge of the disc. at = place in radii, right and up on the picture.
float arches(vec2 at, vec3 way, float foot) {
    float sum = 0.0, ragged = ground(vec3(at * 1.9, 0.3 + uSimmer), foot * 1.9), fray = ground(vec3(at * 6.0, 0.7 - uSimmer), foot * 6.0);
    for (int i = 0; i < 14; i++) {
        vec3 h = hash3(ivec3(i, 7, 23)), g = hash3(ivec3(i, 41, 5)); if (h.z > 0.25 + uKind.z * 0.75) continue;
        float y = (h.x * 2.0 - 1.0) * 0.85, a = h.y * 2.0 * PI, w = sqrt(1.0 - y * y); vec3 foothold = vec3(w * cos(a + uSpin), y, w * sin(a + uSpin));
        // Turned back from the star's own axes to the picture's.
        vec2 p = vec2(dot(foothold, vRight), dot(foothold, vUp)); float out_ = length(p), deep = dot(foothold, way); if (abs(deep) > 0.42) continue;
        vec2 n = p / max(1e-4, out_); float tall = mix(0.04, 0.17, g.x * g.x) * (0.5 + 0.8 * uKind.z), wide = tall * mix(0.55, 1.5, g.y);
        vec2 q = vec2(dot(at, vec2(-n.y, n.x)) / wide, (dot(at, n) - out_) / tall) + vec2(ragged, fray) * vec2(0.34, 0.22); float ring = length(q), thick = mix(0.10, 0.24, g.z);
        float strand = 0.5 + 0.5 * cos(ring * 38.0 + ragged * 9.0), bow = exp(-pow((ring - 0.80) / thick, 2.0)) * (0.55 + 0.6 * strand) * (0.5 + 0.9 * saturate(0.5 + fray * 1.8)) * mix(1.3, 0.7, saturate(q.y)), veil = smoothstep(1.0, 0.2, ring) * 0.14 * saturate(0.5 + ragged * 2.0);
        sum += (bow + veil) * smoothstep(0.42, 0.25, abs(deep));
    }
    return sum;
}
void main() {
    float far = length(vOffset); if (far > uExtent) discard;
    float theta = atan(far / uExtent * tan(min(1.4, uStar.w * uExtent))), r = sin(theta) / sin(uStar.w), pixel = max(fwidth(r), 1e-6);
    float cover = smoothstep(1.0 + pixel, 1.0 - pixel, r); vec3 color = vec3(0.0), side = (vRight * vOffset.x + vUp * vOffset.y) / max(1e-5, far);
    vec3 tint = mix(uTint, uPlaceTint, max(uClose, uRuddy));
    if (cover > 0.0) {
        float impact = min(r, 1.0), mu = sqrt(max(0.0, 1.0 - impact * impact)); vec3 limb = 1.0 - min(vec3(0.95), vec3(0.50, 0.70, 0.88) * clamp(1.22 - 0.22 * uHeat, 0.55, 1.15)) * (1.0 - pow(mu, mix(0.62, 0.85, uClose))); float light = 1.0;
        if (pixel < 0.12) {
            float around = asin(impact) - theta; vec3 s = turned(side * sin(around) - uStar.xyz * cos(around));
            light = mix(1.0, surface(s, pixel / max(0.12, mu), mu), smoothstep(0.12, 0.05, pixel));
        }
        // What is darker is cooler, and so redder. The brightest grains stay below white.
        vec3 hue = mix(vec3(1.0), light < 1.0 ? vec3(0.62, 1.35, 2.3) : vec3(0.75, 0.90, 1.10), uClose * saturate(1.95 - uHeat)); color = tint * limb * pow(vec3(light), hue) * uDisc;
    }
    // Fire along the edge, and the pale crown beyond. Both are drowned by the disc unless it is hidden or fills much of the view.
    vec3 around = turned(side); float height = max(0.0, r - 1.0), foot = max(pixel, 1e-6);
    float rays = ground(around * 0.42 + 0.2, foot * 0.42) * 0.9 + ground(around * 1.3 + 0.6, foot * 1.3) * 0.45, fall = pow(max(1.0, r), -3.2 - 1.6 * rays) * smoothstep(uExtent, uExtent * 0.4, r);
    vec3 beyond = fall * mix(vec3(1.0, 0.94, 0.88), tint, mix(0.45, 0.85, uRuddy)) * mix(0.55, 1.6, uRuddy) * uKind.w * mix(1.0, 0.14, uClose);
    if (uKind.z > 0.0 && height < 0.42 && pixel < 0.05) {
        vec3 at = around * r; float grass = saturate(0.55 + ground(at * 7.0, foot * 7.0) * 1.3), skin = exp(-height / 0.007) * 0.55 * grass;
        beyond += (arches(vOffset / max(1e-5, far) * r, uStar.xyz, foot) + skin) * mix(vec3(1.0, 0.17, 0.07), tint, 0.20) * min(uDisc, 2.5) * 0.45 * smoothstep(0.05, 0.02, pixel);
    }
    color += (1.0 - cover) * beyond; oColor = vec4(color, cover); gl_FragDepth = cover > 0.5 ? uStarDepth : 0.0;
}
