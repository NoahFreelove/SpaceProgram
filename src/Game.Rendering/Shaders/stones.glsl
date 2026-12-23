// Shadows of the stones around the camera: two square maps seen from the sun, the finer one first.
layout(binding = 23) uniform sampler2DArrayShadow uStoneShadow;
uniform vec4 uStoneMap[6];   // per map: camera-relative metres -> place on it and depth
uniform vec4 uStoneInfo;     // maps in use, 1 / texels, metres a texel covers in either
float stoneShadow(vec3 rel) {
    for (int i = 0; i < min(int(uStoneInfo.x), 2); i++) {
        vec3 p = vec3(dot(uStoneMap[i * 3], vec4(rel, 1.0)), dot(uStoneMap[i * 3 + 1], vec4(rel, 1.0)), dot(uStoneMap[i * 3 + 2], vec4(rel, 1.0))); float m = max(abs(p.x - 0.5), abs(p.y - 0.5)); if (m > 0.485) continue;
        float turn = gradientNoise(gl_FragCoord.xy) * 2.0 * PI, sum = 0.0; vec2 a = vec2(cos(turn), sin(turn)) * uStoneInfo.y * 0.9, b = vec2(-a.y, a.x);
        sum += textureGrad(uStoneShadow, vec4(p.xy + a, float(i), p.z), vec2(0.0), vec2(0.0)); sum += textureGrad(uStoneShadow, vec4(p.xy - a, float(i), p.z), vec2(0.0), vec2(0.0)); sum += textureGrad(uStoneShadow, vec4(p.xy + b, float(i), p.z), vec2(0.0), vec2(0.0)); sum += textureGrad(uStoneShadow, vec4(p.xy - b, float(i), p.z), vec2(0.0), vec2(0.0));
        return i == 0 ? sum * 0.25 : mix(sum * 0.25, 1.0, smoothstep(0.38, 0.48, m));
    }
    return 1.0;
}
