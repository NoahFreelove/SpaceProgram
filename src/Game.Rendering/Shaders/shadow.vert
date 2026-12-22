layout(location = 0) in vec3 aPosition;
uniform mat4 uModelShadow;
void main() { gl_Position = uModelShadow * vec4(aPosition, 1.0); gl_Position.xy = gl_Position.xy * 2.0 - 1.0; }
