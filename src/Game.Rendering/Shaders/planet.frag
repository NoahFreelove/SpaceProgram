#include "body.glsl"
#include "lighting.glsl"
in vec3 vRelative;
in vec3 vLocal;
in vec3 vNormal;
in vec3 vDirection;
in float vHeight;
out vec4 oColor;

const int OCTAVES = 12;
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform sampler3D uCraterNoise;
uniform vec3 uDetailOrigin[OCTAVES];   // patch origin in each octave's tile, reduced in double precision
uniform vec3 uLow, uMid, uHigh, uCliff, uPole, uGlow, uShallow, uDeep;
uniform vec4 uTerrain;    // height range m, polar latitude rad, relief, synthetic heights
uniform vec4 uFeatures;   // craters, fractures, city lights, kind
uniform vec4 uOcean;      // present, level m, roughness, sea floor known
uniform vec3 uSeedOffset;
uniform float uWaveClock;

// Must match DetailBase, DetailRatio and Turns in PlanetSurface; a test compares them.
const float BASE = 7.0, RATIO = 3.1;
const mat3 TURN[3] = mat3[3](
    mat3(0.36, 0.48, -0.8, -0.8, 0.6, 0.0, 0.48, 0.64, 0.6),
    mat3(0.6, 0.0, 0.8, 0.64, 0.6, -0.48, -0.48, 0.8, 0.36),
    mat3(0.8, -0.36, 0.48, 0.6, 0.48, -0.64, 0.0, 0.8, 0.6));

struct Detail { vec3 slope; float value; float patchy; };

// Four neighbouring octaves chosen from the pixel footprint: the same visual density at
// 2 m and at 200 km, for a constant cost. Octaves shorter than `gentle` metres lose relief.
Detail detail(sampler3D volume, float footprint, float finest, float gentle) {
    Detail d = Detail(vec3(0.0), 0.0, 0.0);
    float level = max(finest, log(max(footprint, 1e-4) * 56.0 / BASE) / log(RATIO)), whole = floor(level), part = level - whole;
    for (int i = 0; i < 4; i++) {
        int k = int(whole) + i; if (k >= OCTAVES) break;
        float weight = i == 0 ? 1.0 - part : i == 3 ? part : 1.0, period = BASE * pow(RATIO, float(k));
        mat3 turn = TURN[k % 3]; vec3 at = turn * vLocal / period + uDetailOrigin[k];
        vec4 s = textureLod(volume, at, log2(footprint * 128.0 / period)); s.xyz *= smoothstep(gentle * 0.02, gentle, period);
        d.slope += weight * (transpose(turn) * s.xyz); d.value += weight * s.w; d.patchy += weight * smoothstep(-0.22, 0.26, s.w) * 0.333;
    }
    return d;
}

vec4 broad(vec3 d, float scale) { return textureLod(uGroundNoise, d * scale + uSeedOffset, 0.0); }

vec3 bend(vec3 n, vec3 slope, float strength) { slope -= n * dot(n, slope); return normalize(n - slope * strength); }

// Settlements as random lamps on nested grids. A lamp smaller than a pixel keeps its total light.
vec3 cityLights(vec3 d, float footprint, float region) {
    vec3 sum = vec3(0.0); float town = broad(d, 47.0).w + 0.45 * region, sprawl = smoothstep(-0.05, 0.75, town);
    for (int i = 0; i < 3; i++) {
        float cell = 9000.0 / pow(3.7, float(i)), radius = i == 0 ? 0.30 : 0.20; vec3 q = d * uCenter.w * 1000.0 / cell; ivec3 c = ivec3(floor(q)); vec3 h = hash3(c + ivec3(i * 77)), g = hash3(c.zxy + 911);
        vec3 centre = mix(vec3(radius), vec3(1.0 - radius), h); float away = length(fract(q) - centre), soft = max(radius, footprint / cell * 0.9), lit = step(1.0 - sprawl * (0.35 + 0.2 * float(i)), g.x);
        float blob = exp(-3.0 * away * away / (soft * soft)) * pow(radius / soft, 2.0); vec3 tint = mix(vec3(1.0, 0.50, 0.17), vec3(1.0, 0.82, 0.58), g.y * g.y);
        sum += tint * lit * blob * (0.25 + 1.6 * g.z * g.z) * sprawl;
    }
    return sum * 0.42 + vec3(1.0, 0.58, 0.25) * 0.012 * sprawl * sprawl;
}

void main() {
    vec3 d = normalize(vDirection), view = normalize(vRelative), body = normalize(vNormal);
    float metres = length(vRelative), radius = uCenter.w;
    vec3 dx = dFdx(vLocal), dy = dFdy(vLocal); float a = length(dx), b = length(dy), stretch = max(a, b) / (min(a, b) + 1e-5), footprint = pow(max(a, b), 0.8) * pow(min(a, b) + 1e-5, 0.2) * mix(1.0, 2.6, smoothstep(1.5, 14.0, stretch));
    // Seen edge-on, every bump becomes a one-pixel-high dash; real ground blends into its mean there instead.
    float calm = 1.0 / (1.0 + 0.016 * stretch * stretch), dusty = saturate(uFeatures.x * 1.6);
    float height = vHeight, range = uTerrain.x; vec3 broadSlope = vec3(0.0);
    if (uTerrain.w > 0.0) {
        // No terrain data: paint believable continents on the smooth sphere.
        float sum = 0.0, amp = 1.0, scale = 0.31;
        for (int i = 0; i < 6; i++) { vec4 s = broad(d, scale); sum += s.w * amp; broadSlope += s.xyz * amp * scale; amp *= 0.52; scale *= 2.27; }
        height = (sum * 1.25 + 0.06) * range;
    }
    float level = uOcean.x > 0.0 ? uOcean.y : -range, above = height - level;
    vec4 n1 = broad(d, 0.83), n2 = broad(d, 3.7), n3 = broad(d, 17.0);
    float latitude = asin(clamp(abs(d.y), 0.0, 1.0));
    Detail soil = detail(uGroundNoise, footprint, 0.0, mix(1.0, 160.0, dusty)); soil.slope *= calm; soil.value *= sqrt(calm); soil.patchy = mix(0.55, soil.patchy, sqrt(calm));
    // Ragged shorelines and biome edges, scaled to what a pixel can show.
    float ragged = (n3.w * 0.6 + soil.value * 0.35), share = saturate(above / max(1.0, uOcean.x > 0.0 ? range * 0.8 : range * 1.9));
    bool sea = uOcean.x > 0.0 && above + (uOcean.w > 0.0 || uTerrain.w > 0.0 ? ragged * min(footprint * 2.0, 60.0) : 0.0) < 0.4;
    if (sea) body = d;

    vec3 p = (d * (radius + max(height, uOcean.x > 0.0 ? level : height) * 0.001)); mat3 toWorld = mat3(uBodyToWorld);
    vec3 at = toWorld * p, up = toWorld * d; float sunCos = dot(up, uToSun.xyz);
    vec3 geometric = toWorld * body, sun = sunlightAt(at, 1.0), sky = skyIrradiance(sunCos) * mix(0.015, 1.0, eclipse(at)), v = -view;
    if (dot(uLight.rgb, sun) > 0.0) sun *= cloudShadow(at) * ringShadow(at);
    if (metres < 20000.0) sun *= craftShadow(vRelative, geometric);
    sun *= uLight.rgb; sky *= uLight.rgb * mix(1.0, 0.72, uClouds.w > 0.0 ? cloudColumn(at * (uClouds.x / radius), 3.0) : 0.0);
    vec3 ambient = sky + uAmbient.rgb, color;

    if (sea) {
        // Waves: slopes too small to see become roughness, which keeps the glint's width right at any distance.
        vec3 drift = vec3(uWaveClock, -uWaveClock * 0.7, uWaveClock * 0.4), slope = vec3(0.0); float seen = 0.0, total = 0.0;
        for (int k = 0; k < 5; k++) {
            float period = BASE * pow(RATIO, float(k)), amp = k == 0 ? 0.8 : k == 4 ? 0.45 : 1.0, visible = amp * exp(-footprint * 26.0 / period);
            total += amp; seen += visible; if (visible < 0.02) continue;
            mat3 turn = TURN[k % 3]; vec3 q = turn * vLocal / period + uDetailOrigin[k], move = drift / pow(RATIO, float(k) * 0.5); float lod = log2(footprint * 128.0 / period);
            vec4 s0 = textureLod(uGroundNoise, q + move, lod), s1 = textureLod(uGroundNoise, q - move.zxy + 0.37, lod);
            slope += visible * (transpose(turn) * (s0.xyz + s1.xyz));
        }
        vec3 n = toWorld * bend(body, slope, 0.017); if (dot(n, v) < 0.02) n = normalize(n + v * (0.02 - dot(n, v)));
        float rough = sqrt(sqrt(pow(uOcean.z, 4.0) + 0.020 * (1.0 - seen / total))), depth = uOcean.w > 0.0 || uTerrain.w > 0.0 ? max(0.0, -above) : 900.0;
        float clear = exp(-depth / (uTerrain.w > 0.0 ? 90.0 : 14.0)); vec3 water = mix(uDeep * (1.0 + 0.35 * n1.w), uShallow, clear);
        float nv = max(0.02, dot(n, v)), f = 0.02 + 0.98 * pow(1.0 - nv, 3.2) / 2.6;   // averaged over waves (Bruneton 2010) for a moderate sea
        vec3 mirror = reflect(view, n); mirror = normalize(mirror + up * (0.16 + max(0.0, -dot(mirror, up))));
        vec3 reflected = mix(environmentSpecular(mirror, rough), sky * vec3(0.75, 0.95, 1.15), smoothstep(4.0, 30.0, length(uCenter.xyz) - radius));
        color = water * (sun * saturate(dot(geometric, uToSun.xyz)) + ambient) * (1.0 - f) + reflected * f + sun * min(vec3(60.0), specular(n, v, uToSun.xyz, vec3(0.02), rough));
        float foam = smoothstep(0.55, 0.95, clear) * smoothstep(0.1, 0.5, soil.value + 0.25) * (uOcean.w > 0.0 ? 1.0 : 0.0) * smoothstep(60.0, 4.0, footprint);
        color = mix(color, vec3(0.75) * (sun * max(0.0, sunCos) + ambient), foam * 0.7);
        pointLights(vRelative, n, v, water, vec3(0.02), max(rough, 0.2), color);
    } else {
        float relief = uTerrain.z; vec3 n = body;
        if (uTerrain.w > 0.0) n = bend(n, broadSlope, 0.055 * relief);
        float slope = 1.0 - dot(n, d);
        n = bend(n, soil.slope, 0.030 * relief * (1.0 - 0.5 * dusty) * (hasAir() ? mix(0.3, 1.0, smoothstep(0.0, 0.40, sunCos)) : 1.0) * mix(1.0, 0.4, smoothstep(60.0, 1500.0, footprint) * (1.0 - uTerrain.w)) * mix(1.0, 1.8, smoothstep(0.02, 0.2, slope)));
        Detail pits = Detail(vec3(0.0), 0.0, 0.0);
        if (uFeatures.x > 0.0) { pits = detail(uCraterNoise, footprint, 1.0, 420.0); pits.slope *= calm; pits.value *= sqrt(calm); n = bend(n, pits.slope, 0.115 * uFeatures.x * mix(1.0, 0.6, smoothstep(60.0, 1500.0, footprint))); }

        // Climate: wet lowlands, dry uplands, bare heights, steep rock, polar ice.
        float dry = saturate(0.34 + n1.w * 1.2 + n2.w * 0.6 + (0.5 - soil.patchy) * 0.75 - 0.30 * cos(latitude * 5.2)), h = share + ragged * 0.10 + n2.w * 0.08;
        vec3 albedo = mix(uLow, uMid, smoothstep(0.28, 0.88, dry + h * 0.9)); albedo = mix(albedo, uHigh, smoothstep(0.42, 0.78, h + n3.w * 0.1));
        if (uOcean.x > 0.0) {
            // Woodland and meadow, a few hundred metres to a few kilometres across.
            vec4 n4 = broad(d, 150.0), n5 = broad(d, 610.0); float seen = smoothstep(900.0, 60.0, footprint), wet = smoothstep(0.75, 0.35, dry + h * 0.9);
            float wood = smoothstep(0.02, 0.12, n4.w + n5.w * 0.45 + soil.value * 0.12 * smoothstep(0.3, 12.0, footprint) - 0.10) * wet * seen, meadow = smoothstep(0.0, 0.35, -n4.w + n5.w * 0.6) * wet * seen;
            albedo = mix(albedo, uLow * vec3(0.34, 0.44, 0.40) * (0.7 + 0.7 * soil.patchy), wood * 0.85); albedo = mix(albedo, albedo * vec3(1.36, 1.22, 1.08), meadow * 0.7 * (1.0 - wood));
        }
        albedo = mix(albedo, uCliff, smoothstep(0.045, 0.16, slope + soil.value * 0.015));
        if (uOcean.x > 0.0) albedo = mix(mix(uMid, vec3(0.44, 0.38, 0.27), 0.65), albedo, smoothstep(2.0, 14.0, above + soil.value * 6.0 + (uTerrain.w > 0.0 ? -20.0 : 0.0)));
        float cold = latitude - uTerrain.y + ragged * 0.09 + n2.w * 0.05 + share * 0.45 * step(uTerrain.y, 1.57);
        albedo = mix(albedo, uPole, smoothstep(-0.015, 0.03, cold) * smoothstep(0.35, 0.12, slope));
        albedo *= clamp(0.72 + soil.patchy * 0.55 + soil.value * 0.35 + n3.w * 0.22 + n2.w * 0.18, 0.25, 1.5);
        albedo = mix(albedo, albedo * vec3(1.10, 0.98, 0.86), saturate(soil.value * 1.2 + n3.w)); albedo *= 1.0 + saturate(pits.value * 0.6) * 0.35 * uFeatures.x;
        vec3 emission = vec3(0.0);
        if (uFeatures.y > 0.0) {
            // Long cracks: where warped noise crosses its mean, sampled without its grit, which would cross everywhere.
            vec3 q = d + 0.010 * textureLod(uGroundNoise, d * 1.1 + uSeedOffset, 3.0).xyz + 0.0012 * textureLod(uGroundNoise, d * 5.3 + uSeedOffset, 2.5).xyz; float crack = 0.0, scale = 0.21, mean = textureLod(uGroundNoise, vec3(0.5), 7.0).w;
            for (int i = 0; i < 4; i++) {
                vec4 s = textureLod(uGroundNoise, (i % 2 == 0 ? q.zxy : q.yzx) * scale + uSeedOffset, 3.5); float steep = max(0.4, length(s.xyz - d * dot(s.xyz, d))) * scale, far = abs(s.w - mean) / steep;   // roughly radians to the crossing
                float width = max(0.0075 / (1.0 + 1.6 * float(i)), footprint / (radius * 1000.0) * 1.2); crack = max(crack, smoothstep(width, width * 0.2, far) * (1.0 - 0.17 * float(i))); scale *= 2.15;
            }
            crack *= uFeatures.y;
            if (uFeatures.w == 4.0) {
                float lively = smoothstep(0.05, 0.42, n1.w + n2.w * 0.35), vent = smoothstep(0.30, 0.50, textureLod(uGroundNoise, d * 2.3 + uSeedOffset, 2.5).w + textureLod(uGroundNoise, d * 9.0 + uSeedOffset, 1.5).w * 0.35), hot = saturate(crack * lively + vent) * uFeatures.y;
                emission = uGlow * hot * hot * (0.2 + 1.2 * soil.patchy * soil.patchy); albedo = mix(albedo, uCliff * 0.4, saturate(max(crack, vent * 2.0) * 1.2));
            } else albedo = mix(albedo, uCliff, crack * 0.85);
        }
        // A pixel holds many facets, so light fades out over a range of slopes rather than at one edge.
        vec3 normal = toWorld * n; float raw = dot(normal, uToSun.xyz), spread = mix(0.05, 0.16, dusty), nl = 0.5 * (raw + sqrt(raw * raw + spread * spread)) * smoothstep(-0.45, 0.10, raw), nv = saturate(dot(normal, v));
        // Dust without air scatters straight back, which is why a full moon looks flat and shadows
        // vanish around the point opposite the sun.
        float powder = mix(nl, 1.35 * nl / (nl + nv + 0.1), hasAir() ? 0.15 : 0.55);
        if (!hasAir()) { float opposite = acos(clamp(dot(v, uToSun.xyz), -1.0, 1.0)); powder *= 0.92 + 0.55 / (1.0 + tan(opposite * 0.5) * 14.0); }
        // Bumps must not light up ground the sun has already left.
        powder *= smoothstep(-0.03, 0.05, dot(geometric, uToSun.xyz));
        float cavity = saturate(1.0 + soil.value * 0.5);
        color = albedo * (sun * powder + ambient * cavity) + emission;
        // Sky and lit ground near the camera also reach shaded faces.
        vec3 lit = normalize(up * 0.35 - uToSun.xyz + up * sunCos); float facing = 0.35 + 0.65 * (0.5 + 0.5 * dot(normal, lit));   // it comes from ground that faces the sun
        color += albedo * (hasAir() ? uGround.rgb * 0.60 : vec3(luminance(uGround.rgb) * 0.75 + 0.05)) * sun * sqrt(saturate(sunCos)) * (1.0 - 0.7 * nl) * facing * 1.3;
        if (uFeatures.z > 0.0) {
            float night = smoothstep(0.05, -0.12, sunCos), people = smoothstep(0.02, 0.30, n2.w + n1.w * 0.6) * smoothstep(0.5, 0.1, share) * smoothstep(1.15, 0.85, latitude) * smoothstep(0.03, 0.0, cold);
            if (night * people > 0.0) {
                color += cityLights(d, footprint, n3.w) * uFeatures.z * night * people;
            }
        }
        pointLights(vRelative, normal, v, albedo, vec3(0.03), 0.8, color);
    }
    if (hasAir()) { Haze haze = airTo(view, metres * 0.001, int(uQuality.y)); color = color * haze.through + haze.light; }
    oColor = vec4(min(color, vec3(400.0)), 1.0);
}
