#include "body.glsl"
#include "tile.glsl"
layout(location = 0) in vec3 aOffset;    // metres from the tile origin, body axes
layout(location = 1) in vec3 aHeights;   // solid ground above the datum; what the parent tile adds to the surface and to that
flat out int vDraw;
uniform vec4 uStretch;                   // world axis along which a tide draws the body out; w = by how much
out vec3 vRelative;
out vec3 vLocal;
out vec3 vDirection;
out vec2 vMap;
out float vHeight;
#ifdef GROUND
// Light and air change slowly across the ground, so one evaluation per mesh cell is plenty.
out vec3 vSun;         // sunlight arriving here through air, clouds and rings
out vec3 vSky;
out vec3 vHaze;        // air between here and the camera
out vec3 vThrough;
#endif
void main() {
    Draw draw = uDraws[gl_BaseInstance]; Tile tile = uTiles[draw.slot.x]; bool hanging; vDraw = gl_BaseInstance; float rest = 1.0 - draw.origin.w;
    vMap = vec2(gridOf(gl_VertexID - gl_BaseVertex, hanging)) / float(GRID); vDirection = normalize(tile.body.xyz + aOffset * 0.001);
    vec3 offset = aOffset + vDirection * aHeights.y * rest; vHeight = aHeights.x + aHeights.z * rest;
    vLocal = hanging ? offset + vDirection * tile.body.w : offset; vRelative = draw.origin.xyz + mat3(uBodyToWorld) * offset;
    if (uStretch.w > 0.0) { vec3 p = vRelative - uCenter.xyz * 1000.0; float along = dot(p, uStretch.xyz); vRelative += uStretch.xyz * along * uStretch.w - (p - uStretch.xyz * along) * 0.5 * uStretch.w; }
    gl_Position = uViewProj * vec4(vRelative, 1.0);
#ifdef GROUND
    vec3 up = mat3(uBodyToWorld) * vDirection, at = mat3(uBodyToWorld) * (tile.body.xyz + vLocal * 0.001); float sunCos = dot(up, uToSun.xyz);
    vSun = sunlightAt(at, 1.0); if (dot(vSun, uLight.rgb) > 0.0) vSun *= ringShadow(at); vSun *= uLight.rgb;
#if defined(LOW) || defined(PLAIN)
    if (dot(vSun, vec3(1.0)) > 0.0) vSun *= cloudShadow(at, max(1.0, log2(length(vRelative) * uQuality.w * 9.0 / 88.0)));
#endif
    vSky = skyIrradiance(sunCos) * mix(0.015, 1.0, eclipse(at)) * uLight.rgb * mix(1.0, 0.72, uClouds.w > 0.0 ? 1.0 - exp(-0.3 * cloudColumn(at * (uClouds.x / uCenter.w), 5.0)) : 0.0);
    Haze haze = airTo(normalize(vRelative), length(vRelative) * 0.001, int(uQuality.y), uRingColor.w); vHaze = haze.light; vThrough = haze.through;
#endif
}
