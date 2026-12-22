in vec4 vColor;
out vec4 oColor;
void main() { vec2 q = gl_PointCoord * 2.0 - 1.0; float a = clamp((1.0 - dot(q, q)) * 1.6, 0.0, 1.0); oColor = vColor * a; }
