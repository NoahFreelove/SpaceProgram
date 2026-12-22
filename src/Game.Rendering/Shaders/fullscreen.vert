out vec2 vUv;
uniform float uQuadDepth;   // reversed-Z depth of the whole quad, for early rejection
void main() {
    vUv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
    gl_Position = vec4(vUv * 2.0 - 1.0, uQuadDepth, 1.0);
}
