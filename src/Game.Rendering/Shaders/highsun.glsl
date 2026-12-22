// The planet's own sunsets are deepened by counting extra air before a low sun (AtmosphereMedium.LowSun). Smoke high above a
// dusk landscape would fade to black by that, just when it should glow, so up there the extra is taken out again.
vec3 highSun(vec3 p, float sunset) {
    vec3 light = sunlightAt(p, 3.0); if (sunset <= 0.0 || !hasAir()) return light;
    float r = length(p), s = min(1.0, uCenter.w / r), above = dot(p, uToSun.xyz) / r + sqrt(1.0 - s * s);
    float extra = sunset * exp(-max(0.0, above) / 0.13) * smoothstep(2.0, 12.0, r - uCenter.w); return pow(max(light, vec3(1e-6)), vec3(1.0 / (1.0 + extra)));
}
