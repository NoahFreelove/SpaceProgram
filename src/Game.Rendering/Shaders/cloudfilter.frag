#include "common.glsl"
// Exact 4x4 or 2x2 average: removes the ordered pattern the raymarcher starts its steps with. The result sits half
// a texel off, which cloudblend.frag undoes.
layout(location = 0) out vec4 oCloud;
layout(location = 1) out float oDistance;
layout(binding = 0) uniform sampler2D uCloudLight;
layout(binding = 1) uniform sampler2D uCloudDistance;
uniform int uPattern;
void main() {
    vec2 t = 1.0 / vec2(textureSize(uCloudLight, 0)), corner = floor(gl_FragCoord.xy) * t; vec4 sum = vec4(0.0); float d = 0.0, w = 0.0;
    if (uPattern == 2) sum = texture(uCloudLight, corner); else for (int i = 0; i < 4; i++) sum += texture(uCloudLight, corner + (vec2(i & 1, i >> 1) * 2.0 - 1.0) * t) * 0.25;
    ivec2 p = ivec2(gl_FragCoord.xy), last = textureSize(uCloudDistance, 0) - 1;
    int reach = clamp(uPattern / 2, 1, 2); for (int y = -reach; y < min(reach, 2); y++) for (int x = -reach; x < min(reach, 2); x++) { ivec2 q = clamp(p + ivec2(x, y), ivec2(0), last); float z = texelFetch(uCloudDistance, q, 0).r, k = 1.001 - texelFetch(uCloudLight, q, 0).a; if (z > 0.0) { d += z * k; w += k; } }
    oCloud = sum; oDistance = w > 0.0 ? d / w : 0.0;
}
