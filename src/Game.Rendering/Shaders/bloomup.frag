in vec2 vUv;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uSource;
uniform float uWeight;
void main() {
    vec2 t = 1.0 / vec2(textureSize(uSource, 0));
    #define S(x, y) texture(uSource, vUv + vec2(x, y) * t).rgb
    vec3 c = S(0, 0) * 4.0 + (S(-1, 0) + S(1, 0) + S(0, -1) + S(0, 1)) * 2.0 + S(-1, -1) + S(1, -1) + S(-1, 1) + S(1, 1);
    oColor = vec4(c / 16.0 * uWeight, uWeight);
}
