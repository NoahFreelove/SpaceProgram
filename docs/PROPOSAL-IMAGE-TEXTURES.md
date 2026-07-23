# PROPOSAL — Image textures (Phase 6 round 5)

**Status: scoped by Noah 2026-07-22 ("Image textures" chosen from the
remaining contract candidates, over audio and input rebinding).
Implemented same session under the standing delegation; decisions
logged in docs/REVIEW-QUEUE.md for ratify-or-veto.**

Scope as ruled: per-planet textures driven from system.json, plus glTF
`baseColorTexture` support (round 4's most common `Skipped` note becomes
a loaded texture). One diffuse sampler multiplied into the existing flat
shading — no PBR, no normal/roughness/emissive maps, no gamma pipeline.
The contract pre-approves the dependency ("Image loading:
StbImageSharp"), unused until now.

## Why now (irritation-driven, Invariant 10)

- Round 4 ships glTF models but drops every texture with a note — any
  real-world model renders flat-colored. The most common note class
  becomes a loaded texture.
- Bodies are distinguishable only by flat color + the procedural checker
  (Phase 9 UAT stopgap, "the UAT-promoted procedural cousin of the
  per-planet textures candidate"). The candidate itself is now scoped.

## The one structural insight

**No shader has ever read `aUv`.** UVs existed in `MeshData` since
Phase 1 and in the glTF loader since round 4, but the mesh program never
sampled them — the channel is semantically virgin. This round fixes the
engine's UV convention, and the cheapest correct choice is the
**glTF/image convention: v = 0 at the TOP of the source image** (`row 0
of decoded pixels = v = 0`), sampled directly with no flip anywhere.
Consequences:

- `GltfMeshLoader` stays a **zero-conversion boundary** (the round-4
  ratified property): UVs remain verbatim, all round-4 bitwise pins
  stand untouched.
- `MeshGenerators.UvSphere`'s documented-but-never-sampled UV mapping is
  **amended** (v = 0 moves from the −Y pole to the +Y pole; u becomes
  east-positive, i.e. increases along the spin direction of
  `BodyRotation` about +Y). Zero rendered output changes anywhere — the
  channel was never consumed. Flagged as a Phase 1 doc amendment.
- LOD patch UVs (grid-parametric `i/n, j/n` — placeholder, unused,
  unpinned) become **equirectangular body-fixed UVs**, so the near-
  surface LOD path is texture-capable with the same convention.

## Public API (all additive — Invariant 9)

```csharp
// Engine.Rendering — CPU side (headless-testable)

/// <summary>Decoded RGBA8 image. Row 0 = TOP of the source image
/// (v = 0); tightly packed, 4 bytes/pixel.</summary>
public sealed record TextureData(int Width, int Height, byte[] Pixels)
{
    public void Validate();   // W,H >= 1; Pixels.Length == W*H*4
}

/// <summary>StbImageSharp boundary (contract-listed dependency).
/// PNG/JPEG (+ whatever stb decodes); everything normalizes to RGBA8.</summary>
public static class TextureLoader
{
    public static TextureData Load(string path);
    public static TextureData Decode(ReadOnlySpan<byte> encodedBytes);
}

// Engine.Rendering — GPU side (GL-context-bound, like Mesh)

/// <summary>GPU texture; created only by ForwardRenderer.CreateTexture
/// (internal ctor — Mesh precedent). Dispose outside frames.</summary>
public sealed class Texture2D : IDisposable
{
    public int Width { get; }
    public int Height { get; }
}

// ForwardRenderer — one new method
public Texture2D CreateTexture(TextureData data);

// Material — one new init-only property (default null = today's behavior)
public Texture2D? Albedo { get; init; }   // texel × BaseColor × lighting

// GltfMeshLoader.LoadedMeshPart — one new member
public TextureData? BaseColorTexture { get; }   // null when absent/dropped
```

`LodSphereGeometry.BuildPatch` keeps its signature; only the UV content
of emitted patches changes (equirect instead of the unused grid coords).

## Semantic decisions

1. **UV convention**: v = 0 = image top, engine-wide (see above). U wraps
   with `GL_REPEAT`.
2. **Sampling state is fixed, not a knob** (Invariant 10): mipmapped
   (GenerateMipmap), trilinear min filter, linear mag, REPEAT both axes,
   anisotropy min(driver max, 8). One texture unit; `uHasTexture` flag.
3. **Shading composition**: `color = BaseColor × texel`, then the
   existing checker modulation (if enabled), then the existing Lambert
   `0.03 + 0.97·n·l` or unlit passthrough. Orthogonal to everything
   ratified; untextured draws are bit-identical to today.
4. **sRGB stance**: the pipeline has no gamma anywhere (ratified shading
   path); texels are used exactly as authored, like the flat colors
   always were. Documented in PRECISION §36, not compensated.
5. **Equirect patch mapping**: per-vertex from the body-fixed sphere
   direction (the pre-displacement quadtree direction, so terrain
   displacement does NOT move texture coordinates — texture is anchored
   to the sphere). u = east-positive longitude, v = colatitude/π.
   **Dateline**: each patch unwraps u continuously around its own center
   (u may leave [0,1]; REPEAT wraps the lookup), so there is no seam
   column and no mip artifact within any patch. **Poles**: the classic
   equirect pinch inside pole-containing patches is accepted and
   documented (uniform polar art hides it entirely).
6. **glTF extraction**: `baseColorTexture` decoded (embedded or
   external URI) into `BaseColorTexture` for TEXCOORD_0 only.
   Honesty notes (round-4 mechanism, ratified): texcoord set ≠ 0 →
   note + factor-only; sampler wrap ≠ REPEAT → note (sampled REPEAT
   anyway); KHR_texture_transform → note (untransformed); every OTHER
   texture channel still dropped + counted as before (no PBR).
7. **No binary assets in the repo** (round-4 ratified stance): demo
   planet textures are generated at first run beside the executable
   (deterministic procedural equirects encoded through a ~70-line
   demo-side PNG writer — stored-deflate blocks; StbImageSharp is
   read-only, and a write package would be an unjustified dependency).
   system.json gains an optional per-body `"texture"` path — read
   DEMO-SIDE; Engine.Sim's loader ignores unknown JSON properties (now
   test-pinned), so Sim, saves, and schema versions are all untouched.

## Demo shape (three small touches)

- **Demo.Phase2**: per-planet textures from its system.json (generated
  equirects: banded gas giant, cratered moons, Terra continents) on the
  existing UV-spheres — the literal contract candidate, in map view.
- **Demo.Phase9**: the same generated Terra texture on the spinning LOD
  sphere at 1e8 and 1e11 m — textures riding the architecture test at
  every LOD depth, which is where a texture pipeline usually breaks.
- **Demo.Phase6**: the sample vessel's body gets an embedded baseColor
  texture (flag + panel art), so the authored .glb exercises the loader
  path; user models with textures now render textured.

## Acceptance (test-pinned where headless; GPU half is UAT + evidence)

- (a) `TextureData.Validate` rejections; decode pins against embedded
  byte fixtures (provenance-commented): 2×2 PNG exact RGBA8 in
  row-0-top order; RGB→A=255; grayscale expansion; tiny JPEG within
  lossy tolerance.
- (b) UvSphere UV convention pins (v=0 at +Y pole; u east-positive).
- (c) Patch equirect pins: known directions → known (u,v); a
  dateline-crossing patch has no u jump; pole patches finite; skirt
  UVs copy their edge; UVs bit-identical with terrain on vs off.
- (d) glTF: authored .glb with a 2×2 PNG round-trips BaseColorTexture
  pixels bitwise; factor unchanged in Material; TEXCOORD_1 / CLAMP
  wrap / texture-transform notes; untextured parts null; all round-4
  pins green unchanged.
- (e) Sim ignores unknown `texture` properties in system definitions
  (pinned Sim-side).
- (f) Visual: textured planets in Phase 2 map view; textured spinning
  LOD Terra at both scales with zero jitter; textured sample vessel —
  remote evidence + Noah's UAT.

## Open decisions (logged for the queue)

1. Anisotropy 8 vs off — 8 chosen (one GL call, large grazing-angle
   payoff on planet surfaces; documented not knobbed).
2. UvSphere UV amendment vs a new generator — amendment chosen (the
   channel was never sampled; a parallel generator would be structure
   for its own sake).
3. Demo.Phase9b Terra stays checker-shaded this round (terrain + ocean
   + texture composition is a one-line follow-up if wanted).
