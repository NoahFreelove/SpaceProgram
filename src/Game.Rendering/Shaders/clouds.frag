#include "body.glsl"
// Raymarched cloud layer at reduced resolution. Output is premultiplied light and what passes through;
// the second target holds the distance used to sort it against craft and mountains.
in vec2 vUv;
layout(location = 0) out vec4 oCloud;
layout(location = 1) out float oDistance;
uniform float uSolid;

float thickness() { return uClouds.y - uClouds.x; }

float density(vec3 p, float lod, bool cheap) {
    float r = length(p), h = (r - uClouds.x) / thickness(); if (h <= 0.0 || h >= 1.0) return 0.0;
    vec3 q = mat3(uWorldToCloud) * p; vec2 w = textureLod(uWeather, q, max(0.0, lod - 4.0)).rg;
    float shape = cloudShape(q, max(0.0, lod - 2.0));
    float cover = blastCover(p, cloudCover(w.r, shape)); if (cover <= 0.0) return 0.0;
    // Flat bases, billowing tops; taller where cover is heavy.
    float top = mix(0.22, 1.0, saturate(shape * 1.5 - 0.45 + (w.g - 0.45) * 0.6)), profile = smoothstep(0.0, 0.10, h) * smoothstep(top, top * 0.35, h);
    vec4 n = textureLod(uCloudNoise, q / 11.3 + vec3(0.0, uCloudColor.w, 0.0), lod); float body = mix(n.r * 0.75 + n.g * 0.25, 0.62, cloudDeck() * 0.8);
    float d = remap(body * profile, 1.0 - cover * 0.92, 1.0, 0.0, 1.0); if (d <= 0.0) return 0.0;
    if (!cheap && lod < 3.5) { vec4 e = textureLod(uCloudNoise, q.zxy / 2.3 - uCloudColor.w * 3.0, lod + 2.0); d = saturate(d - (1.0 - d) * mix(1.0 - e.g, e.b, saturate(h * 3.0)) * 0.42 * (1.0 - lod / 3.5)); }
    return saturate(d * 1.9) * cover * cover;
}

float hg(float c, float g) { return 0.25 * (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * c, 1.5); }

void main() {
    vec3 d = viewRay(vUv), origin = -uCenter.xyz; oCloud = vec4(0.0, 0.0, 0.0, 1.0); oDistance = 0.0;
    float r = length(origin); vec2 outer = hitSphere(origin, d, uClouds.y), inner = hitSphere(origin, d, uClouds.x), ground = hitSphere(origin, d, uSolid);
    if (outer.y <= 0.0 || outer.x > outer.y) return;
    bool blocked = ground.y >= ground.x && ground.x > 0.0, crosses = inner.y >= inner.x; float from, to;
    if (r < uClouds.x) { if (blocked) return; from = inner.y; to = outer.y; }
    else { from = max(0.0, outer.x); to = crosses && inner.x > 0.0 ? inner.x : outer.y; }
    to = min(to, from + 90.0); if (to <= from) return;

    int steps = int(clamp((to - from) / (thickness() / 26.0), 14.0, uQuality.z)); float dt = (to - from) / float(steps);
    // A 4x4 ordered start offset that the upsampling filter averages away exactly.
    ivec2 px = ivec2(gl_FragCoord.xy) & 3; int bayer[16] = int[16](0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5); float jitter = (float(bayer[px.y * 4 + px.x]) + 0.5) / 16.0;
    float cosSun = dot(d, uToSun.xyz), phase0 = mix(hg(cosSun, 0.78), hg(cosSun, -0.25), 0.35), phase1 = mix(hg(cosSun, 0.42), hg(cosSun, -0.1), 0.35);
    float through = 1.0, weighted = 0.0, weight = 0.0; vec3 light = vec3(0.0), sun = vec3(0.0), sky = vec3(0.0); bool lit = false;
    float km = from + dt * jitter;
    for (int i = 0; i < steps && through > 0.012; i++, km += dt) {
        vec3 p = origin + d * km; float lod = max(0.0, log2(km * uQuality.w * 2.0 / 0.088)), rho = density(p, lod, false); if (rho <= 0.0) continue;
        float pr = length(p), mu = dot(p, uToSun.xyz) / pr, h = (pr - uClouds.x) / thickness();
        if (!lit || (i & 3) == 0) { sun = sunlightAt(p, 3.0); sky = skyIrradiance(mu) * mix(0.015, 1.0, eclipse(p)); lit = true; }
        float shade = 0.0, stride = thickness() * 0.05, reach = 0.0;
        for (int j = 0; j < 5; j++) { reach += stride; shade += density(p + uToSun.xyz * (reach - stride * 0.5), lod + 0.5, j > 1) * stride; stride *= 1.8; }
        float tau = shade * uClouds.w, extinct = rho * uClouds.w;
        // Successive orders of scattering, each dimmer, softer and deeper reaching.
        vec3 direct = sun * (phase0 * exp(-tau) + phase1 * 0.75 * exp(-tau * 0.28) + 0.25 * 0.62 * exp(-tau * 0.07)) * 1.75 * (1.0 - 0.6 * exp(-extinct * 0.9 - 0.25));
        vec3 bounce = uGround.rgb * (sun * max(0.0, mu) + sky) * 0.35 * (1.0 - h), tint = uCloudColor.rgb * mix(0.72, 1.06, smoothstep(0.25, 0.70, textureLod(uWeather, mat3(uWorldToCloud) * p, max(0.0, lod - 4.0)).g)), source = (direct + (sky * mix(0.45, 1.0, h) + uAmbient.rgb) * 0.8 + bounce) * tint + blastGlow(p) / max(uLight.rgb, vec3(1e-3));
        float pass = exp(-extinct * dt); light += through * source * (1.0 - pass); weighted += through * (1.0 - pass) * km; weight += through * (1.0 - pass); through *= pass;
    }
    if (weight <= 0.0) return;
    float middle = weighted / weight, alpha = 1.0 - (through < 0.012 ? 0.0 : through); Haze haze = airTo(d, middle, 8);
    // Distant layers melt into the horizon instead of ending in a line.
    float fade = r < uClouds.x ? smoothstep(150.0, 60.0, middle) : 1.0;
    oCloud = vec4((light * uLight.rgb * haze.through + haze.light * alpha) * fade, 1.0 - alpha * fade); oDistance = middle;
}
