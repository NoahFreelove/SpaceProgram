#include "common.glsl"
// One celestial body, lengths in kilometres so planet-sized floats keep their precision.
layout(std140, binding = 1) uniform Body {
    vec4 uCenter;        // relative to the camera; w = radius
    vec4 uToSun;         // from the centre; w = angular radius of the sun
    vec4 uLight;         // sunlight arriving at the body; w = atmosphere top radius, 0 when airless
    vec4 uRayleigh;      // per km; w = 1 / scale height
    vec4 uMieScatter;    // per km; w = 1 / scale height
    vec4 uMieExtinct;    // per km; w = anisotropy
    vec4 uAbsorb;        // per km; w = layer altitude
    vec4 uAmbient;       // night floor; w = 1 / absorbing layer half width
    vec4 uOccluder[4];   // bodies that can eclipse this one, relative to its centre; w = radius
    vec4 uClouds;        // bottom radius, top radius, coverage, extinction per km (0 = none)
    vec4 uCloudColor;    // w = slow phase for churning detail
    vec4 uRing;          // inner radius, outer radius, opacity, present
    vec4 uRingColor;     // w = share of the air that veils the ground
    vec4 uGround;        // mean ground colour for bounce light; w = occluder count
    mat4 uWorldToCloud;
    mat4 uBodyToWorld;
    vec4 uMoon;          // towards the brightest neighbour; w = how much more forward haze scatters blue than red
    vec4 uMoonLight;     // light arriving from it; w = share of the light in haze that goes to every side alike
    vec4 uBelt;          // debris ring: inner radius, outer radius, opacity, present
    vec4 uBeltAxis;      // its normal in world axes; w = 0..1 how settled it is
    vec4 uBeltSide;      // where its map starts; w = half thickness
    vec4 uBlast;         // an explosion or falling star, from the centre; w = radius of the blast front
    vec4 uBlastLook;     // mist raised at the front, how far clouds behind it have cleared, light it throws, reach of that light
    vec4 uToSun2;        // the lesser of two suns, from the centre; w = its angular radius
    vec4 uLight2;        // sunlight arriving from it; w = occluder count
    vec4 uOccluder2[4];  // bodies that can hide it
    vec4 uEmber;           // light of molten ground in the air over it; w = angle from the site beyond which there is none
    vec4 uEmberSite;       // where it began, world axes; w = angle it has come
};
#ifdef TWIN
// For worlds under two suns every program has a second form. Whatever is written about "the sun" then means the one that
// was turned to last; the brighter one is number 0 and the usual state.
int sunTurn = 0; vec4 sunWay = uToSun, sunLight = uLight;
void turnTo(int sun) { sunTurn = sun; sunWay = sun == 0 ? uToSun : uToSun2; sunLight = vec4(sun == 0 ? uLight.rgb : uLight2.rgb, uLight.w); }
int hiders() { return int(sunTurn == 0 ? uGround.w : uLight2.w); }
vec4 hider(int i) { return sunTurn == 0 ? uOccluder[i] : uOccluder2[i]; }
// Light of the lesser sun in units of the brighter one, for sums that are scaled by that in the end.
vec3 lesser() { return uLight2.rgb / max(uLight.rgb, vec3(1e-3)); }
#define uToSun sunWay
#define uLight sunLight
#else
int hiders() { return int(uGround.w); }
vec4 hider(int i) { return uOccluder[i]; }
#endif
layout(binding = 8) uniform sampler2D uTransmittance;
layout(binding = 9) uniform sampler2D uMultiScatter;
layout(binding = 10) uniform sampler2D uSkyIrradiance;
layout(binding = 11) uniform samplerCube uWeather;
layout(binding = 12) uniform sampler2D uRingProfile;
layout(binding = 13) uniform sampler3D uCloudNoise;
layout(binding = 22) uniform samplerCube uLand;      // body-fixed; share of land, and how much rain it gets
layout(binding = 19) uniform sampler2D uBeltMap;     // angle, radius -> optical depth of the debris
layout(binding = 20) uniform sampler2D uBeltFine;    // ringlets

bool hasAir() { return uLight.w > 0.0; }

// Near and far hit of a sphere at the origin; x > y when missed.
vec2 hitSphere(vec3 origin, vec3 direction, float radius) {
    float b = dot(origin, direction); vec3 closest = origin - b * direction;
    float h = radius * radius - dot(closest, closest);
    if (h < 0.0) return vec2(1.0, -1.0);
    h = sqrt(h); return vec2(-b - h, -b + h);
}

vec3 transmittanceToTop(float r, float mu) {
    float ground = uCenter.w, top = uLight.w, H = sqrt(top * top - ground * ground);
    r = clamp(r, ground, top);
    float rho = sqrt(max(0.0, r * r - ground * ground));
    float d = max(0.0, -r * mu + sqrt(max(0.0, r * r * (mu * mu - 1.0) + top * top)));
    float lo = top - r, hi = rho + H; vec2 size = vec2(textureSize(uTransmittance, 0));
    vec2 uv = vec2((d - lo) / (hi - lo), rho / H);
    return textureLod(uTransmittance, (saturate(vec3(uv, 0)).xy * (size - 1.0) + 0.5) / size, 0.0).rgb;
}

// Fraction of the sun's disc above the body's geometric horizon.
float aboveHorizon(vec3 p, float softness) {
    float r = length(p), s = min(1.0, uCenter.w / max(r, uCenter.w)), mu = dot(p, uToSun.xyz) / max(r, 1e-6);
    float horizon = -sqrt(max(0.0, 1.0 - s * s)), w = max(0.0015, uToSun.w * s) * softness;
    return smoothstep(-w, w, mu - horizon);
}

float eclipse(vec3 p) {
    float light = 1.0; int count = hiders();
    for (int i = 0; i < min(count, 4); i++) {
        vec4 body = hider(i); vec3 to = body.xyz - p; float d = length(to), a = asin(min(1.0, body.w / d)), s = uToSun.w;
        float along = dot(to, uToSun.xyz); if (along <= 0.0) continue;
        float apart = atan(length(cross(to, uToSun.xyz)), along), least = a >= s ? 0.0 : 1.0 - a * a / (s * s);
        light *= mix(least, 1.0, smoothstep(abs(a - s), a + s, apart));
    }
    return light;
}

// Debris thrown into orbit by an event: like a ring, but with an outline of its own that may still be spreading.
float beltDensity(vec3 p, float lod) {
    float z = dot(p, uBeltAxis.xyz); vec3 flat_ = p - uBeltAxis.xyz * z; float r = length(flat_), across = (r - uBelt.x) / (uBelt.y - uBelt.x); if (across <= 0.0 || across >= 1.0) return 0.0;
    float angle = atan(dot(flat_, cross(uBeltAxis.xyz, uBeltSide.xyz)), dot(flat_, uBeltSide.xyz));
    return textureLod(uBeltMap, vec2(angle / (2.0 * PI), across), lod).r * mix(1.0, textureLod(uBeltFine, vec2(across, 0.5), lod * 1.5).r * 1.6, uBeltAxis.w * 0.95) * uBelt.z;
}
float beltShadow(vec3 p) {
    if (uBelt.w == 0.0) return 1.0;
    float down = dot(uToSun.xyz, uBeltAxis.xyz), t = -dot(p, uBeltAxis.xyz) / (abs(down) < 1e-4 ? 1e-4 : down); if (t <= 0.0) return 1.0;
    return exp(-0.8 * beltDensity(p + uToSun.xyz * t, 1.0) / max(0.10, abs(down)));
}

// Sunlight (0..1 per channel) reaching a body-relative point through air, horizon and eclipses.
vec3 sunlightAt(vec3 p, float softness) {
    float seen = aboveHorizon(p, softness); if (seen <= 0.0) return vec3(0.0);
    vec3 light = vec3(seen * eclipse(p) * beltShadow(p));
    if (hasAir()) { float r = length(p); if (r < uLight.w) light *= transmittanceToTop(r, dot(p, uToSun.xyz) / r); }
    return light;
}

vec3 skyIrradiance(float sunCos) { float n = float(textureSize(uSkyIrradiance, 0).x); return hasAir() ? textureLod(uSkyIrradiance, vec2((saturate(sunCos * 0.5 + 0.5) * (n - 1.0) + 0.5) / n, 0.5), 0.0).rgb : vec3(0.0); }

// Light from the brightest neighbour on a surface, while that is above the horizon.
vec3 moonOn(vec3 up, vec3 n) { return uMoonLight.rgb * smoothstep(-0.04, 0.10, dot(up, uMoon.xyz)) * max(0.0, dot(n, uMoon.xyz)); }

struct Haze { vec3 light; vec3 through; };

// Places samples densely around the lowest point of the ray, where nearly all the air is.
float warpStep(float s, float lowest) {
    const float k = 1.7;
    if (s < lowest) return lowest - lowest * pow((lowest - s) / lowest, k);
    return lowest + (1.0 - lowest) * pow((s - lowest) / max(1e-5, 1.0 - lowest), k);
}

// How strongly air and haze throw the sun's light into a direction.
struct Phase { float rayleigh; vec3 mie; };
Phase phaseOf(vec3 direction) {
    float cosSun = dot(direction, uToSun.xyz), g = uMieExtinct.w; vec3 gs = min(vec3(g) + uMoon.w * vec3(-1.0, -0.5, 1.0), 0.95);
    return Phase(3.0 / 16.0 * (1.0 + cosSun * cosSun), 0.25 * mix((1.0 - gs * gs) / pow(max(vec3(1e-4), 1.0 + gs * gs - 2.0 * gs * cosSun), vec3(1.5)), vec3(1.0), uMoonLight.w));
}
// What one place in the air throws on, of one sun: per km, sunlight taken as 1.
vec3 scattered(vec3 p, float r, float h, vec3 sr, vec3 sm, Phase phase, float multiSize) {
    float mu = dot(p, uToSun.xyz) / r; vec3 sun = transmittanceToTop(r, mu) * aboveHorizon(p, 5.0);
    vec3 multi = textureLod(uMultiScatter, (saturate(vec3(mu * 0.5 + 0.5, h / (uLight.w - uCenter.w), 0)).xy * (multiSize - 1.0) + 0.5) / multiSize, 0.0).rgb;
    vec3 source = sun * (sr * phase.rayleigh + sm * phase.mie) + multi * (sr + sm); if (hiders() > 0) source *= eclipse(p);
    return source;
}

// Light scattered towards the ray origin between two distances, and what survives of the background.
// `thin` scales the air along the ray only, not the light that feeds it.
const int MAX_STEPS = 32;
Haze integrateAir(vec3 origin, vec3 direction, float from, float to, int steps, float jitter, float thin) {
    Haze haze = Haze(vec3(0.0), vec3(1.0));
    if (!hasAir() || to <= from) return haze;
    float ground = uCenter.w; Phase phase = phaseOf(direction);
#ifdef TWIN
    turnTo(1); Phase phase2 = phaseOf(direction); turnTo(0); vec3 ratio = lesser();
#endif
    float lowest = clamp((-dot(origin, direction) - from) / (to - from), 0.0, 1.0), previous = 0.0;
    float multiSize = float(textureSize(uMultiScatter, 0).x);
    for (int i = 0; i < min(steps, MAX_STEPS); i++) {
        float next = warpStep(float(i + 1) / float(steps), lowest), middle = warpStep((float(i) + 0.5 + jitter) / float(steps), lowest);
        float dt = (next - previous) * (to - from); previous = next;
        vec3 p = origin + direction * mix(from, to, middle); float r = length(p), h = max(0.0, r - ground);
        float dr = exp(-h * uRayleigh.w) * thin, dm = exp(-h * uMieScatter.w) * thin, da = max(0.0, 1.0 - abs(h - uAbsorb.w) * uAmbient.w) * thin;
        vec3 sr = uRayleigh.rgb * dr, sm = uMieScatter.rgb * dm, extinct = max(vec3(1e-8), sr + uMieExtinct.rgb * dm + uAbsorb.rgb * da);
        vec3 source = scattered(p, r, h, sr, sm, phase, multiSize);
#ifdef TWIN
        turnTo(1); source += scattered(p, r, h, sr, sm, phase2, multiSize) * ratio; turnTo(0);
#endif
        vec3 pass = exp(-extinct * dt);
        haze.light += haze.through * source * (1.0 - pass) / extinct; haze.through *= pass;
    }
    haze.light *= uLight.rgb;
    if (uEmber.x > 0.0) {   // glowing ground lights the air from below
        vec3 at = normalize(origin + direction * mix(from, to, lowest)); float away = acos(clamp(dot(at, uEmberSite.xyz), -1.0, 1.0));
        haze.light += dot(vec3(1.0 / 3.0), 1.0 - haze.through) * uEmber.rgb * smoothstep(-0.16, 0.10, min(uEmberSite.w, uEmber.w) - away);
    }
    haze.light += (1.0 - haze.through) * uMoonLight.rgb * vec3(0.05, 0.08, 0.12) * smoothstep(-0.10, 0.20, dot(normalize(origin), uMoon.xyz));   // the moonlit sky
    return haze;
}

// Air between the camera and a point this many km along the ray.
Haze airTo(vec3 direction, float km, int steps, float thin) {
    if (!hasAir()) return Haze(vec3(0.0), vec3(1.0));
    vec3 origin = -uCenter.xyz; vec2 top = hitSphere(origin, direction, uLight.w);
    return integrateAir(origin, direction, max(0.0, top.x), min(km, top.y), steps, 0.0, thin);
}

float ringPixel = 0.0;   // width of a pixel on the ring; its finest gaps are averaged over that
float ringDensity(float radius) {
    if (uRing.w == 0.0 || radius < uRing.x || radius > uRing.y) return 0.0;
    float texels = ringPixel / (uRing.y - uRing.x) * float(textureSize(uRingProfile, 0).x); return textureLod(uRingProfile, vec2((radius - uRing.x) / (uRing.y - uRing.x), 0.5), log2(max(1.0, texels))).r * uRing.z;
}
float ringShadow(vec3 p) {
    if (uRing.w == 0.0) return 1.0;
    vec3 axis = uBodyToWorld[1].xyz; float down = dot(uToSun.xyz, axis), t = -dot(p, axis) / (abs(down) < 1e-4 ? 1e-4 : down);
    if (t <= 0.0) return 1.0;
    return exp(-3.0 * ringDensity(length(p + uToSun.xyz * t)) / max(0.15, abs(down)));
}

// Coverage beyond 1 describes an unbroken deck, which is smooth instead of lumpy.
float cloudDeck() { return saturate((uClouds.z - 0.9) * 2.5); }
// What the weather map and a mid-sized break-up pattern say about one place. An even sheet hides its lumps; `tall` runs from a low
// layer to towers that fill the whole depth. The unbroken deck of an overcast world has an almost level top and shows its swirls as `tint`.
struct Weather { float cover, tall, sheet, tint; };
// The land below, which changes too slowly to be looked up at every step. Call lookDown first, and again after some distance.
vec2 below = vec2(0.0);
void lookDown(vec3 p) { below = textureLod(uLand, p * mat3(uBodyToWorld), 0.0).rg * (1.0 - cloudDeck()); }
// The front of a large explosion raises a ring of cloud and leaves clear sky behind it for a while.
float blastCover(vec3 p, float cover) {
    if (uBlastLook.x + uBlastLook.y == 0.0) return cover;
    float d = length(p - uBlast.xyz), behind = uBlast.w - d, ragged = (cover - 0.5) * 9.0; cover *= 1.0 - uBlastLook.y * smoothstep(0.0, 14.0, behind + ragged);
    return saturate(cover + uBlastLook.x * exp(-pow((behind - 2.0) / 2.6, 2.0)));
}
// What it throws on clouds, from within or from far above them.
vec3 blastGlow(vec3 p) { if (uBlastLook.z == 0.0) return vec3(0.0); float d = length(p - uBlast.xyz) / uBlastLook.w; return vec3(1.0, 0.62, 0.34) * uBlastLook.z * 0.5 / (1.0 + 70.0 * d * d) * smoothstep(1.0, 0.4, d); }

// The noise that clouds are cut from: its mean, and how much of its spread every halving of its resolution averages away.
// Measured on the volume made by noise.comp.
const float BODY = 0.613, LOST = 0.0115;
// `q` in cloud-fixed kilometres, `lod` in halvings of the 88 m that the cloud noise resolves.
Weather weatherAt(vec3 p, vec3 q, float lod) {
    // The noise also shifts the place, or the texels of the map would show as straight creases.
    vec4 n = textureLod(uCloudNoise, q / 41.0, max(0.0, lod - 2.0)), w = textureLod(uWeather, q + (n.gba - vec3(0.48, 0.48, 0.50)) * 4.0, max(0.0, lod - 3.6)); float deck = cloudDeck(), shape = mix(n.r, 0.657, deck * 0.92);
    // Air dries out over deserts, towers grow over forests, and the even decks belong to the sea.
    float rain = below.r * (below.g - 0.45), cover = saturate((w.r - (1.0 - uClouds.z) * 0.92 + 0.05 + (shape - 0.5) * 0.45 + rain * 0.42 - below.r * 0.02) / 0.62);
    float tall = saturate(w.g + (shape - 0.657) * 1.2 + rain * 0.5); if (deck > 0.0) tall = mix(tall, 0.62 + 0.28 * w.g, deck);
    cover = blastCover(p, cover); if (uBlastLook.y == 1.0) w.b *= smoothstep(0.0, 0.05, cover);   // nothing at all is left over molten ground
    return Weather(cover, tall, max(w.b * mix(0.75, 0.50, below.r), deck), mix(1.0, mix(0.72, 1.06, smoothstep(0.25, 0.70, w.g)), deck));
}
// Where the noise has to rise above to be cloud. A sheet is cloud everywhere, and thin instead of broken.
float cloudEdge(Weather w) { return 1.0 - 0.92 * mix(w.cover, 0.62 + 0.38 * w.cover, w.sheet); }
// The mean of max(0, x) over a pixel in which x varies by about `blur`, and the share of the pixel where x is above 0.
vec2 above(float x, float blur) { if (blur <= 0.0 || abs(x) >= blur) return vec2(max(x, 0.0), step(0.0, x)); float t = (x + blur) / (2.0 * blur); return vec2(blur * t * t, t); }
float cloudBlur(float lod) { return clamp(2.0 * LOST * lod, 0.0, 0.134) + clamp(0.012 * (lod - 2.0), 0.0, 0.05); }
// Optical depth that lets through as much as a pixel that is covered only in part by clouds of a certain depth.
float partly(float share, float depth) { return share >= 1.0 ? depth : -log(1.0 - share * (1.0 - exp(-depth))); }
float cloudTop(Weather w, float body) { return mix(0.20, 1.0, w.tall) * min(1.0, 1.0 + (1.0 - w.sheet) * 1.5 * (body - 0.70)); }

// Cloud optical depth looking straight through the layer, without marching: for shadows and light under the clouds.
float cloudColumn(vec3 p, float lod) {
    if (uClouds.w == 0.0) return 0.0;
    lookDown(p); vec3 q = normalize(mat3(uWorldToCloud) * p) * mix(uClouds.x, uClouds.y, 0.25); Weather w = weatherAt(p, q, lod); if (w.cover <= 0.0) return 0.0;
    vec4 n = textureLod(uCloudNoise, q / 11.3 + vec3(0.0, uCloudColor.w, 0.0), max(0.0, lod)); float body = mix(n.r * 0.75 + n.g * 0.25, BODY, w.sheet * 0.8), edge = cloudEdge(w);
    vec2 d = above(body - edge - (1.0 - edge) * 0.174, cloudBlur(lod) * (1.0 - 0.8 * w.sheet)); if (d.y <= 0.0) return 0.0;
    float depth = saturate(d.x / d.y / ((1.0 - edge) * 0.826) * 2.8) * w.cover * sqrt(w.cover) * uClouds.w * (uClouds.y - uClouds.x) * 0.6 * cloudTop(w, body); return partly(d.y, depth);
}
// Sunlight that reaches a point below the clouds. What a cloud does not throw back comes through softened, less the thicker it is.
float cloudShadow(vec3 p, float lod) {
    if (uClouds.w == 0.0) return 1.0;
    float middle = mix(uClouds.x, uClouds.y, 0.25); vec2 hit = hitSphere(p, uToSun.xyz, middle);
    if (hit.y <= 0.0 || length(p) > middle) return 1.0;
    float depth = cloudColumn(p + uToSun.xyz * min(hit.y, 60.0), lod); return exp(-depth) + (1.0 - exp(-depth)) * mix(0.16, 0.75, 1.0 / (1.0 + 0.16 * depth));
}
float cloudShadow(vec3 p) { return cloudShadow(p, 1.0); }
