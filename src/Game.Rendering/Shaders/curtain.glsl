// Rock thrown out where two worlds meet. Every piece flies along the conic it was thrown on; its place follows from its number and the
// time alone. Lengths in radii of the world it leaves, speeds in those of an orbit at its ground.
uniform vec4 uMiddle;            // camera -> middle of that world, km; w = its radius
uniform vec4 uToSite;            // from the middle to where they met first; w = seconds since
uniform vec4 uOnward;            // the way the smaller one went over the ground; w = seed
uniform vec4 uThrown;            // fastest, seconds in one unit of time, kelvin at the start, brightness of the ground below
uniform vec4 uBatch[6];          // when it was thrown, angle to the rim of the wound, how far the wound had moved on, share of the whole
uniform float uForming;          // seconds over which the wound opens
uniform vec3 uStuff;             // colour of the dust

struct Flown { vec3 at, from; float share; };   // share of the way to where it comes down; more than 1 = it has
Flown fly(vec4 batch, float turn, float fast, float steep, float since) {
    vec3 side = cross(uToSite.xyz, uOnward.xyz), up = uToSite.xyz * cos(batch.z) + uOnward.xyz * sin(batch.z), on = uOnward.xyz * cos(batch.z) - uToSite.xyz * sin(batch.z);
    vec3 out_ = on * cos(turn) + side * sin(turn), from = up * cos(batch.y) + out_ * sin(batch.y), away = out_ * cos(batch.y) - up * sin(batch.y);
    vec3 v = (away * cos(steep) + from * sin(steep)) * fast; float t = since / uThrown.y;
    if (fast > 1.39) { float w = 0.8 * fast; return Flown(from + v * t - from * (t < 0.05 ? 0.5 * t * t : t / w - log(1.0 + w * t) / (w * w)), from, 0.0); }   // too fast ever to come back, and hardly bent
    // Kepler with the start as reference: how far round the ellipse, by Newton's method.
    float a = 1.0 / (2.0 - fast * fast), root = sqrt(a), s = dot(from, v) / root, c = 1.0 - 1.0 / a, m = t / (a * root), e = m / max(0.25, 1.0 - c);
    for (int i = 0; i < 9; i++) { float se = sin(e), ce = cos(e); e -= clamp((e - c * se + s * (1.0 - ce) - m) / max(0.06, 1.0 - c * ce + s * se), -0.9, 0.9); }
    float lands = 2.0 * (PI - atan(s, c)), done = e / max(1e-3, lands); e = min(e, lands); if (done > 1.0) t = a * root * (e - c * sin(e) + s * (1.0 - cos(e)));
    float g = t - a * root * (e - sin(e)), f = 1.0 - a * (1.0 - cos(e));
    return Flown(from * f + v * g, from, done);
}
// The wound is deeper on the far side, and everything goes the way the smaller world was going.
float favour(float turn) { return 0.80 + 0.20 * cos(turn); }
// Little moons hold on to nothing that is thrown hard; from a planet all but the jet comes back.
float held(float fast) { return uThrown.x > 1.5 ? fast : min(1.385, fast); }
// And what never comes back is soon spread so thin that nobody sees it.
float stays(float since) { float t = since / (1.25 * uThrown.y); return uThrown.x > 1.5 ? 0.8 * exp(-t * t) : 1.0; }
// What goes first is squeezed out sideways from under the falling world. The later, the steeper.
float lift(float steep, float thrown) { return steep * mix(0.26, 1.0, smoothstep(0.0, 0.45, thrown / uForming)); }
