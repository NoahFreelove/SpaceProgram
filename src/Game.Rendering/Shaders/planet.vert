#include "body.glsl"
#include "tile.glsl"
layout(location = 0) in vec3 aOffset;    // metres from the tile origin, body axes
layout(location = 1) in vec3 aHeights;   // solid ground above the datum; what the parent tile adds to the surface and to that
flat out int vDraw;
uniform vec4 uStretch;                   // world axis along which a tide draws the body out; w = by how much, less than 0 if it is squashed
#ifdef MOLTEN
uniform mat4 uMeltTurn;                  // from the axes of this ground to those of the melt
uniform vec4 uMeltSite;                  // where another world struck; w = angle the front has come
uniform vec4 uHeave;                     // m the front lifts the ground, angle over which it does; m the ground is pressed down at the site, angle over which
uniform vec4 uSwell;                     // m by which it lies higher behind the front than it did; m by which everything is drawn lower; share of its heights that has melted away, and the height to which it sinks
uniform vec4 uOcean;                     // present, level m
#endif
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
#ifdef TWIN
out vec3 vSun2;        // the same of the lesser sun
#endif
// Light of the current sun at a place on the ground: straight, and by way of the sky.
void shine(vec3 at, vec3 up, float metres, out vec3 direct, out vec3 sky) {
    direct = sunlightAt(at, 1.0); if (dot(direct, uLight.rgb) > 0.0) direct *= ringShadow(at); direct *= uLight.rgb;
#if defined(LOW) || defined(PLAIN)
    if (dot(direct, vec3(1.0)) > 0.0) direct *= cloudShadow(at, max(1.0, log2(metres * uQuality.w * 9.0 / 88.0)));
#endif
    sky = skyIrradiance(dot(up, uToSun.xyz)) * mix(0.015, 1.0, eclipse(at)) * uLight.rgb;
}
#endif
void main() {
    Draw draw = uDraws[gl_BaseInstance]; Tile tile = uTiles[draw.slot.x]; bool hanging; vDraw = gl_BaseInstance; float rest = 1.0 - draw.origin.w;
    vMap = vec2(gridOf(gl_VertexID - gl_BaseVertex, hanging)) / float(GRID); vDirection = normalize(tile.body.xyz + aOffset * 0.001);
    vec3 offset = aOffset + vDirection * aHeights.y * rest; vHeight = aHeights.x + aHeights.z * rest;
    vLocal = hanging ? offset + vDirection * tile.body.w : offset; vRelative = draw.origin.xyz + mat3(uBodyToWorld) * offset;
#ifdef MOLTEN
    { float angle = acos(clamp(dot(mat3(uMeltTurn) * vDirection, uMeltSite.xyz), -1.0, 1.0)), off = (uMeltSite.w - angle) / uHeave.y, dent = angle / uHeave.w;
      vRelative += mat3(uBodyToWorld) * vDirection * (uHeave.x * exp(-off * off) * mix(1.0, 0.4, angle / PI) - uHeave.z * exp(-dent * dent) * (1.0 - 0.9 * dent * dent) + (uSwell.x - uSwell.z * (max(vHeight, uOcean.x > 0.0 ? uOcean.y : -1e6) - uSwell.w)) * smoothstep(0.0, 1.5, off) - uSwell.y); }
#endif
    if (uStretch.w != 0.0) { vec3 p = vRelative - uCenter.xyz * 1000.0; float along = dot(p, uStretch.xyz); vRelative += uStretch.xyz * along * uStretch.w - (p - uStretch.xyz * along) * 0.5 * uStretch.w; }
    gl_Position = uViewProj * vec4(vRelative, 1.0);
#ifdef GROUND
    vec3 up = mat3(uBodyToWorld) * vDirection, at = mat3(uBodyToWorld) * (tile.body.xyz + vLocal * 0.001);
    shine(at, up, length(vRelative), vSun, vSky);
#ifdef TWIN
    vec3 more; turnTo(1); shine(at, up, length(vRelative), vSun2, more); turnTo(0); vSky += more;
#endif
    vSky *= mix(1.0, 0.72, uClouds.w > 0.0 ? 1.0 - exp(-0.3 * cloudColumn(at * (uClouds.x / uCenter.w), 5.0)) : 0.0);
    Haze haze = airTo(normalize(vRelative), length(vRelative) * 0.001, int(uQuality.y), uRingColor.w); vHaze = haze.light; vThrough = haze.through;
#endif
}
