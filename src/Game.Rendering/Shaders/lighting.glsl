layout(binding = 4) uniform sampler2DShadow uShadowMap;
layout(binding = 5) uniform sampler2D uShadowDepth;
layout(binding = 6) uniform samplerCube uEnvironment;

// Sun shadow of vessels and structures. Penumbra widens with distance from the caster.
// `box`: texels, metres covered, enabled, depth range in metres. `sun`: its angular radius.
float shadowIn(sampler2DShadow map, sampler2D plain, mat4 place, vec4 box, float sun, vec3 camRelative, vec3 normal) {
    if (box.z == 0.0) return 1.0;
    float texel = box.y / box.x;
    vec3 p = (place * vec4(camRelative + normal * texel * 1.6, 1.0)).xyz;
    if (any(lessThan(p.xy, vec2(0.0))) || any(greaterThan(p.xy, vec2(1.0)))) return 1.0;
    float deep = p.z; p.z = clamp(p.z, 0.0, 1.0);   // ground beyond the casters is still shadowed by them
    float spin = gradientNoise(gl_FragCoord.xy) * 2.0 * PI, reach = clamp(6.0 / box.y, 2.0 / box.x, 0.02), blocker = 0.0, found = 0.0;
    for (int i = 0; i < 8; i++) {
        float r = sqrt((float(i) + 0.5) / 8.0), a = float(i) * 2.39996 + spin; vec2 at = p.xy + vec2(cos(a), sin(a)) * r * reach;
        float z = textureLod(plain, at, 0.0).r; if (z < p.z - 1e-5) { blocker += z; found++; }
    }
    if (found == 0.0) return 1.0;
    float gap = (deep - blocker / found) * box.w, radius = clamp(gap * max(sun, 0.004) / box.y, 1.1 / box.x, reach), sum = 0.0;
    for (int i = 0; i < 16; i++) {
        float r = sqrt((float(i) + 0.5) / 16.0), a = float(i) * 2.39996 + spin;
        sum += textureLod(map, vec3(p.xy + vec2(cos(a), sin(a)) * r * radius, p.z - 1e-5), 0.0);
    }
    return sum / 16.0;
}
#ifdef TWIN
layout(binding = 7) uniform sampler2DShadow uShadowMap2;
layout(binding = 24) uniform sampler2D uShadowDepth2;
float craftShadow(vec3 camRelative, vec3 normal) {
    return sunTurn == 0 ? shadowIn(uShadowMap, uShadowDepth, uShadowMatrix, uShadow, uSun.w, camRelative, normal) : shadowIn(uShadowMap2, uShadowDepth2, uShadowMatrix2, uShadow2, uSun2.w, camRelative, normal);
}
#else
float craftShadow(vec3 camRelative, vec3 normal) { return shadowIn(uShadowMap, uShadowDepth, uShadowMatrix, uShadow, uSun.w, camRelative, normal); }
#endif

float ggx(float nh, float alpha) { float a = alpha * alpha, d = nh * nh * (a - 1.0) + 1.0; return a / (PI * d * d); }
float smithInverse(float nl, float nv, float alpha) { float a = alpha * alpha; return 0.5 / max(1e-5, nl * sqrt(nv * nv * (1.0 - a) + a) + nv * sqrt(nl * nl * (1.0 - a) + a)); }
vec3 fresnel(vec3 f0, float vh) { return f0 + (1.0 - f0) * pow(1.0 - saturate(vh), 5.0); }
// Reflected radiance for one light of unit "white matte surface" strength.
vec3 specular(vec3 n, vec3 v, vec3 l, vec3 f0, float roughness) {
    vec3 h = normalize(v + l); float nl = saturate(dot(n, l)), nv = max(1e-3, dot(n, v)), alpha = max(0.002, roughness * roughness);
    return PI * nl * ggx(saturate(dot(n, h)), alpha) * smithInverse(nl, nv, alpha) * fresnel(f0, dot(v, h));
}
vec3 environmentDiffuse(vec3 n) { return textureLod(uEnvironment, n, float(textureQueryLevels(uEnvironment)) - 2.0).rgb; }
vec3 environmentSpecular(vec3 r, float roughness) { return textureLod(uEnvironment, r, sqrt(roughness) * (float(textureQueryLevels(uEnvironment)) - 2.2)).rgb; }

void pointLights(vec3 camRelative, vec3 n, vec3 v, vec3 albedo, vec3 f0, float roughness, inout vec3 light) {
    for (int i = 0; i < min(uCounts.x, MAX_LIGHTS); i++) {
        vec3 to = uLightPosition[i].xyz - camRelative; float d2 = dot(to, to), radius = uLightPosition[i].w; if (d2 > radius * radius) continue;
        float d = sqrt(d2), window = saturate(1.0 - d2 * d2 / (radius * radius * radius * radius)); vec3 l = to / max(d, 1e-3);
        vec3 e = uLightColor[i].rgb * window * window / (1.0 + d2 * 25.0 / (radius * radius)); if (uCounts.y == i + 1) e *= craftShadow(camRelative, n);
        light += e * (albedo * saturate(dot(n, l) * 0.85 + 0.15) + specular(n, v, l, f0, max(roughness, 0.25)));
    }
}
