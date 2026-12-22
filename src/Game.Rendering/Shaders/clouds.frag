#include "body.glsl"
// Raymarched cloud layer at reduced resolution, with a sheet of cirrus high above it. Output is premultiplied
// light and what passes through; the second target holds the distance used to sort it against craft and mountains.
in vec2 vUv;
layout(location = 0) out vec4 oCloud;
layout(location = 1) out float oDistance;
uniform float uSolid;
uniform int uPattern;   // side of the ordered pattern that the filter averages away

float thickness() { return uClouds.y - uClouds.x; }

// Local cover, 0 in clear air; `q` in cloud-fixed kilometres. Also gives how tall clouds grow here.
float coverAt(vec3 q, float lod, out float tall) {
    vec2 w = textureLod(uWeather, q, max(0.0, lod - 4.0)).rg; float shape = cloudShape(q, max(0.0, lod - 2.0));
    tall = saturate(shape * 1.5 - 0.45 + (w.g - 0.45) * 1.1); return cloudCover(w.r, shape);
}
// `lod` may be negative close up, where only the finer noises have anything left to show.
float density(vec3 p, float lod, bool cheap) {
    float r = length(p), h = (r - uClouds.x) / thickness(); if (h <= 0.0 || h >= 1.0) return 0.0;
    vec3 q = mat3(uWorldToCloud) * p; float tall, cover = blastCover(p, coverAt(q, max(0.0, lod), tall)); if (cover <= 0.0) return 0.0;
    // Flat bases, billowing tops; fair-weather puffs stay low, heavy cover towers.
    float top = mix(0.20, 1.0, tall), profile = smoothstep(0.0, 0.07, h) * smoothstep(top, top * 0.45, h); if (profile <= 0.0) return 0.0;
    vec4 n = textureLod(uCloudNoise, q / 11.3 + vec3(0.0, uCloudColor.w, 0.0), max(0.0, lod)); float deck = cloudDeck(), body = mix(n.r * 0.75 + n.g * 0.25, 0.62, deck * 0.8);
    float d = remap(body * profile, 1.0 - cover * 0.92, 1.0, 0.0, 1.0); if (d <= 0.0) return 0.0;
    if (!cheap && lod < 3.5) {
        // Billows on top, wisps below.
        vec4 e = textureLod(uCloudNoise, q.zxy / 2.3 - uCloudColor.w * 3.0, max(0.0, lod + 2.3)); float billow = saturate(h * 3.0), bite = mix(1.0 - e.g, e.b, billow);
        if (lod < 0.5) { vec4 f = textureLod(uCloudNoise, q.yzx / 0.53 + uCloudColor.w * 7.0, max(0.0, lod + 4.4)); bite += mix(0.5 - f.g, f.b - 0.45, billow) * 0.45 * smoothstep(0.5, -1.0, lod); }
        d = saturate(d - (1.0 - d) * bite * 0.42 * (1.0 - max(0.0, lod) / 3.5));
    }
    // Far away a pixel spans whole puffs, and their edges average out.
    float far = smoothstep(1.5, 5.0, lod); return saturate(d * mix(2.8, 1.9, max(deck, far))) * cover * mix(sqrt(cover), cover, max(deck, far));
}

float hg(float c, float g) { return 0.25 * (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * c, 1.5); }

// Ice crystals drawn out into streaks by the high winds, thin enough to need no marching.
vec4 cirrus(vec3 origin, vec3 d, bool blocked, float r, out float km) {
    float height = (uClouds.x - uCenter.w) * 2.1, shell = uCenter.w + height; vec2 hit = hitSphere(origin, d, shell); km = r < shell ? hit.y : hit.x;
    if (cloudDeck() > 0.0 || uClouds.x - uCenter.w > 12.0 || hit.y < hit.x || km <= 0.0 || r < shell && blocked) return vec4(0.0);
    vec3 p = origin + d * km, q = mat3(uWorldToCloud) * p; float lod = max(0.0, log2(km * uQuality.w * 2.0 / 0.30)), slant = abs(dot(d, p)) / shell;
    vec3 bend = textureLod(uCloudNoise, q / 390.0, max(0.0, lod - 3.0) + 3.0).rga - 0.5, at = q + bend * 30.0; float region = textureLod(uCloudNoise, q.yzx / 1500.0 + 0.4, 1.0).a * 0.7 + textureLod(uWeather, normalize(q.zyx), max(0.0, lod - 4.0)).g * 0.3;
    float sheet = textureLod(uCloudNoise, at * vec3(1.0, 3.0, 1.0) / 170.0, max(0.0, lod - 1.5)).a, fibre = textureLod(uCloudNoise, at * vec3(1.0, 9.0, 1.0) / 74.0, max(0.0, lod - 0.5)).a, hair = textureLod(uCloudNoise, (at + bend.zxy * 9.0) * vec3(1.0, 11.0, 1.0) / 23.0, lod + 1.0).a;
    float amount = smoothstep(0.50, 0.74, region + (sheet - 0.5) * 0.5) * smoothstep(0.42, 0.78, sheet * 0.4 + fibre * 0.4 + hair * 0.25); amount *= smoothstep(170.0, 70.0, r < shell ? km : 0.0); if (amount <= 0.002) return vec4(0.0);
    float alpha = 1.0 - exp(-amount * 0.45 / max(0.30, slant)), mu = dot(p, uToSun.xyz) / shell, cosSun = dot(d, uToSun.xyz);
    vec3 light = sunlightAt(p, 3.0) * (mix(hg(cosSun, 0.80), 0.25, 0.55) * 1.9) + skyIrradiance(mu) * 0.55 * eclipse(p) + uAmbient.rgb * 0.4 + moonOn(p / shell, p / shell) * 0.4; Haze haze = airTo(d, km, 6, 1.0);
    return vec4(light * uLight.rgb * uCloudColor.rgb * haze.through * alpha + haze.light * alpha, alpha);
}

uniform int uCirrus;
uniform int uSteps;
void main() {
    vec3 d = viewRay(vUv), origin = -uCenter.xyz; oCloud = vec4(0.0, 0.0, 0.0, 1.0); oDistance = 0.0;
    float r = length(origin); vec2 outer = hitSphere(origin, d, uClouds.y), inner = hitSphere(origin, d, uClouds.x), ground = hitSphere(origin, d, uSolid);
    bool blocked = ground.y >= ground.x && ground.x > 0.0, crosses = inner.y >= inner.x; float from = 0.0, to = 0.0;
    if (outer.y > 0.0 && outer.x <= outer.y) {
        if (r < uClouds.x) { if (!blocked) { from = inner.y; to = outer.y; } }
        else { from = max(0.0, outer.x); to = crosses && inner.x > 0.0 ? inner.x : outer.y; }
        to = min(to, from + 90.0);
    }
    float through = 1.0, weighted = 0.0, weight = 0.0; vec3 light = vec3(0.0);
    if (to > from) {
        // Long strides through clear air; on meeting a cloud, back up one and walk through it.
        int budget = clamp(uSteps, 8, 64); float walk = max(thickness() / 46.0, (to - from) / (float(budget) * 1.6)), stride = max(walk * 3.0, (to - from) / (float(budget) * 0.8));
        ivec2 px = ivec2(gl_FragCoord.xy) % uPattern; int bayer[16] = int[16](0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5); float jitter = (float(bayer[px.y * 4 + px.x]) * float(uPattern * uPattern) / 16.0 + 0.5) / float(uPattern * uPattern);
        float cosSun = dot(d, uToSun.xyz), phase0 = mix(hg(cosSun, 0.78), hg(cosSun, -0.25), 0.35), phase1 = mix(hg(cosSun, 0.42), hg(cosSun, -0.1), 0.35), km = from + walk * jitter, tall; vec3 sun = vec3(0.0), sky = vec3(0.0), tint = vec3(1.0); int lit = 0, empty = 9;
        for (int i = 0; i < min(budget * 2, 128) && km < to && through > 0.012; i++) {
            vec3 p = origin + d * km; float lod = log2(max(km, 0.05) * uQuality.w * 2.0 / 0.088);
            if (empty > 5) { if (blastCover(p, coverAt(mat3(uWorldToCloud) * p, max(0.0, lod), tall)) <= 0.0) { km += stride; continue; } empty = 0; km = max(from + walk * jitter, km - stride + walk); continue; }
            float rho = density(p, lod, false); if (rho <= 0.0) { empty++; km += walk; continue; } empty = 0;
            float pr = length(p), mu = dot(p, uToSun.xyz) / pr, h = (pr - uClouds.x) / thickness();
            if ((lit++ & 3) == 0) { sun = sunlightAt(p, 3.0); sky = skyIrradiance(mu) * mix(0.015, 1.0, eclipse(p)); tint = uCloudColor.rgb * mix(0.72, 1.06, smoothstep(0.25, 0.70, textureLod(uWeather, mat3(uWorldToCloud) * p, max(0.0, lod - 4.0)).g)); }
            float shade = 0.0, leap = thickness() * 0.035, reach = 0.0;
            for (int j = 0; j < 5; j++) { reach += leap; shade += density(p + uToSun.xyz * (reach - leap * 0.5), lod + 0.7, j > 1) * leap; leap *= 1.95; }
            float tau = shade * uClouds.w, extinct = rho * uClouds.w;
            // Successive orders of scattering, each dimmer, softer and deeper reaching.
            vec3 direct = sun * (phase0 * exp(-tau) + phase1 * 0.75 * exp(-tau * 0.28) + 0.25 * 0.62 * exp(-tau * 0.07)) * 1.75 * (1.0 - 0.6 * exp(-extinct * 0.9 - 0.25));
            vec3 bounce = uGround.rgb * (sun * max(0.0, mu) + sky) * 0.35 * (1.0 - h), source = (direct + (sky * mix(0.45, 1.0, h) + uAmbient.rgb * 0.4) * 0.8 + moonOn(p / pr, p / pr) * mix(0.10, 0.45, h) + bounce) * tint + blastGlow(p) / max(uLight.rgb, vec3(1e-3));
            float pass = exp(-extinct * walk); light += through * source * (1.0 - pass); weighted += through * (1.0 - pass) * km; weight += through * (1.0 - pass); through *= pass; km += walk;
        }
        if (weight > 0.0) {
            float middle = weighted / weight, alpha = 1.0 - (through < 0.012 ? 0.0 : through); Haze haze = airTo(d, middle, 8, 1.0);
            // Distant layers melt into the horizon instead of ending in a line.
            float fade = r < uClouds.x ? smoothstep(150.0, 60.0, middle) : 1.0;
            oCloud = vec4((light * uLight.rgb * haze.through + haze.light * alpha) * fade, 1.0 - alpha * fade); oDistance = middle;
        }
    }
    if (uCirrus == 0) return;
    float high; vec4 ice = cirrus(origin, d, blocked, r, high); if (ice.a <= 0.0) return;
    if (oDistance == 0.0 || high > oDistance) { oCloud = vec4(oCloud.rgb + ice.rgb * oCloud.a, oCloud.a * (1.0 - ice.a)); if (oDistance == 0.0) oDistance = high; }
    else { oCloud = vec4(ice.rgb + oCloud.rgb * (1.0 - ice.a), oCloud.a * (1.0 - ice.a)); }
}
