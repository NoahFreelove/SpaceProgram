#include "body.glsl"
#include "relief.glsl"
#include "scatter.glsl"
#include "heave.glsl"
layout(location = 0) in vec3 aPosition;
layout(location = 1) in vec3 aNormal;
layout(location = 2) in vec4 aKind;   // shade, sway, material, fray
out vec3 vRelative;
out vec3 vNormal;
out vec3 vObject;
out vec3 vSun;
out vec3 vSky;
out vec3 vHaze;
out vec3 vThrough;
#ifdef TWIN
out vec3 vSun2;
#endif
flat out vec4 vThing;                 // kind, tint, lush, material
out vec2 vShade;                      // shade, fray
void shine(vec3 at, vec3 up, vec2 open, out vec3 direct, out vec3 around) {
    float sunCos = dot(up, uToSun.xyz); direct = sunlightAt(at, 1.0) * uLight.rgb * open.x; if (dot(direct, vec3(1.0)) > 0.0) direct *= cloudShadow(at);
    around = skyIrradiance(sunCos) * eclipse(at) * uLight.rgb * open.y + uGround.rgb * uLight.rgb * max(0.0, sunCos) * (hasAir() ? 0.10 : 0.05);
}
void main() {
    Thing thing = uThings[gl_BaseInstance + gl_InstanceID]; Batch batch = uBatches[uFirstBatch + gl_DrawID]; vec3 root; mat3 frame; float size; vec3 form; place(thing, batch, root, frame, size, form);
    if (size <= 0.0) { gl_Position = vec4(0.0, 0.0, -2.0, 1.0); return; }
    vec3 up = normalize(mat3(uBodyToWorld) * (batch.body.xyz + thing.offset * 0.001)); float clock = uSunLight.w, gust = hasAir() ? sin(clock * 1.7 + dot(root, vec3(0.021, 0.013, 0.017)) + thing.yaw) * 0.6 + sin(clock * 3.9 + thing.yaw * 7.0) * 0.4 : 0.0;
    vec3 lift = uMeltSite.w > 0.0 ? up * heaved(normalize(batch.body.xyz + thing.offset * 0.001), uSwell.w) : vec3(0.0);   // it stands on ground that heaves
    vRelative = root + lift + frame * aPosition * size + frame[0] * (gust * aKind.y * aKind.y * min(size, 3.0) * (aKind.z > 2.5 ? 0.16 : 0.035));
    vNormal = normalize(frame * (aNormal / (form * form))); vObject = aPosition * size + thing.yaw * 3.0; vThing = vec4(batch.body.w, thing.tint, thing.lush, aKind.z); vShade = aKind.xw;
    // Light is taken at the top, where the terrain map knows the thing itself.
    vec3 at = root * 0.001 - uCenter.xyz; vec2 open = terrainLight(root + up * size * 0.9); shine(at, up, open, vSun, vSky); vSky += uAmbient.rgb * open.y;
#ifdef TWIN
    vec3 more; turnTo(1); shine(at, up, vec2(terrainSun2, open.y), vSun2, more); turnTo(0); vSky += more;
#endif
    vSky += moonOn(up, up) * open.y;
    Haze haze = airTo(normalize(root), length(root) * 0.001, 4, uRingColor.w); vHaze = haze.light; vThrough = haze.through;
    gl_Position = uViewProj * vec4(vRelative, 1.0);
}
