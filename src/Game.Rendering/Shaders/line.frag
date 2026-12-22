noperspective in float vAcross;
flat in float vScale;
uniform vec4 uColor;
uniform float uHalfWidth;
out vec4 oColor;
void main() { oColor = vec4(uColor.rgb * uColor.rgb * vScale, uColor.a * (1.0 - smoothstep(uHalfWidth - 1.0, uHalfWidth, abs(vAcross)))); }
