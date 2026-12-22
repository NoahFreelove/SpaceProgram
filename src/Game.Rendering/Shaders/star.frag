in vec3 vColor;
out vec4 oColor;
void main() { vec2 p = gl_PointCoord * 2.0 - 1.0; float r = dot(p, p); if (r > 1.0) discard; oColor = vec4(vColor * (exp(-r * 9.0) + 0.02 * (1.0 - r)), 0.0); }
