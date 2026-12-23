const float PI = 3.14159265358979;
const int MAX_LIGHTS = 16;

// Everything is camera-relative; metres unless a name says km. Radiance is in units of
// "a white matte surface facing the sun at Terra's distance".
layout(std140, binding = 0) uniform Frame {
    mat4 uViewProj;
    mat4 uShadowMatrix;              // camera-relative position -> shadow uv and depth
    vec4 uViewport;                  // width, height, 1/width, 1/height
    vec4 uRight;                     // image plane axes, already scaled by tan(fov/2)
    vec4 uUp;
    vec4 uForward;                   // w = near plane
    vec4 uSun;                       // camera -> sun, w = angular radius
    vec4 uSunLight;                  // sunlight at the camera's distance; w = clock, wrapped
    vec4 uShadow;                    // texels, metres covered, enabled, depth range in metres
    vec4 uQuality;                   // sky steps, surface haze steps, cloud steps, pixel angle
    vec4 uLightPosition[MAX_LIGHTS]; // w = radius
    vec4 uLightColor[MAX_LIGHTS];
    ivec4 uCounts;                   // lights; number of the light that owns the shadow map, 0 for the sun
    mat4 uShadowMatrix2;             // the same four for the lesser of two suns; zero when there is one
    vec4 uSun2;
    vec4 uSunLight2;
    vec4 uShadow2;
};

vec3 viewRay(vec2 uv) { vec2 n = uv * 2.0 - 1.0; return normalize(uForward.xyz + n.x * uRight.xyz + n.y * uUp.xyz); }
// Reversed-Z, infinite far: depth is near over view-space distance.
float depthOf(vec3 direction, float metres) { return clamp(uForward.w / max(1e-6, metres * dot(direction, uForward.xyz)), 0.0, 1.0); }

float luminance(vec3 c) { return dot(c, vec3(0.2126, 0.7152, 0.0722)); }
float saturate(float x) { return clamp(x, 0.0, 1.0); }
vec3 saturate(vec3 x) { return clamp(x, 0.0, 1.0); }
float remap(float x, float a, float b, float c, float d) { return c + (x - a) / (b - a) * (d - c); }

// Jimenez interleaved gradient noise: even coverage per small neighbourhood, no texture.
float gradientNoise(vec2 pixel) { return fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715)))); }

uvec3 pcg3(uvec3 v) {
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}
vec3 hash3(ivec3 p) { return vec3(pcg3(uvec3(p)) >> 8u) * (1.0 / 16777216.0); }
