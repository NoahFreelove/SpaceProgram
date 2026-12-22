// One orbiting cloud of debris, spread over the map of angle and radius. Drawn twice so that it wraps around.
layout(location = 0) in vec4 aCloud;   // angle in turns, radius 0..1 across the map, half spreads of both
layout(location = 1) in float aWeight;
out vec2 vOffset;
flat out vec2 vSpread;
flat out float vWeight;
void main() {
    vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 2.0 - 1.0, spread = max(aCloud.zw, vec2(0.0008, 0.003)); float wide = min(3.0 * spread.x, 0.5);
    float at = fract(aCloud.x); if (gl_InstanceID % 2 == 1) at += at < 0.5 ? 1.0 : -1.0;
    vOffset = vec2(corner.x * wide, corner.y * 3.0 * spread.y); vSpread = spread; vWeight = aWeight;
    gl_Position = vec4((at + vOffset.x) * 2.0 - 1.0, (aCloud.y + vOffset.y) * 2.0 - 1.0, 0.0, 1.0);
}
