// Shared by everything universe events draw.
// Colour of hot rock. Brightness follows Planck's law with the contrast roughly halved, as eyes that adapt would have it:
// 1900 K reads as bright orange by day and 1100 K still shows at night.
vec3 blackbody(float kelvin) {
    float t = kelvin / 1000.0; if (t < 0.6) return vec3(0.0);
    return min(exp(vec3(-13.9, -16.0, -18.8) / t + vec3(7.5, 7.75, 7.7)) * smoothstep(0.6, 0.9, t), vec3(60.0));
}
// The same for ground that fills the view, where eyes have settled on it: less bright, and the redder for that.
vec3 embers(float kelvin) { return blackbody(kelvin) * vec3(0.46, 0.27, 0.13); }
