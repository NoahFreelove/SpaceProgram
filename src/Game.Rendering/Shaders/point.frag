uniform vec4 uColor;
uniform float uHardness;
out vec4 oColor;
void main() { vec2 p = gl_PointCoord * 2.0 - 1.0; float r = dot(p, p); if (r > 1.0) discard; oColor = vec4(uColor.rgb, uColor.a * mix(1.0 - smoothstep(0.0, 1.0, r), exp(-r * 6.0), uHardness)); }
