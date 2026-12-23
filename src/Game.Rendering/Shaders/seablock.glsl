// What is known of the sea around the camera in this frame.
const int GROUPS = 4, HALVINGS = 9, HULLS = 8, MARKS = 16; const float SEAM = 500.0, WAVE_TEXELS = 256.0, STRETCH = 1.25;   // as in SeaSwell; checked by a test
layout(std140, binding = 3) uniform Sea {
    vec4 uSeaNow;               // wind here m/s, share of the waves that is wanted, metres from trough to crest, clock of the surf in turns
    vec4 uSeaPer;               // 1 / side of the square of each group
    vec4 uSeaSeen[HALVINGS];    // mean square slope left of each group after so many halvings
    vec4 uSeaGust[4];           // where the wind is stronger or weaker; w = phase
    vec4 uSeaBase[GROUPS];      // the point below the camera within each square, per body axis
    vec4 uHull[HULLS];          // middle of a hull at the waterline, camera-relative; w = half its width there
    vec4 uHullAlong[HULLS];     // from there to its end; w = how much it stirs the water
    vec4 uHullUp[HULLS];        // away from the water it lies in; w = metres above its waterline up to which it is wet
    vec4 uMark[MARKS];          // what a splash left: camera-relative; w = radius of its foam
    vec4 uMarkRing[MARKS];      // radius of the ring that runs out, its steepness, its width, how thick the foam is
    ivec4 uSeaCount;            // hulls, marks
};
