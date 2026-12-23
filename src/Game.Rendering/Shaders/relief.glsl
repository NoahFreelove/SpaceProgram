// Shadows and shelter of the terrain around the camera: nested square maps in one flat frame that stands on
// the planet below the camera. Curvature is part of the stored heights, so straight rays stay straight.
const int MAX_RELIEF = 5;
layout(std140, binding = 2) uniform Relief {
    vec4 uReliefU, uReliefV, uReliefZ;   // camera-relative metres (world axes) -> metres in the frame; w = offset
    vec4 uReliefLevel[MAX_RELIEF];       // centre, 1 / width, layer; finest first
    vec4 uReliefSun;                     // direction in the frame, w = tangent of the sun's radius
    ivec4 uReliefInfo;                   // levels, pixels
    vec4 uReliefSun2;                    // the same for the lesser of two suns
};
layout(binding = 17) uniform sampler2DArray uReliefHeight;
layout(binding = 18) uniform sampler2DArray uReliefLight;   // shadow top above the ground, blur of its edge in metres, share of open sky, shadow top of a second sun

// Sun and open sky, both 0..1, at a camera-relative point on or above the ground.
#ifdef TWIN
float terrainSun2 = 1.0;   // the lesser sun, as of the last call
#endif
vec2 terrainLight(vec3 rel) {
    vec3 p = vec3(dot(uReliefU.xyz, rel) + uReliefU.w, dot(uReliefV.xyz, rel) + uReliefV.w, dot(uReliefZ.xyz, rel) + uReliefZ.w); vec2 sum = vec2(0.0); float left = 1.0;
#ifdef TWIN
    float sum2 = 0.0;
#endif
    for (int i = 0; i < min(uReliefInfo.x, MAX_RELIEF); i++) {
        vec4 level = uReliefLevel[i]; vec2 off = (p.xy - level.xy) * level.z; float m = max(abs(off.x), abs(off.y)); if (m > 0.49) continue;
        vec3 at = vec3(off + 0.5, level.w); float texel = 1.0 / (level.z * float(uReliefInfo.y)), ground = textureLod(uReliefHeight, at, 0.0).r; vec3 s = textureLod(uReliefLight, at, 0.0).rgb;
        // The map and the mesh disagree a little about where the ground is; that must not switch the sun on or off.
        float over = p.z - ground; over = sign(over) * max(0.0, abs(over) - texel * 0.6);
        float sun = smoothstep(-s.y, s.y, over - s.x + s.y * 0.35), sky = over < 0.0 ? s.z * mix(1.0, 0.62, saturate(-over / 6.0) * step(texel, 6.0)) : mix(s.z, 1.0, saturate(over / (texel * 12.0))), weight = left * smoothstep(0.49, 0.41, m);
#ifdef TWIN
        float top = textureLod(uReliefLight, at, 0.0).a, blur = texel * 0.35 + top * 0.06; sum2 += weight * smoothstep(-blur, blur, over - top + blur * 0.35);
#endif
        sum += weight * vec2(sun, sky); left -= weight; if (left < 0.004) break;
    }
#ifdef TWIN
    terrainSun2 = sum2 + left;
#endif
    return sum + left;
}
