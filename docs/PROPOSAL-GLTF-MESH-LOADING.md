# PROPOSAL — glTF mesh loading (Phase 6 round 4)

Scoped by Noah 2026-07-20 ("glTF mesh loading" chosen over textures /
audio / rebinding). Dependency is contract-pre-approved: "Mesh loading
(Phase 6 only): SharpGLTF". Package: **SharpGLTF.Toolkit 1.0.6**
(referenced by Engine.Rendering only; justification: the contract names
SharpGLTF as the sole sanctioned glTF path, and Toolkit is its official
high-level package — also gives tests/demos programmatic authoring so
the repo stays free of binary assets).

## What this is

A loader from glTF 2.0 files (.glb and .gltf) to the existing
contract mesh abstraction — `MeshData` (positions/normals/UVs/indices)
plus the existing flat `Material`. Loading is pure CPU (no GL), lives in
Engine.Rendering beside `MeshData`, and is fully headless-testable like
LineSegmentPacker and LodSphereGeometry. Rendering stays deliberately
simple: **no textures, no PBR** — the only material data read is
`baseColorFactor` (→ `Material.Lambert`) and the `KHR_materials_unlit`
extension (→ `Material.Unlit`). Per-planet image textures remain their
own separate Noah-scoped candidate.

## Public API (Engine.Rendering)

```csharp
/// <summary>
/// Loads glTF 2.0 models (.glb / .gltf) into the engine's mesh
/// abstraction. Pure CPU: produces <see cref="MeshData"/> +
/// <see cref="Material"/>; upload happens through the existing
/// <see cref="ForwardRenderer.CreateMesh"/>. No textures, no PBR —
/// baseColorFactor and KHR_materials_unlit are the only material
/// inputs read (contract: rendering stays simple).
/// </summary>
public static class GltfMeshLoader
{
    /// <summary>
    /// Loads the scene(s) of a glTF file with every node's world
    /// transform BAKED into its vertices (default/bind pose;
    /// animations and skinning are ignored). One part per drawn
    /// primitive; model-local float geometry in meters, Y-up,
    /// right-handed — glTF's conventions match the engine's render
    /// conventions directly (PRECISION.md §35).
    /// </summary>
    /// <exception cref="InvalidDataException">No triangle geometry in
    /// the file, or the file is not valid glTF 2.0.</exception>
    public static LoadedModel Load(string path);
}

/// <summary>A loaded glTF model: drawable parts plus an honest record
/// of anything the loader skipped.</summary>
/// <param name="Name">The glTF asset/default-scene name, or the file
/// name when unnamed.</param>
/// <param name="Parts">One entry per triangle primitive, transform
/// baked, validated (<see cref="MeshData.Validate"/> green).</param>
/// <param name="Skipped">Human-readable notes for skipped content
/// (points/lines primitives, unsupported material features…). Empty
/// when everything drawable loaded. Never silently truncated.</param>
public sealed record LoadedModel(
    string Name,
    IReadOnlyList<LoadedMeshPart> Parts,
    IReadOnlyList<string> Skipped);

/// <summary>One drawable part: a mesh in model-local space (node
/// transform already baked) and the flat material mapped from the
/// glTF material.</summary>
/// <param name="Name">Node name (falls back to mesh name, then index)
/// — the game's future part-lookup key.</param>
public sealed record LoadedMeshPart(
    string Name,
    MeshData Mesh,
    Material Material);
```

No changes to any existing type. Engine.Sim untouched. Save schema
untouched. Additive only (Invariant 9 safe).

## Semantics (the decisions)

1. **Parts, not a merged mesh.** One `LoadedMeshPart` per glTF triangle
   primitive, node world transform baked into the vertices. Policy-free:
   the caller draws all parts with one `WorldTransform` and gets the
   authored model; a future game can color/hide parts individually.
2. **Transforms bake in double, store float.** Node world matrices are
   composed and applied in double precision, then rounded once to the
   float vertex arrays — model-local geometry is render-facing data
   (Invariant 1 compliant; same stance as MeshGenerators). Normals
   transform by inverse-transpose and are renormalized.
3. **Mirrored nodes keep their faces.** A negative-determinant bake
   flips triangle winding, so CCW-front (the MeshData convention,
   backface culling ON) is preserved for mirrored parts.
4. **Missing attributes are repaired, not fatal.** Missing normals →
   flat (per-face) normals generated with vertex duplication; missing
   UVs → (0,0) fill (materials are untextured; UVs are carried, not
   consumed). Both repairs are noted in `Skipped`.
5. **Non-triangle content is skipped and reported.** Triangle modes
   (lists/strips/fans — SharpGLTF decodes all three to lists) load;
   points/lines primitives are skipped with a note. Vertex colors,
   textures, PBR params (metallic/roughness/emissive), animations,
   skinning, morph targets, cameras, lights: ignored (textures/PBR get
   a `Skipped` note so an authored-textured model states honestly what
   was dropped).
6. **Empty means throw.** A file with zero loadable triangles throws
   `InvalidDataException` — a silently empty model would read as a
   renderer bug at draw time.
7. **Determinism.** Same file → bit-identical `LoadedModel` (no
   wall-clock, no randomness, stable part order = scene/node/primitive
   document order).

## Demo — Demo.Phase6

`dotnet run --project demos/Demo.Phase6 [-- path/to/model.(glb|gltf)]`

- With no argument, the demo WRITES a sample vessel
  (`sample-vessel.glb`, authored programmatically via SharpGLTF's
  SceneBuilder: multi-part rocket — body, nose, engine bell, fins with
  one MIRRORED fin exercising the winding rule, distinct base colors,
  one unlit part) next to the executable on first run, then loads it
  from disk through the same public `Load` path. No binary assets in
  the repo.
- With a path argument, it loads YOUR file instead — drop in any glTF
  from Blender or the web and fly around it.
- Scene shape follows the architecture-test precedent: the loaded
  vessel at 1e8 m and 1e11 m (keys 1/2), MapCamera orbit at ~5 m,
  O = acceptance auto-orbit, pane listing source file, parts,
  triangles, skipped notes.

## Acceptance (test-pinned, headless)

(a) Authored round-trip: a SceneBuilder triangle with known
    positions/normals/UVs/color survives .glb → `Load` exactly
    (float-exact; glTF stores float32).
(b) Transform bake: translated + rotated + non-uniformly scaled node →
    vertices match a reference compose to 1e-6 relative; normals stay
    unit-length and perpendicular where the source was.
(c) Mirrored node: negative-determinant bake preserves outward-facing
    front faces (winding flipped; asserted via cross-product against
    the authored normal).
(d) Missing normals → generated flat normals equal the geometric
    per-face normal; missing UVs → zero-filled; both reported in
    `Skipped`.
(e) Multi-part mapping: two primitives with different baseColorFactors
    → two parts with the right `Material.Lambert` colors;
    KHR_materials_unlit → `MaterialKind.Unlit`.
(f) Points/lines primitives skipped-and-reported while sibling
    triangles load; zero-triangle file throws `InvalidDataException`.
(g) Both containers: the same scene as .glb and as .gltf (embedded
    buffer) load identically.
(h) Determinism: two loads of the same file are bit-identical.
(i) Every returned part passes `MeshData.Validate()`.

Visual half (Noah's UAT): the demo vessel looks like the authored
rocket (colors, fins, no inside-out faces), rides the 5 m auto-orbit
at 1e8 and 1e11 with zero jitter, and a user-supplied glTF renders
plausibly.

## Open decisions queued for ratify-or-veto

1. `Load(string path)` only — no Stream overload until something needs
   it (Invariant 10).
2. The `Skipped` notes list as the honesty mechanism (vs throwing on
   any unsupported feature — rejected as hostile to real-world files).
3. Sample-vessel-generated-at-first-run (repo stays binary-free) vs a
   committed .glb.
4. Loader lives in Engine.Rendering (beside MeshData, its output type)
   vs a new Engine.Assets project — new project rejected as structure
   for its own sake.
