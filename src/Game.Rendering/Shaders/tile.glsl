// Terrain tiles: constants per slot, and one entry per tile drawn this frame.
const int OCTAVES = 5, GRID = 32, ROW = GRID + 1, COLUMNS = 4;
const float STEEPEST = 4.0, COLDEST = -30.0, WARMEST = 40.0;
struct Tile { vec4 east, north, up, body, near, far; vec4 detail[OCTAVES]; };   // axes in body space; body = km from the centre, skirt in metres; then positions inside repeating textures
struct Draw { vec4 origin; ivec4 slot; };                             // camera-relative metres and morph; slot, parent's slot, which child
layout(std430, binding = 4) readonly buffer Tiles { Tile uTiles[]; };
layout(std430, binding = 5) readonly buffer Draws { Draw uDraws[]; };

// Grid position of a vertex. Skirt vertices repeat the rim they hang from.
ivec2 gridOf(int vertex, out bool hanging) {
    hanging = vertex >= ROW * ROW; if (!hanging) return ivec2(vertex % ROW, vertex / ROW);
    int k = vertex - ROW * ROW, i = k % ROW; switch (k / ROW) { case 0: return ivec2(i, 0); case 1: return ivec2(i, GRID); case 2: return ivec2(0, i); default: return ivec2(GRID, i); }
}
