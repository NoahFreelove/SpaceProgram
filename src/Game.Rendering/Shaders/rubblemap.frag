in vec2 vOffset;
flat in vec2 vSpread;
flat in float vWeight;
out float oDepth;
void main() {
    vec2 q = vOffset / vSpread; float round_ = exp(-0.5 * q.x * q.x) / (vSpread.x * 2.50663), even = 1.0;
    oDepth = vWeight * mix(round_, even, smoothstep(0.12, 0.26, vSpread.x)) * exp(-0.5 * q.y * q.y) / (vSpread.y * 2.50663);
}
