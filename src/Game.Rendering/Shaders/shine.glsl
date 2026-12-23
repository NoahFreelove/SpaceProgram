// Light and air at a vertex of a surface. Needs body.glsl.
#ifndef EDGE
#define EDGE   // may be defined as `centroid`, for a mesh whose edges are seen from the side
#endif
// Light and air change slowly across the ground, so one evaluation per mesh cell is plenty.
EDGE out vec3 vSun;         // sunlight arriving here through air, clouds and rings
EDGE out vec3 vSky;
EDGE out vec3 vHaze;        // air between here and the camera
EDGE out vec3 vThrough;
#ifdef TWIN
EDGE out vec3 vSun2;        // the same of the lesser sun
#endif
// Light of the current sun at a place on the ground: straight, and by way of the sky.
void shine(vec3 at, vec3 up, float metres, out vec3 direct, out vec3 sky) {
    direct = sunlightAt(at, 1.0); if (dot(direct, uLight.rgb) > 0.0) direct *= ringShadow(at); direct *= uLight.rgb;
#if defined(LOW) || defined(PLAIN)
    if (dot(direct, vec3(1.0)) > 0.0) direct *= cloudShadow(at, max(1.0, log2(metres * uQuality.w * 9.0 / 88.0)));
#endif
    sky = skyIrradiance(dot(up, uToSun.xyz)) * mix(0.015, 1.0, eclipse(at)) * uLight.rgb;
}
void lightVertex(vec3 rel, vec3 at, vec3 up) {
    shine(at, up, length(rel), vSun, vSky);
#ifdef TWIN
    vec3 more; turnTo(1); shine(at, up, length(rel), vSun2, more); turnTo(0); vSky += more;
#endif
    vSky *= mix(1.0, 0.72, uClouds.w > 0.0 ? 1.0 - exp(-0.3 * cloudColumn(at * (uClouds.x / uCenter.w), 5.0)) : 0.0);
    Haze haze = airTo(normalize(rel), length(rel) * 0.001, int(uQuality.y), uRingColor.w); vHaze = haze.light; vThrough = haze.through;
}
