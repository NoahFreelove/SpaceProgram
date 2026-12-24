#include "body.glsl"
#include "tile.glsl"
layout(location = 0) in vec3 aOffset;    // metres from the tile origin, body axes
layout(location = 1) in vec3 aHeights;   // solid ground above the datum; what the parent tile adds to the surface and to that
flat out int vDraw;
uniform vec3 uSink;                      // how far the sea is let down where the water is drawn by itself, its level, Celsius below which it freezes
layout(binding = 15) uniform sampler2DArray uCoverSheet;
out float vSunk;                         // by how much this place was let down
uniform vec4 uStretch;                   // world axis along which a tide draws the body out; w = by how much, less than 0 if it is squashed
#ifdef MOLTEN
#include "heave.glsl"
uniform vec4 uOcean;                     // present, level m
#endif
out vec3 vRelative;
out vec3 vLocal;
out vec3 vDirection;
out vec2 vMap;
out float vHeight;
#ifdef GROUND
#include "shine.glsl"
#endif
void main() {
    Draw draw = uDraws[gl_BaseInstance]; Tile tile = uTiles[draw.slot.x]; bool hanging; vDraw = gl_BaseInstance; float rest = 1.0 - draw.origin.w;
    vMap = vec2(gridOf(gl_VertexID - gl_BaseVertex, hanging)) / float(GRID); vDirection = normalize(tile.body.xyz + aOffset * 0.001);
    vec3 offset = aOffset + vDirection * aHeights.y * rest; vHeight = aHeights.x + aHeights.z * rest;
    vSunk = 0.0; if (uSink.x > 0.0 && vHeight < uSink.y) { vSunk = min(uSink.y - vHeight, uSink.x) * (uSink.z < -300.0 ? 1.0 : thawed(textureLod(uCoverSheet, onSheet(draw.slot.x, vMap, textureSize(uCoverSheet, 0).x), 0.0).y, uSink.z)); offset -= vDirection * vSunk; }
    vLocal = hanging ? offset + vDirection * tile.body.w : offset; vRelative = draw.origin.xyz + mat3(uBodyToWorld) * offset;
#ifdef MOLTEN
    vRelative += mat3(uBodyToWorld) * vDirection * heaved(vDirection, max(vHeight, uOcean.x > 0.0 ? uOcean.y : -1e6));
#endif
    if (uStretch.w != 0.0) { vec3 p = vRelative - uCenter.xyz * 1000.0; float along = dot(p, uStretch.xyz); vRelative += uStretch.xyz * along * uStretch.w - (p - uStretch.xyz * along) * 0.5 * uStretch.w; }
    gl_Position = uViewProj * vec4(vRelative, 1.0);
#ifdef GROUND
    vec3 up = mat3(uBodyToWorld) * vDirection, at = mat3(uBodyToWorld) * (tile.body.xyz + vLocal * 0.001);
    lightVertex(vRelative, at, up);
#endif
}
