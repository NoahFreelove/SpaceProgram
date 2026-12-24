#include "body.glsl"
// Raymarched cloud layer at reduced resolution, with a sheet of cirrus high above it. Output is premultiplied
// light and what passes through; the second target holds the distance used to sort it against craft and mountains.
in vec2 vUv;
layout(location = 0) out vec4 oCloud;
layout(location = 1) out float oDistance;
uniform float uSolid;
uniform int uPattern;   // side of the ordered pattern that the filter averages away

float thickness() { return uClouds.y - uClouds.x; }

// Extinction per km; the optical depth, from base to top, of the cloud that the point lies in; and how far up in it, 1 at its highest tops.
struct Cloud { float extinct, depth, up, tint; };
const Cloud CLEAR = Cloud(0.0, 0.0, 0.0, 1.0);
// `lod` may be negative close up, where only the finer noises have anything left to show.
Cloud cloudAt(vec3 p, float lod, bool cheap) {
    float r = length(p), h = (r - uClouds.x) / thickness(); if (h <= 0.0 || h >= 1.0) return CLEAR;
    vec3 q = mat3(uWorldToCloud) * p; Weather w = weatherAt(p, q, max(0.0, lod)); float highest = mix(0.20, 1.0, w.tall); if (w.cover <= 0.0 || h > highest) return CLEAR;
    vec4 n = textureLod(uCloudNoise, q / 11.3 + vec3(0.0, uCloudColor.w, 0.0), max(0.0, lod)); float body = mix(n.r * 0.75 + n.g * 0.25, BODY, w.sheet * 0.8);
    // Flat bases, billowing tops; fair-weather puffs stay low, heavy cover towers.
    float top = cloudTop(w, body), profile = smoothstep(0.0, 0.07, h) * smoothstep(top, top * 0.45, h); if (profile <= 0.0) return CLEAR;
    float edge = cloudEdge(w), blur = cloudBlur(lod) * (1.0 - 0.8 * w.sheet), bite = 0.5; if (body * profile - edge + blur <= 0.0) return CLEAR;
    if (!cheap && lod < 2.2) {
        // Billows on top, wisps below. Further away these average out to the half they take of the edges.
        vec4 e = textureLod(uCloudNoise, q.zxy / 2.3 - uCloudColor.w * 3.0, max(0.0, lod + 2.3)); float billow = saturate(h * 3.0); bite = mix(1.0 - e.g, e.b, billow);
        if (lod < 0.5) { vec4 f = textureLod(uCloudNoise, q.yzx / 0.53 + uCloudColor.w * 7.0, max(0.0, lod + 4.4)); bite += mix(0.5 - f.g, f.b - 0.45, billow) * 0.45 * smoothstep(0.5, -1.0, lod); }
    }
    float eaten = 0.42 * bite / (1.0 + 0.42 * bite); vec2 d = above(body * profile - edge - (1.0 - edge) * eaten, blur); if (d.y <= 0.0) return CLEAR;
    float inside = saturate(d.x / d.y / ((1.0 - edge) * (1.0 - eaten)) * 2.8) * w.cover * sqrt(w.cover) * uClouds.w, km = thickness() * 0.6 * top, depth = inside * km;
    // Undersides bulge: darker where more cloud hangs above.
    float hang = 1.0 - 2.2 * (n.r - 0.657) * smoothstep(0.45, 0.0, h);
    return Cloud(d.y >= 1.0 ? inside : partly(d.y, depth) / km, depth, h / highest, w.tint * hang);
}

#ifdef TWIN
vec3 lesser2 = lesser();   // the second sun beside the first
#endif
// Light that has not come from the sun: a moon overhead and the stars. Everything in here is counted in sunlight, and multiplied by it at the end.
vec3 atNight(vec3 up, float moon, float stars) { return (moonOn(up, up) * moon + uAmbient.rgb * stars) / max(uLight.rgb, vec3(1e-3)); }
float hg(float c, float g) { return 0.25 * (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * c, 1.5); }

// Ice crystals drawn out into streaks by the high winds, thin enough to need no marching.
vec4 cirrus(vec3 origin, vec3 d, bool blocked, float r, out float km) {
    float height = (uClouds.x - uCenter.w) * 2.1, shell = uCenter.w + height; vec2 hit = hitSphere(origin, d, shell); km = r < shell ? hit.y : hit.x;
    if (cloudDeck() > 0.0 || uClouds.x - uCenter.w > 12.0 || hit.y < hit.x || km <= 0.0 || r < shell && blocked) return vec4(0.0);
    vec3 p = origin + d * km, q = mat3(uWorldToCloud) * p; float lod = max(0.0, log2(km * uQuality.w * 2.0 / 0.30)), slant = abs(dot(d, p)) / shell;
    vec3 bend = sin(q.yzx * 0.043 + 1.7) * 5.0 + sin(q.zxy * 0.11 + 0.6) * 1.8, at = q + bend; float region = textureLod(uWeather, q + bend, max(0.0, lod - 2.8)).a;
    float sheet = textureLod(uCloudNoise, at * vec3(1.0, 1.5, 1.0) / 71.0, max(0.0, lod - 0.8)).a - 0.5, fibre = textureLod(uCloudNoise, (at + sheet * 12.0) * vec3(1.0, 4.0, 1.0) / 43.0, lod).a - 0.5, hair = textureLod(uCloudNoise, (at + sheet * 9.0) * vec3(1.0, 6.0, 1.0) / 17.0, lod + 1.4).a - 0.5;
    // Where there is much of it, it closes into a milky veil; the rest is combed into fibres.
    float much = region + sheet * 0.7 - 0.12, amount = smoothstep(0.0, 1.1, much) * max(0.0, 1.0 + (fibre * 1.9 + hair * 1.6) * mix(1.0, 0.35, saturate(much))); amount *= smoothstep(170.0, 70.0, r < shell ? km : 0.0); if (uBlastLook.y == 1.0) amount *= smoothstep(0.0, 25.0, length(p - uBlast.xyz) - uBlast.w); if (amount <= 0.002) return vec4(0.0);
    float alpha = 1.0 - exp(-amount * 0.52 / max(0.38, slant)), mu = dot(p, uToSun.xyz) / shell, cosSun = dot(d, uToSun.xyz);
    vec3 light = sunlightAt(p, 3.0) * (mix(hg(cosSun, 0.68), 0.25, 0.55) * 1.7) + skyIrradiance(mu) * 0.55 * eclipse(p);
#ifdef TWIN
    turnTo(1); light += (sunlightAt(p, 3.0) * (mix(hg(dot(d, uToSun.xyz), 0.68), 0.25, 0.55) * 1.7) + skyIrradiance(dot(p, uToSun.xyz) / shell) * 0.55 * eclipse(p)) * lesser2; turnTo(0);
#endif
    light += atNight(p / shell, 0.7, 0.8); Haze haze = airTo(d, km, 6, 1.0);
    return vec4(light * uLight.rgb * uCloudColor.rgb * haze.through * alpha + haze.light * alpha, alpha);
}

// The current sun and its sky over one place in the clouds, looked up afresh every few steps.
struct Over { vec3 sun, sky; };
Over overhead(vec3 p, float mu) { return Over(sunlightAt(p, 3.0), skyIrradiance(mu) * mix(0.015, 1.0, eclipse(p))); }
// How the droplets throw it on: forward first, then evenly after many turns.
vec2 phases(vec3 d) { float cosSun = dot(d, uToSun.xyz); return vec2(mix(hg(cosSun, 0.78), hg(cosSun, -0.25), 0.35), mix(hg(cosSun, 0.42), hg(cosSun, -0.1), 0.35)); }
// How much of what a cloud scatters within finds its way out again. A thin one has too little in it to throw much back, and little gets
// out of the hollows between towers.
float outward(Cloud c) { return 1.2 * c.depth / (c.depth + 10.0) * mix(0.56, 1.0, smoothstep(0.15, 0.85, c.up)); }
vec3 throughCloud(vec3 p, float pr, float h, float mu, Cloud c, float lod, int taps, float out_, vec2 phase, Over o) {
    // Towards the sun as far as the top of the layer, which is a long way when it stands low.
    float tau = 0.0, reach = clamp((uClouds.y - pr) / max(mu, 0.08), 1.2, 16.0), begin = 0.0;
    for (int j = 0; j < min(taps, 4); j++) { float end = reach * pow(float(j + 1) / float(taps), 2.4); tau += cloudAt(p + uToSun.xyz * (begin + end) * 0.5, lod + 0.7, j > 1).extinct * (end - begin); begin = end; }
    // Successive orders of scattering, each dimmer, softer and deeper reaching.
    vec3 direct = o.sun * (phase.x * exp(-tau) + (phase.y * 0.75 * exp(-tau * 0.30) + 0.25 * 0.62 * exp(-tau * 0.08)) * out_) * 2.05;
    vec3 bounce = uGround.rgb * (o.sun * max(0.0, mu) + o.sky) * 0.35 * (1.0 - h);
    return direct + o.sky * mix(mix(0.72, 0.34, saturate(c.depth / 45.0)), 1.0, h) * 0.8 * mix(0.35, 1.0, out_) + bounce;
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
        // Long strides through clear air; on meeting a cloud, back up one and walk through it. Seen from orbit steps need not be shorter than a pixel.
        int budget = clamp(uSteps, 8, 64), taps = uQuality.z < 24.0 ? 3 : 4; float across = log2(max(from, 0.05) * uQuality.w * 2.0 / 0.088), least = thickness() / mix(46.0, 26.0, smoothstep(0.5, 3.0, across)), grow = 4.0 / float(budget), even = (to - from) / (float(budget) * 1.6);
        // From within the layer the way is long, but what lies near needs short steps: they grow with the distance, and
        // those far off make up for it, or the steps would run out before the end.
        float most = max(least, even * (1.0 + 0.6 * saturate(1.0 - from * grow / even))), walk = clamp(from * grow, least, most);
        ivec2 px = ivec2(gl_FragCoord.xy) % uPattern; int bayer[16] = int[16](0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5); float jitter = (float(bayer[px.y * 4 + px.x]) * float(uPattern * uPattern) / 16.0 + 0.5) / float(uPattern * uPattern);
        float km = from + walk * jitter; vec2 phase = phases(d); Over over = Over(vec3(0.0), vec3(0.0)); int lit = 0, empty = 9; bool strode = false;
#ifdef TWIN
        turnTo(1); vec2 phase2 = phases(d); turnTo(0); Over over2 = over;
#endif
        for (int i = 0; i < min(budget * 2, 128) && km < to && through > 0.012; i++) {
            vec3 p = origin + d * km; float lod = log2(max(km, 0.05) * uQuality.w * 2.0 / 0.088); walk = clamp(km * grow, least, most);
            if (empty > 5) { lookDown(p); if (weatherAt(p, mat3(uWorldToCloud) * p, max(0.0, lod)).cover <= 0.0) { km += walk * 3.0; strode = true; continue; } empty = 0; if (strode) { strode = false; km -= walk * 2.0; continue; } }
            Cloud c = cloudAt(p, lod, false); if (c.extinct <= 0.0) { empty++; km += walk; continue; } empty = 0;
            float pr = length(p), mu = dot(p, uToSun.xyz) / pr, h = (pr - uClouds.x) / thickness();
            bool look = (lit++ & 3) == 0; if (look) over = overhead(p, mu);
            float out_ = outward(c); vec3 source = throughCloud(p, pr, h, mu, c, lod, taps, out_, phase, over);
#ifdef TWIN
            turnTo(1); mu = dot(p, uToSun.xyz) / pr; if (look) over2 = overhead(p, mu); source += throughCloud(p, pr, h, mu, c, lod, taps, out_, phase2, over2) * lesser2; turnTo(0);
#endif
            source = (source + atNight(p / pr, mix(0.30, 0.85, h), 0.8 * mix(0.35, 1.0, out_))) * uCloudColor.rgb * c.tint + blastGlow(p) / max(uLight.rgb, vec3(1e-3));
            float pass = exp(-c.extinct * walk); light += through * source * (1.0 - pass); weighted += through * (1.0 - pass) * km; weight += through * (1.0 - pass); through *= pass; km += walk;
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
