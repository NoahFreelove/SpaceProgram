#include "body.glsl"
#include "events.glsl"
// The minutes after an impact as a function of time alone: fireball, rising cloud and stem, ground surge, the cone
// of ejecta and the thin shell of fog the blast wave squeezes out of moist air. Kilometres; drawn at half size.
in vec2 vUv;
out vec4 oColor;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 2) uniform sampler3D uGroundNoise;
uniform vec4 uSpot;    // camera -> ground zero; w = seconds since the strike
uniform vec4 uZenith;      // w = 1 in air, 0 without
uniform vec4 uAlong;   // the way the rock was going; w = seed
uniform vec4 uSize;    // fireball radius, height the cloud has reached, crater radius, blast front radius
uniform vec4 uState;   // core kelvin, dust left 0..1, fastest ejecta km/s, gravity km/s2
uniform vec4 uBound;   // sphere holding all of it, relative to ground zero along up: height, radius; fog of the blast 0..1, width of the cap
uniform vec3 uTint;
uniform float uSunset;
#include "highsun.glsl"

struct Sample { float dust; float heat; };

Sample at(vec3 p, float lod) {
    float Rf = uSize.x, z = dot(p, uZenith.xyz), top = uSize.y, seed = uAlong.w; vec3 flat_ = p - uZenith.xyz * z;
    float x = length(flat_), age = uSpot.w; Sample s = Sample(0.0, 0.0);
    if (uZenith.w > 0.0 && z > -0.3) {
        // The cap is a vortex ring: what rises in the middle rolls out and down its sides, and its noise goes with it.
        float cap = uBound.w; vec3 c = p - uZenith.xyz * top; vec2 q = vec2(x / cap, (z - top) / (cap * 0.52));
        float body = 1.0 - length(q - vec2(0.0, 0.10 * (1.0 - q.x * q.x)));
        float roll = age * 0.16 / max(0.4, cap), swing = atan(q.y, q.x - 0.55);
        vec3 turned = c / cap * 0.62 + uZenith.xyz * (0.10 * sin(swing + roll) - roll * 0.05) + seed;
        float stemWide = Rf * mix(0.62, 0.30, smoothstep(0.0, 0.35 * top, z)) * (1.0 + 0.7 * smoothstep(top * 0.55, top, z)), stem = z < top
            ? 1.0 - x / stemWide : -1.0;
        float surgeOut = Rf * (0.8 + 3.0 * (1.0 - exp(-age / 28.0))),
            surgeHigh = Rf * 0.30 * (1.0 - exp(-age / 6.0)) * mix(0.35, 1.0, saturate(x / surgeOut)),
            surge = 1.0 - length(vec2(max(0.0, x - surgeOut * 0.72) / (surgeOut * 0.30), max(0.0, z) / surgeHigh));
        float shape = max(body, max(stem * 0.8, surge * 0.8)); if (shape > -0.75) {
            vec3 climb = p / Rf * 0.36 - uZenith.xyz * age * 0.012 + seed; bool upper = body > stem && body > surge; vec3 where = upper ? turned : climb;
            float broad = textureLod(uCloudNoise, where, lod).r, fine = textureLod(uCloudNoise, where * 3.3 + 0.2, lod + 1.0).g, edge = shape
                + (broad - 0.52) * 1.25 + (fine - 0.5) * 0.30;
            s.dust = smoothstep(0.0, 0.30, edge) * uState.y / Rf * (upper ? 16.0 : 13.0);
            s.heat = smoothstep(-0.1, 0.75, shape + (broad - 0.55) * 0.9) * (upper ? 1.0 : smoothstep(0.0, 0.6, z / max(0.1, top)) * 0.9);
        }
    }
    // Everything thrown out at 45 degrees lies on a cone that sinks as a whole, so its foot walks outwards.
    float from = uSize.z * 0.7, out_ = x - from; if (out_ > 0.0 && age > 0.05) {
        float speed = out_ * 1.41421 / age, part = speed / uState.z; if (part < 1.0) {
            float sheet = out_ - 0.5 * uState.w * age * age, wide = 0.10 * out_ + 0.10 * uSize.z, off = (z - sheet) / wide; if (abs(off) < 3.0 && sheet > -wide) {
                vec3 dir = flat_ / x;
                float rays = textureLod(uGroundNoise, dir * 0.42 + seed, 1.0).w + 0.6 * textureLod(uGroundNoise, dir * 1.7 + vec3(part * 0.25) + seed, 0.5).w;
                float favoured = 0.75 + 0.5 * dot(dir, uAlong.xyz);
                s.dust += exp(-off * off) * favoured * smoothstep(-0.35, 0.45, rays) * smoothstep(1.0, 0.75, part) * smoothstep(0.0, 0.15,
                    part) * uSize.z / (x * wide) * 1.1 * (uZenith.w > 0.0 ? uState.y : 1.0);
            }
        }
    }
    return s;
}

void main() {
    vec3 d = viewRay(vUv), o = -uSpot.xyz;
    float z = texelFetch(uDepth, ivec2(gl_FragCoord.xy) * BURST_SCALE, 0).r, wall = z > 0.0 ? uForward.w / z / dot(d, uForward.xyz) * 0.001 : 1e9;
    vec2 span = hitSphere(o - uZenith.xyz * uBound.x, d, uBound.y); float from = max(0.0, span.x), to = min(span.y, wall); vec3 light = vec3(0.0);
    float through = 1.0, middle = 0.0, weight = 0.0;
    vec3 home = uSpot.xyz - uCenter.xyz, sun = highSun(home + uZenith.xyz * uSize.y * 0.8, uSunset), low = sunlightAt(home + uZenith.xyz * 0.2, 3.0),
        sky = skyIrradiance(dot(normalize(home), uToSun.xyz)) + uAmbient.rgb;
    float cosSun = dot(d, uToSun.xyz), forward_ = 0.75 + 0.9 * pow(saturate(cosSun), 8.0);
    if (span.x <= span.y && to > from) {
        float dt = (to - from) / float(BURST_STEPS), t = from + dt * mix(0.5, gradientNoise(gl_FragCoord.xy), DETAIL == 0 ? 0.45 : 1.0),
            lod = max(0.0, log2(max(from, 0.05) * uQuality.w * float(BURST_SCALE) / uSize.x * 0.62 * 128.0));
        for (int i = 0; i < BURST_STEPS && through > 0.015; i++, t += dt) {
            vec3 p = o + d * t; Sample s = at(p, lod); if (s.dust <= 0.0) continue;
            float shade = 0.0, reach = uSize.x * (BURST_SHADE == 3 ? 0.22 : BURST_SHADE == 2 ? 0.40 : 0.95);
            for (int j = 0; j < BURST_SHADE; j++) { shade += at(p + uToSun.xyz * reach * 0.6, lod + 1.5).dust * reach; reach *= 2.1; }
            float tau = s.dust * dt, pass = exp(-tau), high = saturate(dot(p, uZenith.xyz) / max(0.2, uSize.y));
            vec3 sunny = mix(low, sun, high) * (0.75 * exp(-shade * 0.9) + 0.35 * exp(-shade * 0.22)) * forward_;
            vec3 source = uTint * (sunny + sky * mix(0.5, 1.0, high)) * uLight.rgb;
            if (uState.x > 650.0) source += blackbody(uState.x * (0.52 + 0.50 * s.heat)) * (0.2 + 0.8 * s.heat);
            light += through * (1.0 - pass) * source; middle += through * (1.0 - pass) * t; weight += through * (1.0 - pass); through *= pass;
        }
    }
    if (weight > 0.0) { Haze haze = airTo(d, middle / weight, AIR_STEPS + 1, 1.0); light = light * haze.through + haze.light * (1.0 - through); }
    if (uBound.z > 0.0) {
        // Fog behind the blast front: two crossings of a thin shell, brightest where it is seen edge-on.
        float S = uSize.w; vec2 hit = hitSphere(o, d, S);
        if (hit.x <= hit.y) for (int k = 0; k < 2; k++) {
            float t = k == 0 ? hit.x : hit.y; if (t <= 0.0 || t > wall) continue; vec3 p = o + d * t; float high = dot(p, uZenith.xyz); if (high < -0.4) continue;
            float moist = exp(-max(0.0, high) / 2.2) * smoothstep(-0.05, 0.05, textureLod(uGroundNoise, vec3(high * 0.12, normalize(p).xz * 0.7), 0.0).w + 0.12);
            float veil = 1.0 - exp(-uBound.z * moist * 0.16 / max(0.05, abs(dot(p / S, d)))); if (k == 1 && t > middle / max(weight, 1e-6)) veil *= through;
            Haze haze = airTo(d, t, AIR_STEPS, 1.0); light = mix(light, (vec3(0.92) * (low * 0.8 + sky) * uLight.rgb) * haze.through + haze.light, veil); through *= 1.0 - veil;
        }
    }
    if (through > 0.998) discard;
    oColor = vec4(min(light, vec3(300.0)), 1.0 - through);
}
