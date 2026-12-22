#include "body.glsl"
// A black hole seen against whatever lies behind it. Lengths are in horizon radii. The bending is the exact Schwarzschild
// deflection in closed form (Lensing.cs); the gas around the hole is found by following the light itself.
in vec2 vUv;
out vec4 oColor;
layout(binding = 0) uniform sampler2D uScene;
layout(binding = 1) uniform sampler2D uDepth;
layout(binding = 2) uniform sampler3D uGroundNoise;
layout(binding = 3) uniform samplerCube uSky;     // stars and Milky Way, infinitely far
layout(binding = 21) uniform sampler2D uPortrait; // a world outside the picture, seen from here
uniform int uSitter;                              // its number, or -1
uniform vec3 uPortraitRight, uPortraitUp, uPortraitForward;
uniform vec4 uHole;       // direction, distance
uniform vec4 uGas;        // brightness, warmth, phase of the slow swirl, brightness of the distant hint
uniform vec4 uGasAxis;    // normal of the disc; w = weakest bend worth showing, in pixels
uniform float uMetres;    // per horizon radius
uniform float uGlare;     // whether the camera is under a sky bright enough to matter
uniform int uBehindCount;
uniform vec4 uBehind[LENSED_BODIES];      // bodies: centre from the camera, radius
uniform vec4 uBehindLook[LENSED_BODIES];  // colour; w = 0 lit surface, 1 point of light, 2 star
uniform vec4 uBehindSun[LENSED_BODIES];   // towards the sun; w = halo as a multiple of the radius
const float CRITICAL = 2.598076, STRIDE = 56.0 / float(LENS_STEPS);   // fewer steps are longer, not a shorter path

float deflection(float x) {
    float l = log(1.0 - x); return -l - 0.2301996 * x + 0.0560808 * x * x + 0.0208590 * x * x * x - 0.2463618 * ((1.0 - x) * l + x);
}

// What was already drawn at a point in space, or failing that `plain`. The normal says whether the point faces the camera at all.
vec3 surface(int i, vec3 at, vec3 n, vec3 plain) {
    vec4 q = uViewProj * vec4(at, 1.0); vec2 uv = q.xy / max(q.w, 1e-6) * 0.5 + 0.5, edge = min(uv, 1.0 - uv); vec3 v = normalize(-at);
    float faces = smoothstep(0.0, 0.12, dot(n, v)), seen = q.w > 0.0 ? smoothstep(0.0, 0.03, min(edge.x, edge.y)) * faces : 0.0;
    if (i == uSitter) { float ahead = dot(at, uPortraitForward);
        if (ahead > 0.0) plain = mix(plain, textureLod(uPortrait, vec2(dot(at, uPortraitRight), dot(at, uPortraitUp)) / ahead * 0.5 + 0.5, 0.0).rgb, faces); }
    if (seen > 0.0) { if (textureLod(uDepth, uv, 0.0).r * dot(at, uForward.xyz) * uMetres > 1.15 * uForward.w) seen = 0.0; }
    return seen > 0.0 ? mix(plain, textureLod(uScene, uv, 0.0).rgb, seen) : plain;
}

vec3 gas(vec3 at, vec3 v) {
    float r = length(at); if (r < 2.9 || r > 12.5) return vec3(0.0);
    vec3 n = uGasAxis.xyz, u = normalize(cross(n, abs(n.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0))), w = cross(n, u);
    float angle = atan(dot(at, w), dot(at, u)), light = 0.0;
    // Two copies of the pattern, wound up by the orbital shear in turns so that neither winds too far.
    for (int k = 0; k < 2; k++) {
        float part = fract(uGas.z + 0.5 * float(k)), turned = angle - (part - 0.5) * 60.0 * pow(r, -1.5) * 2.0; vec2 c = vec2(cos(turned), sin(turned));
        float broad = textureLod(uGroundNoise, vec3(c * 0.23, r * 0.055 + float(k) * 0.37), 1.0).w,
            thread = textureLod(uGroundNoise, vec3(c * 0.31 + 0.4, r * 0.42 + float(k) * 0.61), 0.5).w;
        light += (1.0 - abs(part * 2.0 - 1.0)) * (pow(smoothstep(-0.02, 0.62, broad * 0.9 + thread * 0.75), 1.4) + 0.025);
    }
    float speed = sqrt(0.5 / (r - 1.0)), toward = dot(cross(n, at / r), -v), shift = sqrt(max(0.05, 1.0 - 1.5 / r)) / (1.0 - speed * toward);
    float fall = pow(3.0 / r, 1.9) * smoothstep(2.9, 3.5, r) * smoothstep(12.5, 7.0, r);
    vec3 cold = mix(vec3(0.95, 0.42, 0.22), vec3(0.42, 0.66, 1.0), smoothstep(0.55, 1.05, shift)); cold = mix(cold, vec3(1.0, 0.70, 0.42) * 1.6, uGas.y);
    return cold * (light * fall * pow(shift, 3.0));
}

void main() {
    vec3 d = viewRay(vUv), axis = uHole.xyz; float c = dot(d, axis), far = uHole.w; vec3 side = d - axis * c; float s = length(side); side /= max(s, 1e-9);
    // Subtracting nearly equal numbers loses the small angles that matter most here.
    s = length(cross(d, axis));
    float bend = 1.0 / sqrt(max(0.02, 1.0 - 1.0 / far)), b = far * s * bend, x = CRITICAL / max(b, 1e-6), pixel = uQuality.w * float(LENS_SCALE) * far / CRITICAL;
    float shadow = c > 0.0 ? 1.0 - smoothstep(1.0 - pixel * 0.75, 1.0 + pixel * 0.75, b / CRITICAL) : 0.0, tame = min(x, 0.99995);
    float alpha = (c > 0.0 ? deflection(tame) : 0.7698 * tame) * 0.5 * (1.0 + c), theta = atan(s, c);
    float strength = max(shadow, smoothstep(uGasAxis.w, uGasAxis.w * 5.0, alpha / uQuality.w)); if (strength <= 0.0) discard;

    vec3 color = vec3(0.0);
    vec3 dir = axis * cos(theta - alpha) + side * sin(theta - alpha), dx = dFdx(dir), dy = dFdy(dir);
    if (shadow < 1.0) {
        color = textureGrad(uSky, dir, dx, dy).rgb;
        vec3 closest = d * max(0.0, far * c); float nearest = 1e30, glare = 0.0; int hit = -1; vec3 at, normal;
        for (int i = 0; i < LENSED_BODIES; i++) {
            if (i >= uBehindCount) break;
            // Light from something beside the hole has only been through part of the bend.
            float beyond = dot(uBehind[i].xyz, axis) - far, share = 0.5 * (1.0 + beyond / sqrt(beyond * beyond + b * b + 1.0)), turn = theta - alpha * share;
            vec3 ray = axis * cos(turn) + side * sin(turn);
            vec3 to = uBehind[i].xyz - closest; float along = dot(to, ray); if (along <= -far * max(c, 0.0)) continue;
            vec3 off = to - ray * along; float miss = length(off), size = uBehind[i].w; int kind = int(uBehindLook[i].w);
            if (kind == 1) { color += uBehindLook[i].rgb * exp(-3.0 * miss * miss / (size * size)); continue; }
            if (kind == 2) { float q = miss / size, mu = sqrt(max(0.0, 1.0 - q * q)); color = q < 1.0
                ? uBehindLook[i].rgb * (1.0 - vec3(0.5, 0.7, 0.88) * (1.0 - pow(mu, 0.62)))
                : color + vec3(0.55, 0.52, 0.48) * pow(q, -3.4) * smoothstep(9.0, 4.0, q); continue; }
            float inside = size * size - miss * miss, t = along - sqrt(max(0.0, inside));
            if (inside > 0.0 && t < nearest) { nearest = t; hit = i; at = closest + ray * t; normal = normalize(ray * t - to); }
            else if (hit < 0 && miss < size * uBehindSun[i].w) {
                vec3 p = closest + ray * along; color = mix(color, surface(i, p, normalize(-p), uBehindLook[i].rgb * saturate(0.5 * dot(-off / miss, uBehindSun[i].xyz) + 0.1)),
                smoothstep(size * uBehindSun[i].w, size * mix(1.0, uBehindSun[i].w, 0.6), miss)); }
        }
        if (hit >= 0) color = surface(hit, at, normal, uBehindLook[hit].rgb * saturate(dot(normal, uBehindSun[hit].xyz) * 1.05));
        else if (uGlare > 0.0) {
            // The daylight sky drowns this as it does the stars themselves.
            vec3 origin = -uCenter.xyz; vec2 air = hitSphere(origin, d, uLight.w);
            if (air.y > max(0.0, air.x)) color *= exp(-luminance(integrateAir(origin, d, max(0.0, air.x), air.y, AIR_STEPS, 0.0, 1.0).light) * 260.0);
        }
        color *= 1.0 - shadow;
    }

    float reach = 15.0;
    if (uGas.x > 0.0 && (far < reach || c > 0.0 && b < reach)) {
        vec3 p = -axis * far, v = d; if (far > reach) { float along = far * c; p += d * (along - sqrt(max(0.0, reach * reach - far * far * s * s))); }
        float spin = dot(cross(p, v), cross(p, v)), before = dot(p, uGasAxis.xyz); vec3 light = vec3(0.0);
        for (int i = 0; i < LENS_STEPS; i++) {
            float r2 = dot(p, p), r = sqrt(r2), dt = r * mix(0.10, 0.17, smoothstep(2.0, 6.0, r)) * STRIDE;
            if (r < 1.02) break; if (r > reach + 0.5 && dot(p, v) > 0.0) break;
            v += p * (-1.5 * spin / (r2 * r2 * r) * dt); vec3 q = p + v * dt; float now = dot(q, uGasAxis.xyz);
            if (now * before < 0.0) light += gas(mix(p, q, before / (before - now)), normalize(v));
            p = q; before = now;
        }
        color += light * uGas.x;
        // Light that has circled the hole: a thread too thin for the steps above.
        float width = max(0.006, pixel * 0.8), ring = exp(-pow((b / CRITICAL - 1.004 - width) / width, 2.0)) * 0.006 / width,
            lean = dot(side, cross(uGasAxis.xyz, axis));
        color += ring * uGas.x * mix(vec3(0.75, 0.88, 1.0), vec3(1.0, 0.78, 0.55), uGas.y) * (1.6 - 1.45 * lean);
    }
    // While the ring of bent starlight is only a few pixels wide it is drawn a little brighter than it is, or nobody would ever notice it move.
    float einstein = sqrt(2.0 / far), size = einstein / uQuality.w, apart = theta / einstein - 1.0;
    color += uGas.w * vec3(0.55, 0.72, 1.0) * exp(-apart * apart * 40.0) * (1.0 - smoothstep(20.0, 60.0, size)) * smoothstep(1.0, 4.0, size) * 0.5;
    oColor = vec4(min(color, vec3(300.0)) * strength, strength);
}
