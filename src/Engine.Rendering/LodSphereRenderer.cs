using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>
/// GL-side companion to <see cref="LodSphereGeometry"/> (Phase 9): owns one
/// <see cref="Mesh"/> per selected patch, uploads new patches on demand,
/// disposes patches the selection dropped, and issues one draw per patch
/// through the existing <see cref="ForwardRenderer"/> pipeline. The patch
/// origin composes with the body's spin and world position in DOUBLES and
/// enters the Invariant-2 conversion inside the renderer; float offsets
/// rotate on the GPU via the model matrix (PRECISION.md §31).
/// </summary>
public sealed class LodSphereRenderer : IDisposable
{
    private readonly ForwardRenderer _renderer;
    private readonly LodSphereGeometry _geometry;
    private readonly int _patchBuildBudgetPerFrame;
    private readonly Dictionary<LodPatchId, (Mesh Mesh, Vec3d Origin)> _patches = [];
    private readonly Func<LodPatchId, bool> _isPatchCached;
    private readonly List<LodPatchId> _evictScratch = [];
    private readonly HashSet<LodPatchId> _drawnThisFrame = [];

    // Reused across calls (13b Task 13 review round 1, fold-in 2): this is
    // the anti-hitch task, so PlanPatchBuilds must not allocate a List, a
    // Dictionary, and a HashSet every single Draw() call — that is exactly
    // the kind of per-frame garbage this task exists to remove. Mirrors the
    // file's own existing idiom (_evictScratch, _drawnThisFrame above).
    private readonly List<LodPatchId> _planToBuild = [];
    private readonly Dictionary<LodPatchId, LodPatchId> _planRenderAs = [];
    private readonly HashSet<LodPatchId> _planResident = [];
    private readonly Action<int> _build;
    private LodPatch[] _built = new LodPatch[16];

    /// <param name="renderer">The GL-side draw target.</param>
    /// <param name="geometry">The selection/build math.</param>
    /// <param name="patchBuildBudgetPerFrame">Hard cap on how many NEW,
    /// not-yet-cached, NON-ROOT patches <see cref="Draw"/> builds (uploads
    /// to the GPU) in a single call (13b B5) — 0 is legal (build nothing
    /// new this frame beyond any newly-visible face's root, draw only what
    /// is already cached). Amortizes the hitch a sudden burst of
    /// newly-needed patches would otherwise cause (the 13a UAT FPS-drop
    /// root cause); patches the budget could not reach this frame render
    /// as the nearest cached ANCESTOR instead of going missing — see
    /// <see cref="PlanPatchBuilds"/>. NOT the true per-frame build ceiling:
    /// cube-face roots are budget-EXEMPT (at most 6, each tiny), so the
    /// actual worst case in one call is <c>patchBuildBudgetPerFrame + 6</c>
    /// — see <see cref="PlanPatchBuilds"/>'s remarks for why.</param>
    public LodSphereRenderer(
        ForwardRenderer renderer, LodSphereGeometry geometry, int patchBuildBudgetPerFrame = 8)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(geometry);
        if (patchBuildBudgetPerFrame < 0)
            throw new ArgumentOutOfRangeException(nameof(patchBuildBudgetPerFrame));
        _renderer = renderer;
        _geometry = geometry;
        _patchBuildBudgetPerFrame = patchBuildBudgetPerFrame;
        // Cached once (review round 1, fold-in 2): a method-group
        // conversion off a field receiver (`_patches.ContainsKey`) is NOT
        // cached by the compiler and allocates a fresh delegate every time
        // it is written — `_patches` itself never gets reassigned, so
        // caching this once for the renderer's lifetime is sound.
        _isPatchCached = _patches.ContainsKey;
        _build = i => _built[i] = _geometry.BuildPatch(_planToBuild[i]);
    }

    /// <summary>The selection/build math (exposed for readouts).</summary>
    public LodSphereGeometry Geometry => _geometry;

    /// <summary>Patch meshes currently resident on the GPU.</summary>
    public int LivePatchCount => _patches.Count;

    /// <summary>Render-only diagnostics for the last Draw; never simulation inputs.</summary>
    public (int Selected, int Built, double SelectionMs, double BuildMs) LastFrameWork { get; private set; }

    /// <summary>
    /// Reselects LOD for this frame's camera and draws the body. Call
    /// between <see cref="ForwardRenderer.BeginFrame"/> and
    /// <see cref="ForwardRenderer.EndFrame"/>.
    /// <paramref name="bodyOrientation"/> is the body's spin quaternion at
    /// the render time (identity for non-rotating bodies) —
    /// <c>BodyRotation.OrientationAt</c> provides it sim-side; this layer
    /// stays Sim-free by taking the quaternion, not the body.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Per-frame patch churn is throttled by <see cref="PlanPatchBuilds"/>
    /// (13b B5): at most <c>patchBuildBudgetPerFrame</c> new NON-ROOT
    /// patches are built (GL-uploaded) this call; ids the budget could not
    /// reach draw the nearest already-cached ANCESTOR instead (never
    /// nothing, never a descendant standing in for a parent). Eviction is
    /// driven by the SAME plan's <c>Resident</c> set, so a patch serving as
    /// this frame's fallback for a pending descendant is never dropped out
    /// from under it.
    /// </para>
    /// <para>
    /// TRANSIENT OVERLAP (13b Task 13 review round 1, fold-in 1): a cached
    /// ancestor drawn as a fallback and its own already-built descendants
    /// can be drawn in the SAME frame, overlapping in screen space.
    /// Reversed-Z depth testing resolves this correctly almost
    /// everywhere — a finer descendant's geometry sits radially outside
    /// the coarser ancestor's chord, so it wins the depth test — but the
    /// cold-start case (a newly-visible face's single root patch: one
    /// coarse <c>(GridSize+1)²</c> shell spanning the WHOLE face, built up
    /// to the body's full relief amplitude) can visibly flicker as a
    /// coarse shell for the first few frames until its descendants finish
    /// building under budget. This is accepted: the alternative — a hole
    /// where the sphere should be — is worse, and the flicker is strictly
    /// transient (it self-resolves as soon as the budget catches up).
    /// </para>
    /// </remarks>
    public void Draw(
        in Vec3d bodyWorldPosition, in QuatD bodyOrientation,
        in Vec3d cameraWorldPosition, double pixelsPerRadian, in Material material)
    {
        // Camera into the body-fixed frame, doubles throughout.
        Vec3d cameraBodyFixed = bodyOrientation.Conjugate()
            .Rotate(cameraWorldPosition - bodyWorldPosition);
        long selectionStart = Stopwatch.GetTimestamp();
        _geometry.Update(cameraBodyFixed, pixelsPerRadian);
        double selectionMs = Stopwatch.GetElapsedTime(selectionStart).TotalMilliseconds;
        IReadOnlyList<LodPatchId> selected = _geometry.Selected;

        // The very first frame may as well build everything: there is nothing to show yet, and workers
        // finish a whole view in a few tens of milliseconds.
        PlanPatchBuilds(
            selected, _isPatchCached, _patches.Count == 0 ? int.MaxValue : _patchBuildBudgetPerFrame,
            _planToBuild, _planRenderAs, _planResident);

        _evictScratch.Clear();
        foreach (LodPatchId id in _patches.Keys)
            if (!_planResident.Contains(id))
                _evictScratch.Add(id);
        DisposeScratchedPatches();

        long buildStart = Stopwatch.GetTimestamp();
        // Geometry is pure and dominates the cost, so it runs on workers while this thread waits;
        // only the uploads need the GL context.
        int built = _planToBuild.Count;
        if (_built.Length < built) _built = new LodPatch[Math.Max(built, 2 * _built.Length)];
        if (built > 1) Parallel.For(0, built, _build); else if (built == 1) _build(0);
        for (int i = 0; i < built; i++)
        {
            LodPatch patch = _built[i];
            _patches[patch.Id] = (_renderer.CreateMesh(patch.Mesh), patch.OriginBodyFixed);
            _geometry.Learn(patch);
            _built[i] = null!;
        }

        LastFrameWork = (selected.Count, built, selectionMs, Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds);

        // Dedupe: several selected ids can legitimately fall back to the
        // SAME cached ancestor while its descendants are still catching up
        // to budget — draw that ancestor's mesh once, not once per pending
        // descendant (RendererStats stays a meaningful draw-call count).
        _drawnThisFrame.Clear();
        foreach (LodPatchId id in selected)
        {
            if (!_planRenderAs.TryGetValue(id, out LodPatchId drawId) || !_drawnThisFrame.Add(drawId))
                continue;
            (Mesh mesh, Vec3d origin) = _patches[drawId];
            Vec3d originWorld = bodyWorldPosition + bodyOrientation.Rotate(origin);
            _renderer.Draw(mesh, material, new WorldTransform(originWorld, bodyOrientation, 1.0));
        }
    }

    /// <summary>
    /// Pure, GL-free per-frame build/fallback decision (13b B5) — extracted
    /// out of <see cref="Draw"/> so the budget/ancestor-fallback rule is
    /// directly unit-testable without a live GL context (the same
    /// GL/headless split as <see cref="InvalidatePatchesWithin"/> below:
    /// the actual mesh upload and draw call close at demo/UAT).
    /// </summary>
    /// <param name="selected">This frame's <see cref="LodSphereGeometry
    /// .Selected"/>. Its order is DETERMINISTIC (same every run for the
    /// same inputs) but is NOT a geometric-error priority order — it is
    /// whatever survives <c>LodSphereGeometry.Update</c>'s greedy split
    /// loop's <c>List.RemoveAt</c> churn (13b Task 13 review round 1,
    /// fold-in 5: an earlier revision of this doc called it "build-priority
    /// order," which overclaimed — the worst-offending patch on screen is
    /// NOT guaranteed to be considered, by this method's budget
    /// consumption, before a less urgent one earlier in the list).</param>
    /// <param name="isCached">Whether an id already has a resident mesh
    /// BEFORE this frame (the real caller passes a cached
    /// <c>_patches.ContainsKey</c> delegate — see <see cref="_isPatchCached"/>).</param>
    /// <param name="patchBuildBudgetPerFrame">Hard cap on NEW non-root
    /// builds this call; 0 is legal.</param>
    /// <param name="toBuild">CALLER-OWNED output: cleared, then filled with
    /// ids to build this frame — face roots first (root pre-pass,
    /// unconditional), then budgeted interior ids in <paramref
    /// name="selected"/> order (13b Task 13 review round 1, fold-in 2: a
    /// caller-owned, reusable list — this is the anti-hitch task, so this
    /// method must not allocate one every call; the real caller reuses a
    /// field, tests pass their own).</param>
    /// <param name="renderAs">CALLER-OWNED output: cleared, then filled
    /// with, for every id in <paramref name="selected"/>, the id whose
    /// cached mesh actually gets drawn this frame — itself once
    /// built/already cached, else the nearest cached ancestor.</param>
    /// <param name="resident">CALLER-OWNED output: cleared, then filled
    /// with every id that must stay cached after this frame; anything
    /// cached but absent from this set is safe to evict.</param>
    /// <remarks>
    /// PINNED (root-exempt budget floor): a patch's cube-face root
    /// (Depth 0) has no ancestor to fall back to, so — the first time its
    /// face has ANY selected descendant this frame — it is built
    /// unconditionally, outside the budget, whether or not the root itself
    /// is literally in <paramref name="selected"/> (LOD selection normally
    /// skips straight to a deep frontier; the root would otherwise never
    /// get built at all). This guarantees the ancestor walk below always
    /// terminates at a real cached mesh, even on the very first
    /// <see cref="Draw"/> ever — empty cache, camera already close, deepest
    /// patches selected immediately — which a plain numeric "budget floor"
    /// cannot guarantee (no fixed count of "first N built" is certain to
    /// include the right ancestors). At most 6 root patches ever exist and
    /// each is tiny (<see cref="LodSphereGeometry.GridSize"/>² quads at the
    /// coarsest level), so the permanent overhead is negligible next to the
    /// hitches this task exists to remove. See <see cref="Draw"/>'s remarks
    /// for the transient visual cost of this exemption (cold-start overlap
    /// flicker) and why it is accepted.
    /// </remarks>
    public static void PlanPatchBuilds(
        IReadOnlyList<LodPatchId> selected, Func<LodPatchId, bool> isCached, int patchBuildBudgetPerFrame,
        List<LodPatchId> toBuild, Dictionary<LodPatchId, LodPatchId> renderAs, HashSet<LodPatchId> resident)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(isCached);
        ArgumentNullException.ThrowIfNull(toBuild);
        ArgumentNullException.ThrowIfNull(renderAs);
        ArgumentNullException.ThrowIfNull(resident);
        if (patchBuildBudgetPerFrame < 0)
            throw new ArgumentOutOfRangeException(nameof(patchBuildBudgetPerFrame));

        toBuild.Clear();
        renderAs.Clear();
        resident.Clear();

        // A patch counts as cached, for the REST of this planning pass, the
        // moment it is queued in `toBuild` — Draw() builds that list before
        // drawing anything, so a later id whose ancestor was JUST queued
        // (this same frame) may use it as its fallback.
        bool IsCachedNow(in LodPatchId id) => resident.Contains(id) || isCached(id);

        // Root-exempt pre-pass (see remarks): one root per distinct face
        // present in `selected`, built unconditionally if missing. No
        // separate "faces seen" set is needed (review round 1, fold-in 2:
        // one fewer allocation) — `IsCachedNow(root)` itself already
        // short-circuits a face's second (and later) occurrence, since the
        // first occurrence's `resident.Add(root)` makes it look cached.
        foreach (LodPatchId id in selected)
        {
            var root = new LodPatchId(id.Face, 0, 0, 0);
            if (!IsCachedNow(root))
                toBuild.Add(root);
            resident.Add(root);
        }

        int remaining = patchBuildBudgetPerFrame;
        foreach (LodPatchId id in selected)
        {
            if (id.Depth == 0)
            {
                renderAs[id] = id;   // resolved by the root pre-pass above
                continue;
            }
            if (IsCachedNow(id))
            {
                renderAs[id] = id;
                resident.Add(id);
                continue;
            }
            if (remaining > 0)
            {
                remaining--;
                toBuild.Add(id);
                resident.Add(id);
                renderAs[id] = id;
                continue;
            }

            // Budget exhausted: walk ancestors for the nearest cached one.
            // Terminates at worst at this id's face root, guaranteed cached
            // by the pre-pass above — never nothing, never a sibling or
            // descendant standing in for it.
            LodPatchId walk = id;
            while (walk.Depth > 0)
            {
                walk = walk.Parent();
                if (IsCachedNow(walk))
                {
                    renderAs[id] = walk;
                    resident.Add(walk);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Drops cached patch buffers whose id's angular bounds intersect the
    /// spherical cap of angular radius <paramref name="capAngularRadius"/>
    /// centered on <paramref name="capCenterBodyFixed"/> (BODY-FIXED
    /// frame) — addendum §3.7/A12: the demo calls this right after adding
    /// a crater, so patches under it are rebuilt against the new composed
    /// height field the next time <see cref="Draw"/> selects them.
    /// </summary>
    /// <remarks>
    /// Uses <see cref="LodSphereGeometry.PatchIntersectsCap"/>, which is
    /// CONSERVATIVE (may flag a near-miss neighbor — its unnecessary
    /// rebuild is cheap; a real hit silently kept stale is not, so it is
    /// never missed). Disposal reuses the same GL-buffer eviction path
    /// <see cref="Draw"/> already uses for patches the LOD selection
    /// dropped, so no cache entry can leak here that would not already
    /// leak there.
    /// </remarks>
    /// <returns>The number of patches dropped — pins acceptance (e); a
    /// dropped, still-selected patch rebuilds on the next
    /// <see cref="Draw"/> via <see cref="LodSphereGeometry.BuildPatch"/>.</returns>
    public int InvalidatePatchesWithin(in Vec3d capCenterBodyFixed, double capAngularRadius)
    {
        _evictScratch.Clear();
        foreach (LodPatchId id in _patches.Keys)
            if (LodSphereGeometry.PatchIntersectsCap(id, capCenterBodyFixed, capAngularRadius))
                _evictScratch.Add(id);
        int dropped = _evictScratch.Count;
        DisposeScratchedPatches();
        return dropped;
    }

    /// <summary>Disposes and removes every patch in <see cref="_evictScratch"/> —
    /// the one GL-buffer eviction path shared by <see cref="Draw"/>'s
    /// per-frame selection drop and <see cref="InvalidatePatchesWithin"/>.</summary>
    private void DisposeScratchedPatches()
    {
        foreach (LodPatchId id in _evictScratch)
        {
            _patches[id].Mesh.Dispose();
            _patches.Remove(id);
        }
    }

    public void Dispose()
    {
        foreach ((Mesh mesh, _) in _patches.Values)
            mesh.Dispose();
        _patches.Clear();
    }
}
