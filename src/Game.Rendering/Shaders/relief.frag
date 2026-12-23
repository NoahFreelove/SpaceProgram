in vec2 vTop;
layout(location = 0) out float oTop;
layout(location = 1) out float oBed;
void main() { oTop = vTop.x; oBed = vTop.y; }
