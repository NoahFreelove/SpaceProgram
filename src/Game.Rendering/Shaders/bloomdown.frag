in vec2 vUv;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uSource;
uniform float uLimit;   // first level only: tames single hot pixels
void main() {
    vec2 t = 1.0 / vec2(textureSize(uSource, 0));
    #define S(x, y) texture(uSource, vUv + vec2(x, y) * t).rgb
    vec3 c = S(0, 0) * 0.125 + (S(-1, -1) + S(1, -1) + S(-1, 1) + S(1, 1)) * 0.125 + (S(-2, 0) + S(2, 0) + S(0, -2) + S(0, 2)) * 0.0625 + (S(-2, -2) + S(2, -2) + S(-2, 2) + S(2, 2)) * 0.03125;
    if (uLimit > 0.0) c = min(c, vec3(uLimit));
    oColor = vec4(c, 1.0);
}
