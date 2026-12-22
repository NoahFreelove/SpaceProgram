using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>Quadtree address of one cubed-sphere patch: cube face 0–5,
/// subdivision depth, and (X, Y) cell in [0, 2^Depth). Phase 9.</summary>
public readonly record struct LodPatchId(int Face, int Depth, int X, int Y)
{
    /// <summary>The four children one depth down, in fixed (x, y) order —
    /// traversal order is part of the determinism contract.</summary>
    public LodPatchId Child(int i) =>
        new(Face, Depth + 1, X * 2 + (i & 1), Y * 2 + (i >> 1));

    /// <summary>The parent one depth up — the exact inverse of
    /// <see cref="Child"/> (13b B5: the ancestor walk the LOD renderer's
    /// build-budget fallback needs). A METHOD, not a property, DELIBERATELY
    /// mirroring <see cref="Child"/>: a self-typed PROPERTY here would be
    /// picked up by the record's compiler-synthesized <c>PrintMembers</c>
    /// (which prints every public property, not just the positional ones),
    /// and since this "parent" never bottoms out at a sentinel — depth just
    /// keeps decreasing past 0 — printing one would recurse forever the
    /// first time anything formats a <see cref="LodPatchId"/> (verified:
    /// this is exactly what happens if it is written as a property).
    /// UNDEFINED at Depth 0 (a root patch has no parent — <see
    /// cref="Depth"/> would go negative); callers walking ancestors must
    /// stop at Depth 0, exactly as
    /// <see cref="LodSphereRenderer.PlanPatchBuilds"/> does.</summary>
    public LodPatchId Parent() => new(Face, Depth - 1, X >> 1, Y >> 1);
}

/// <summary>One buildable patch: a double-precision origin on the analytic
/// sphere (BODY-FIXED frame) plus its geometry as FLOAT OFFSETS from that
/// origin (PRECISION.md §31). The caller composes origin and offsets with
/// the body's world position and spin — origin in doubles through the
/// Invariant-2 conversion, offsets via the model matrix's rotation.</summary>
public sealed record LodPatch(LodPatchId Id, Vec3d OriginBodyFixed, MeshData Mesh)
{
    /// <summary>Relief measured while building: the height of the centre above the datum and about how
    /// far straight cell edges miss the ground, metres. Feed it back with <see cref="LodSphereGeometry.Learn"/>.</summary>
    public (double CentreHeight, double CellError) Relief { get; init; }
}

/// <summary>
/// Chunked-LOD sphere geometry and patch selection (Phase 9, stage 1) —
/// pure math, no GL, fully unit-testable. Six cube-face root patches are
/// split while a patch's conservative screen-space geometric error bound
/// exceeds <see cref="SplitPixels"/>, with hysteresis (a split patch merges
/// only when its error falls below <see cref="MergePixels"/>) so a static
/// or monotone camera never oscillates. Selection is deterministic: fixed
/// traversal order, no wall-clock, no randomness (Invariant 6 applied to
/// rendering support code).
/// </summary>
/// <remarks>
/// Precision layout (PRECISION.md §31): patch vertices are computed on the
/// analytic sphere in doubles, then stored as float offsets from the patch
/// center — offsets are bounded by the patch size, so their quantization is
/// patchScale·2⁻²³ and SHRINKS with depth; precision never limits depth.
/// <see cref="MaxDepth"/> is a budget choice. Skirts: each patch edge
/// drops a ring pushed radially inward by 16× the cell sagitta of a patch
/// NINE levels coarser (+1 mm floor) — covering cracks against neighbors
/// up to ten LOD levels coarser with 4× margin (selection was measured to
/// produce deltas of 4 at defaults and 9 under extreme budget starvation,
/// review wf_e321b7ba); the extra depth hides inside the sphere, so deep
/// skirts cost triangles, not artifacts. The patch budget is a HARD cap:
/// selection refines greedily, largest projected error first, and stops
/// when the next split could exceed the budget.
/// </remarks>
public sealed class LodSphereGeometry
{
    /// <summary>Projected-error threshold above which a patch splits, px.</summary>
    public const double SplitPixels = 1.0;

    /// <summary>Threshold below which a previously-split patch merges, px.
    /// The gap to <see cref="SplitPixels"/> is the hysteresis band.</summary>
    public const double MergePixels = 0.45;

    private readonly double _radius;
    private readonly int _grid;
    private readonly int _maxDepth;
    private readonly int _budget;
    private readonly double[] _cellSagitta;     // worst per depth, meters
    private readonly double[] _boundRadius;     // patch bounding radius per depth
    private HashSet<LodPatchId> _splitNow = [];
    private HashSet<LodPatchId> _splitPrev = [];
    private readonly HashSet<LodPatchId> _touched = [];
    private readonly List<(LodPatchId Id, double ErrorPx, bool WantsSplit)> _frontier = [];
    private readonly List<LodPatchId> _selected = [];

    private readonly Func<Vec3d, double>? _height;
    private readonly double _heightAmplitude;
    private readonly Func<LodPatchId, double>? _amplitudeProvider;
    private readonly double _roughness;
    private readonly Dictionary<LodPatchId, (double CentreHeight, double CellError)> _relief = [];

    /// <param name="radiusMeters">Datum sphere radius.</param>
    /// <param name="gridSize">Vertices per patch edge minus one.</param>
    /// <param name="maxDepth">Budget-chosen subdivision cap (§31).</param>
    /// <param name="patchBudget">Hard cap on selected patches (§31).</param>
    /// <param name="heightFunction">Optional analytic height above the
    /// datum sphere by BODY-FIXED unit direction, meters (Phase 9b). The
    /// caller passes the Sim-side surface function (e.g. TerrainModel
    /// .HeightAt) — this layer stays Sim-free. Must be pure and
    /// deterministic; sampled at patch build only.</param>
    /// <param name="heightAmplitude">Hard bound on |heightFunction|,
    /// meters — deepens skirts so LOD seams swallow unsampled relief and
    /// feeds the selection metric's conservative slack (§33). Used at the
    /// three amplitude read sites (projected error, horizon cull, skirt
    /// depth) ONLY when <paramref name="amplitudeProvider"/> is null.
    /// Forced to 0 when <paramref name="heightFunction"/> is null (no
    /// relief exists to bound) — <paramref name="amplitudeProvider"/> is
    /// forced null in that same case, for the same reason: see below.</param>
    /// <param name="amplitudeProvider">Optional PER-PATCH amplitude bound,
    /// meters, keyed by <see cref="LodPatchId"/> (13b B5). Overrides
    /// <paramref name="heightAmplitude"/> at all three read sites when
    /// non-null: <c>amplitudeProvider?.Invoke(id) ?? heightAmplitude</c>.
    /// FORCED NULL (never invoked) when <paramref name="heightFunction"/>
    /// is null, mirroring <paramref name="heightAmplitude"/>'s own zeroing
    /// — a provider has nothing valid to bound when there is no height
    /// field to describe (13b Task 13 review round 1: the two tests that
    /// exercised this class previously paired a fat provider with a bare,
    /// heightFunction-less sphere, an acceptance shape that cannot occur in
    /// production under this rule; they now pass a real
    /// <paramref name="heightFunction"/>).
    ///
    /// CONTRACT (13b Task 13 review round 1 — this replaces earlier,
    /// unsafe wording that invited exactly the bug described next):
    /// <c>amplitudeProvider(id)</c> MUST bound |heightFunction| not only
    /// over patch <c>id</c>'s own footprint, but over its EDGE-ADJACENT
    /// NEIGHBORHOOD too — roughly one patch-width past each of its four
    /// edges — and it MUST include the body's base-terrain contribution,
    /// not only a local feature's. Reasoning: the bound this provider
    /// returns sizes THIS patch's skirt (BuildPatch) and THIS patch's
    /// horizon/error slack, but the skirt's job is to hide the seam
    /// against a NEIGHBORING patch, which may be coarser and may itself
    /// report a smaller bound — the relief that can actually appear in
    /// that shared-edge gap is whatever either side's true height field
    /// does there, not what one patch alone considers "its" terrain. A
    /// SAFE example: "base terrain amplitude, plus crater relief from any
    /// crater within one patch-width of this patch." An UNSAFE example
    /// (do not do this): "0 because no crater center falls inside this
    /// patch" — a neighbor one patch away with a 30 km crater still needs
    /// THIS patch's skirt to reach down far enough to meet it; pairing
    /// that neighbor's 30 km bound against this patch's 0 m bound halves
    /// the covered gap and produces a visible crack. An under-bounding
    /// provider produces exactly that crack, and NO HEADLESS TEST IN THIS
    /// SUITE CATCHES IT: the tests here only confirm the provider's return
    /// value is USED at each read site, never that the value itself is a
    /// valid bound — that property is a fact about the caller's
    /// terrain/provider pairing, not something this class can check. A
    /// result LARGER than <paramref name="heightAmplitude"/> is legal and
    /// expected near tall local features (crater rims exceed base terrain).
    ///
    /// CALL VOLUME: invoked once per candidate PRE-horizon-cull inside
    /// <c>Consider</c>, and again inside <c>ProjectedErrorPixels</c> for
    /// every surviving candidate (not cached — see below) — expect on the
    /// order of 10³ invocations per frame per body at the default 640
    /// patch budget. Must be O(1) per call (e.g. an interval/spatial
    /// lookup against a short crater list) — never a linear scan over
    /// every crater on the body. Must be pure and deterministic. NOT
    /// CACHED: a per-patch cache would need the same invalidation
    /// <see cref="LodSphereRenderer.InvalidatePatchesWithin"/> already
    /// provides for built meshes, and re-deriving that here would
    /// duplicate it.</param>
    /// <param name="terrainRoughness">Expected miss of a straight cell edge per metre of cell, from
    /// <see cref="EstimateRoughness"/>. 0 keeps the datum-sphere metric above, which never refines for
    /// relief: 200 m cells under a lander. Positive values select by terrain error, measured per patch
    /// where <see cref="Learn"/> has been called, and use the real ground height for distances (§71).</param>
    public LodSphereGeometry(
        double radiusMeters, int gridSize = 16, int maxDepth = 20, int patchBudget = 640,
        Func<Vec3d, double>? heightFunction = null, double heightAmplitude = 0.0,
        Func<LodPatchId, double>? amplitudeProvider = null, double terrainRoughness = 0.0)
    {
        if (!double.IsFinite(terrainRoughness) || terrainRoughness < 0.0)
            throw new ArgumentOutOfRangeException(nameof(terrainRoughness));
        _roughness = heightFunction is null ? 0.0 : terrainRoughness;
        if (!double.IsFinite(radiusMeters) || radiusMeters <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (heightFunction is not null
            && (!double.IsFinite(heightAmplitude) || heightAmplitude <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(heightAmplitude),
                "A height function needs its amplitude bound for skirts/metric.");
        _height = heightFunction;
        _heightAmplitude = heightFunction is null ? 0.0 : heightAmplitude;
        // Same zeroing rule as _heightAmplitude, same reason (13b Task 13
        // review round 1): a provider has nothing valid to bound when
        // there is no height field for it to describe.
        _amplitudeProvider = heightFunction is null ? null : amplitudeProvider;
        if (gridSize < 2 || (gridSize & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(gridSize),
                "Grid size must be even and >= 2 (skirt ring assumes shared edge parity).");
        if (maxDepth is < 0 or > 28)
            throw new ArgumentOutOfRangeException(nameof(maxDepth));
        if (patchBudget < 6)
            throw new ArgumentOutOfRangeException(nameof(patchBudget),
                "Budget below the six root patches cannot cover the sphere.");

        _radius = radiusMeters;
        _grid = gridSize;
        _maxDepth = maxDepth;
        _budget = patchBudget;
        _cellSagitta = new double[maxDepth + 1];
        _boundRadius = new double[maxDepth + 1];
        for (int d = 0; d <= maxDepth; d++)
        {
            // Conservative bounds (documented §31): cell angular size along
            // an axis is <= du = 2·2⁻ᵈ/N (d(atan u)/du <= 1), diagonal <= √2×.
            double cellDiagonalAngle = Math.Sqrt(2.0) * 2.0 * Math.Pow(0.5, d) / _grid;
            _cellSagitta[d] = _radius * (1.0 - Math.Cos(Math.Min(Math.PI, cellDiagonalAngle) / 2.0));
            double patchHalfDiagonal = Math.Min(Math.PI, Math.Sqrt(2.0) * Math.Atan(Math.Pow(0.5, d)));
            // Chord form 2R·sin(a/2), NOT R·sin(a): the max distance from
            // the patch-center POINT to a patch point at angular distance a
            // is the chord (review wf_e321b7ba — R·sin(a) fell 149 km short
            // at depth 0, making the metric locally non-conservative).
            _boundRadius[d] = 2.0 * _radius * Math.Sin(Math.Min(Math.PI / 2.0, patchHalfDiagonal) / 2.0);
        }
    }

    /// <summary>Radius of the analytic sphere, meters.</summary>
    public double Radius => _radius;

    /// <summary>Vertices per patch edge (cells + 1 along each axis).</summary>
    public int GridSize => _grid;

    /// <summary>Budget-chosen maximum subdivision depth (§31).</summary>
    public int MaxDepth => _maxDepth;

    /// <summary>The patches selected by the last <see cref="Update"/>, in
    /// deterministic traversal order.</summary>
    public IReadOnlyList<LodPatchId> Selected => _selected;

    /// <summary>
    /// Reselects patches for a camera at <paramref name="cameraBodyFixed"/>
    /// (BODY-FIXED frame, meters from the body center) with
    /// <paramref name="pixelsPerRadian"/> = viewportHeightPx / verticalFovRad.
    /// Patches wholly beyond the horizon are culled. Refinement is greedy
    /// (largest projected error first) and stops at <see cref="MaxDepth"/>
    /// or when the next split could exceed the budget — the budget is a
    /// HARD cap on <see cref="Selected"/>.Count, and degradation under it
    /// is graceful, never an exception (same stance as §21's point cap).
    /// </summary>
    public void Update(in Vec3d cameraBodyFixed, double pixelsPerRadian)
    {
        if (!double.IsFinite(pixelsPerRadian) || pixelsPerRadian <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(pixelsPerRadian));

        (_splitPrev, _splitNow) = (_splitNow, _splitPrev);
        _splitNow.Clear();
        _selected.Clear();
        _touched.Clear();
        _frontier.Clear();

        double cameraDistance = cameraBodyFixed.Length;
        // acos(R/|cam|) is the horizon angle from the body center; patches
        // whose center direction sits further than horizon + their angular
        // radius from the camera direction cannot show any pixel. The
        // amplitude correction below (peaks at R+A peek past the datum limb
        // by ≈ √(2A/R) — review wf_5fa90467) is now PER-PATCH (13b B5), so
        // it is applied inside Consider(), not once here.
        double baseHorizonAngle = cameraDistance > _radius
            ? Math.Acos(_radius / cameraDistance)
            : 0.0;
        Vec3d cameraDirection = cameraDistance > 0.0
            ? cameraBodyFixed / cameraDistance : Vec3d.UnitX;

        // Greedy refinement, largest projected error first, HARD-capped at
        // the budget (review wf_e321b7ba: the previous depth-first budget
        // check ignored pending siblings and overshot by up to ~40%).
        for (int face = 0; face < 6; face++)
            Consider(new LodPatchId(face, 0, 0, 0),
                cameraBodyFixed, cameraDirection, baseHorizonAngle, pixelsPerRadian);

        while (_frontier.Count + 3 <= _budget)
        {
            int best = -1;
            double bestError = 0.0;
            for (int i = 0; i < _frontier.Count; i++)
                if (_frontier[i].WantsSplit && _frontier[i].ErrorPx > bestError)
                {
                    bestError = _frontier[i].ErrorPx;   // strict > : first max
                    best = i;                           // wins — deterministic
                }
            if (best < 0)
                break;

            LodPatchId id = _frontier[best].Id;
            _frontier.RemoveAt(best);
            _splitNow.Add(id);
            for (int c = 0; c < 4; c++)
                Consider(id.Child(c),
                    cameraBodyFixed, cameraDirection, baseHorizonAngle, pixelsPerRadian);
        }

        foreach ((LodPatchId id, _, _) in _frontier)
            _selected.Add(id);

        // Culled-while-split memory (review wf_e321b7ba): a patch whose
        // subtree fell beyond the horizon this frame keeps its split state,
        // so a camera skimming the cull boundary (or the body spinning
        // under a fixed camera) cannot silently discard hysteresis.
        foreach (LodPatchId id in _splitPrev)
            if (!_touched.Contains(id))
                _splitNow.Add(id);
    }

    private void Consider(
        in LodPatchId id, in Vec3d camera, in Vec3d cameraDirection,
        double baseHorizonAngle, double pixelsPerRadian)
    {
        Vec3d centerDirection = PatchCenterDirection(id);
        double patchAngularRadius = Math.Sqrt(2.0) * Math.Atan(Math.Pow(0.5, id.Depth));
        double angleToCamera = Math.Acos(Math.Clamp(
            Vec3d.Dot(centerDirection, cameraDirection), -1.0, 1.0));
        // Amplitude term is PER-PATCH (13b B5): a patch far from any local
        // relief (e.g. a crater) must not inherit the whole body's tallest
        // feature just to decide whether it is over the horizon.
        double amplitude = _amplitudeProvider?.Invoke(id) ?? _heightAmplitude;
        double horizonAngle = amplitude > 0.0
            ? baseHorizonAngle + Math.Sqrt(2.0 * amplitude / _radius)
            : baseHorizonAngle;
        if (angleToCamera - patchAngularRadius > horizonAngle + 1e-9)
            return;                                   // fully beyond the horizon

        _touched.Add(id);
        double errorPx = ProjectedErrorPixels(id, camera, pixelsPerRadian);
        bool wantsSplit = id.Depth < _maxDepth
            && errorPx > (_splitPrev.Contains(id) ? MergePixels : SplitPixels);
        _frontier.Add((id, errorPx, wantsSplit));
    }

    private double SurfaceRadius(in Vec3d direction) =>
        _radius + (_height?.Invoke(direction) ?? 0.0);

    /// <summary>Conservative screen-space bound, px, on the worst geometric
    /// deviation between this patch's triangles and the analytic sphere,
    /// seen from <paramref name="camera"/> (body-fixed, meters). Uses the
    /// PER-PATCH amplitude provider when one was given (13b B5), else the
    /// scalar <c>heightAmplitude</c> — see the constructor doc.</summary>
    public double ProjectedErrorPixels(
        in LodPatchId id, in Vec3d camera, double pixelsPerRadian)
    {
        double sagitta = _cellSagitta[id.Depth];
        if (_roughness > 0.0)
        {
            // Hills inside the patch stay within the bounding sphere once it is widened a little.
            Vec3d ground = PatchCenterDirection(id) * (_radius + CentreHeight(id));
            double gap = Math.Max(1.0, (camera - ground).Length - 1.2 * _boundRadius[id.Depth] - sagitta);
            return (sagitta + TerrainError(id)) / gap * pixelsPerRadian;
        }
        Vec3d center = PatchCenterDirection(id) * _radius;
        double amplitude = _amplitudeProvider?.Invoke(id) ?? _heightAmplitude;
        double distance = Math.Max(1.0,
            (camera - center).Length - _boundRadius[id.Depth] - sagitta
            - amplitude);   // terrain can bring geometry closer (§33)
        return sagitta / distance * pixelsPerRadian;
    }

    private double CellSize(int depth) => 2.0 * _radius * Math.Pow(0.5, depth) / _grid;

    private double CentreHeight(in LodPatchId id)
    {
        if (_relief.TryGetValue(id, out var known)) return known.CentreHeight;
        double height = _height!(PatchCenterDirection(id));
        Remember(id, (height, double.NaN));
        return height;
    }

    /// <summary>Own measurement if there is one, else half the parent's per level (the slope of real
    /// ground hardly changes with scale), else the whole-body estimate.</summary>
    private double TerrainError(in LodPatchId id)
    {
        // Terrain has no features much under two metres, so smaller cells converge quadratically.
        double Expected(int depth) { double cell = CellSize(depth); return Math.Min(_heightAmplitude, _roughness * cell * Math.Min(1.0, cell / 3.0)); }
        double expected = Expected(id.Depth), scale = 1.0;
        for (LodPatchId walk = id; ; walk = walk.Parent(), scale *= 0.5)
        {
            // The floor keeps checking flat-looking patches: an island can hide between samples.
            if (_relief.TryGetValue(walk, out var known) && !double.IsNaN(known.CellError))
                return Math.Min(Math.Max(known.CellError * scale, 0.15 * expected), 4.0 * expected);
            if (walk.Depth == 0) return expected;
        }
    }

    /// <summary>Stores what building a patch revealed, so later selections spend triangles where the
    /// ground is rough. Call from the thread that calls <see cref="Update"/>.</summary>
    public void Learn(LodPatch patch) { if (_roughness > 0.0) Remember(patch.Id, patch.Relief); }

    private void Remember(in LodPatchId id, (double, double) relief)
    {
        if (_relief.Count > 32768) _relief.Clear();
        _relief[id] = relief;
    }

    /// <summary>90th percentile of how far the middle of a straight edge misses the ground, per metre of
    /// edge, over edges of 100 m to 3 km. Costs a few milliseconds; call once per body.</summary>
    public static double EstimateRoughness(double radiusMeters, Func<Vec3d, double> heightFunction)
    {
        const int samples = 600;
        var misses = new double[samples];
        for (int i = 0; i < samples; i++)
        {
            double y = 1.0 - 2.0 * (i + 0.5) / samples, r = Math.Sqrt(1.0 - y * y), a = i * 2.399963229728653;
            Vec3d d = new(r * Math.Cos(a), y, r * Math.Sin(a));
            Vec3d side = Vec3d.Cross(d, Math.Abs(d.Y) < 0.9 ? Vec3d.UnitY : Vec3d.UnitX).Normalized();
            double edge = Math.Min((i % 3) switch { 0 => 100.0, 1 => 600.0, _ => 3000.0 }, 0.05 * radiusMeters), half = edge / (2.0 * radiusMeters);
            misses[i] = Math.Abs(heightFunction(d) - 0.5 * (heightFunction((d - side * half).Normalized()) + heightFunction((d + side * half).Normalized()))) / edge;
        }
        Array.Sort(misses);
        return Math.Max(1e-4, misses[samples * 9 / 10]);
    }

    /// <summary>Unit direction (doubles) of the patch center on the sphere.</summary>
    public static Vec3d PatchCenterDirection(in LodPatchId id)
    {
        double cells = Math.Pow(2.0, id.Depth);
        double u = -1.0 + (id.X + 0.5) * 2.0 / cells;
        double v = -1.0 + (id.Y + 0.5) * 2.0 / cells;
        return FaceDirection(id.Face, u, v);
    }

    /// <summary>Cube-face (u, v) ∈ [−1, 1]² to unit-sphere direction, in
    /// doubles. Face bases are right-handed with right × up = outward, so
    /// the (u, v) grid winds counter-clockwise seen from outside.</summary>
    public static Vec3d FaceDirection(int face, double u, double v)
    {
        Vec3d raw = face switch
        {
            0 => new Vec3d(1.0, v, -u),     // +X
            1 => new Vec3d(-1.0, v, u),     // -X
            2 => new Vec3d(u, 1.0, -v),     // +Y
            3 => new Vec3d(u, -1.0, v),     // -Y
            4 => new Vec3d(u, v, 1.0),      // +Z
            5 => new Vec3d(-u, v, -1.0),    // -Z
            _ => throw new ArgumentOutOfRangeException(nameof(face)),
        };
        return raw.Normalized();
    }

    /// <summary>Cube-face (u, v) origin (lower-left corner) of a patch,
    /// alongside the cell count per axis at its depth. Shared by
    /// <see cref="BuildPatch"/> (grid/skirt vertices) and
    /// <see cref="PatchIntersectsCap"/> (corner directions) — one formula,
    /// no duplicated index arithmetic.</summary>
    private static (double Cells, double U0, double V0) PatchOrigin(in LodPatchId id)
    {
        double cells = Math.Pow(2.0, id.Depth);
        double u0 = -1.0 + id.X * 2.0 / cells;
        double v0 = -1.0 + id.Y * 2.0 / cells;
        return (cells, u0, v0);
    }

    /// <summary>Exact angular radius of patch <paramref name="id"/>: the
    /// largest angle from its center direction to any of its four
    /// cube-face corners. Numerically verified (dense interior/boundary
    /// sampling, see LodCraterInvalidationTests) to equal the true max
    /// angle from center to ANY point in the patch's face rectangle — the
    /// corners are the extremal points of a central (gnomonic) projection
    /// of an axis-aligned rectangle, so this is exact, not an
    /// approximation (contrast the coarser depth-only estimate
    /// <see cref="Consider"/> uses for per-frame horizon culling, where
    /// speed matters more than tightness).</summary>
    private static double PatchCornerAngularRadius(in LodPatchId id)
    {
        (double cells, double u0, double v0) = PatchOrigin(id);
        double u1 = u0 + 2.0 / cells;
        double v1 = v0 + 2.0 / cells;
        Vec3d center = PatchCenterDirection(id);

        double maxAngle = 0.0;
        Span<(double U, double V)> corners = [(u0, v0), (u0, v1), (u1, v0), (u1, v1)];
        foreach ((double u, double v) in corners)
        {
            double angle = Math.Acos(Math.Clamp(
                Vec3d.Dot(center, FaceDirection(id.Face, u, v)), -1.0, 1.0));
            if (angle > maxAngle)
                maxAngle = angle;
        }
        return maxAngle;
    }

    /// <summary>
    /// Conservative test (addendum §3.7/A12): could patch
    /// <paramref name="id"/>'s face area intersect the spherical cap of
    /// angular radius <paramref name="capAngularRadius"/> centered on
    /// <paramref name="capCenterBodyFixed"/> (BODY-FIXED frame; any
    /// nonzero length — only its direction is used)? The demo calls this
    /// (via the renderer's <c>InvalidatePatchesWithin</c>) after a crater
    /// is added, to find which cached LOD patches must rebuild against
    /// the new composed height field.
    /// </summary>
    /// <remarks>
    /// CONSERVATIVE, NEVER OPTIMISTIC: bounds the patch by
    /// <see cref="PatchCornerAngularRadius"/> — the exact angle from the
    /// patch's center direction to its farthest corner, which bounds the
    /// angle to EVERY point in the patch (proof: the corner-to-center
    /// angle is the extremal value of a central projection over an
    /// axis-aligned rectangle) — and returns true whenever the
    /// center-to-center angle is within the sum of the two angular radii.
    /// By the spherical triangle inequality, any point actually inside
    /// both the patch and the cap forces this sum bound to hold, so a
    /// real intersection is NEVER missed (no false negatives). The
    /// predicate MAY return true for a patch that only near-misses the
    /// cap (e.g. only a corner direction is close enough while the
    /// interior is not) — that conservatism is deliberate: a handful of
    /// untouched neighbor patches rebuilding unchanged is cheap, a
    /// dropped crater-affected patch silently kept stale is not.
    /// </remarks>
    public static bool PatchIntersectsCap(
        in LodPatchId id, in Vec3d capCenterBodyFixed, double capAngularRadius)
    {
        if (!double.IsFinite(capCenterBodyFixed.LengthSquared) || capCenterBodyFixed.LengthSquared <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(capCenterBodyFixed));
        if (!double.IsFinite(capAngularRadius) || capAngularRadius < 0.0)
            throw new ArgumentOutOfRangeException(nameof(capAngularRadius));

        Vec3d capDirection = capCenterBodyFixed.Normalized();
        Vec3d patchCenter = PatchCenterDirection(id);
        double angleBetweenCenters = Math.Acos(Math.Clamp(
            Vec3d.Dot(patchCenter, capDirection), -1.0, 1.0));
        double patchAngularRadius = PatchCornerAngularRadius(id);
        // Epsilon slack (matches Consider()'s horizon-cull tolerance):
        // conservatism must survive FP rounding right at the boundary.
        return angleBetweenCenters <= patchAngularRadius + capAngularRadius + 1e-9;
    }

    /// <summary>East-positive equirect longitude in [0, 1): a prograde
    /// body spins +about +Y, so ω×r at the +X meridian points toward −Z —
    /// east is −Z there, hence atan2(−z, x). u = 0 at the +X meridian.
    /// At the poles (x = z = 0) atan2 returns 0: finite, pinned; the
    /// classic equirect pole pinch is documented-accepted (§36).</summary>
    private static double EquirectU(in Vec3d direction)
    {
        double u = Math.Atan2(-direction.Z, direction.X) / (2.0 * Math.PI);
        return u - Math.Floor(u);
    }

    /// <summary>
    /// Builds one patch: origin = the patch-center point on the analytic
    /// sphere (doubles, body-fixed), vertices = float offsets from it,
    /// normals = exact radial directions, plus the skirt ring. All vertex
    /// math runs in doubles; floats appear only in the final offsets —
    /// the render-facing boundary (Invariant 1).
    /// </summary>
    public LodPatch BuildPatch(in LodPatchId id)
    {
        if ((uint)id.Face > 5 || id.Depth < 0 || id.Depth > _maxDepth
            || (uint)id.X >= (uint)(1 << id.Depth) || (uint)id.Y >= (uint)(1 << id.Depth))
            throw new ArgumentOutOfRangeException(nameof(id));

        int n = _grid;
        (double cells, double u0, double v0) = PatchOrigin(id);
        double step = 2.0 / cells / n;
        Vec3d originDirection = PatchCenterDirection(id);
        Vec3d origin = originDirection * SurfaceRadius(originDirection);
        // Equirect anchor for the per-patch dateline unwrap (§36): every
        // vertex u lands within ±0.5 of the patch center's u, so no patch
        // contains a wrap jump and GL_REPEAT resolves the excursion.
        double uCenter = EquirectU(originDirection);

        int gridVerts = (n + 1) * (n + 1);
        int skirtVerts = 4 * (n + 1);
        var positions = new Vector3[gridVerts + skirtVerts];
        var normals = new Vector3[gridVerts + skirtVerts];
        var uvs = new Vector2[gridVerts + skirtVerts];
        var directions = new Vec3d[gridVerts];   // doubles kept for the skirt pass

        var vertexWorld = new Vec3d[gridVerts];   // doubles for normal differencing
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                Vec3d direction = FaceDirection(id.Face, u0 + i * step, v0 + j * step);
                Vec3d vertex = direction * SurfaceRadius(direction);
                Vec3d offset = vertex - origin;                // doubles first
                int k = j * (n + 1) + i;
                directions[k] = direction;
                vertexWorld[k] = vertex;
                positions[k] = CameraRelative.ToRenderDirection(offset);
                normals[k] = CameraRelative.ToRenderDirection(direction);

                // Equirect UVs from the body-fixed SPHERE direction (§36):
                // pre-displacement, so terrain never moves texture
                // coordinates — the texture is anchored to the sphere.
                // Doubles until the final float cast (Invariant 1 pattern).
                double u = EquirectU(direction);
                u -= Math.Floor(u - uCenter + 0.5);   // unwrap around the patch center
                double v = Math.Acos(Math.Clamp(direction.Y, -1.0, 1.0)) / Math.PI;
                uvs[k] = new Vector2((float)u, (float)v);
            }

        // Terrain normals by central differences in doubles (§33). One ring of
        // extra samples past the edge gives neighbours the same normals, so
        // patch borders do not show in the lighting (§71). The datum sphere
        // keeps exact radial normals via the loop above.
        double worstMiss = 0.0, totalMiss = 0.0;
        if (_height is not null)
        {
            int face = id.Face;
            double curvature = 4.0 * _cellSagitta[id.Depth];
            Vec3d At(int i, int j)
            {
                if ((uint)i <= (uint)n && (uint)j <= (uint)n) return vertexWorld[j * (n + 1) + i];
                Vec3d d = FaceDirection(face, u0 + i * step, v0 + j * step);
                return d * SurfaceRadius(d);
            }
            // Height error if every second sample were missing: twice what the full grid leaves behind.
            void Measure(int a, int b, int c)
            {
                double miss = Math.Abs(Vec3d.Dot(directions[b], vertexWorld[b] - (vertexWorld[a] + vertexWorld[c]) * 0.5)) - curvature;
                if (miss <= 0.0) return;
                worstMiss = Math.Max(worstMiss, miss); totalMiss += miss;
            }
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                {
                    int k = j * (n + 1) + i;
                    if ((i & 1) != 0) Measure(k - 1, k, k + 1);
                    if ((j & 1) != 0) Measure(k - n - 1, k, k + n + 1);
                    Vec3d du = At(i + 1, j) - At(i - 1, j);
                    Vec3d dv = At(i, j + 1) - At(i, j - 1);
                    Vec3d normal = Vec3d.Cross(du, dv);
                    if (Vec3d.Dot(normal, directions[k]) < 0.0)
                        normal = -normal;              // outward, face-agnostic
                    if (normal.LengthSquared > 0.0)
                        normals[k] = CameraRelative.ToRenderDirection(normal.Normalized());
                }
        }

        // Skirt ring: edge vertices duplicated and pushed radially inward
        // far enough to cover a neighbor TEN LOD levels coarser with 4x
        // margin (16x the cell sagitta nine levels up — §31, review
        // wf_e321b7ba). The extra depth hides inside the sphere. Amplitude
        // is PER-PATCH (13b B5): this patch's own bound, not the whole
        // body's tallest feature.
        double amplitude = _amplitudeProvider?.Invoke(id) ?? _heightAmplitude;
        double skirtDepth = 16.0 * _cellSagitta[Math.Max(0, id.Depth - 9)] + 1e-3
                            + 2.0 * amplitude;   // swallow unsampled relief (§33)
        if (_roughness > 0.0)
            // Neighbours are rarely more than three levels coarser when selection follows the terrain.
            skirtDepth = Math.Min(skirtDepth, 16.0 * _cellSagitta[Math.Max(0, id.Depth - 9)] + 2.0 + 6.0 * CellSize(id.Depth));
        double skirtScale = Math.Max(0.0, 1.0 - skirtDepth / _radius);
        Span<int> edgeStart = stackalloc int[4];
        int cursor = gridVerts;
        for (int edge = 0; edge < 4; edge++)
        {
            edgeStart[edge] = cursor;
            for (int i = 0; i <= n; i++)
            {
                int k = edge switch
                {
                    0 => i,                       // v = v0 (bottom), left→right
                    1 => n * (n + 1) + i,         // v = v1 (top), left→right
                    2 => i * (n + 1),             // u = u0 (left), bottom→top
                    _ => i * (n + 1) + n,         // u = u1 (right), bottom→top
                };
                Vec3d direction = directions[k];
                Vec3d offset = vertexWorld[k] * skirtScale - origin;
                positions[cursor] = CameraRelative.ToRenderDirection(offset);
                normals[cursor] = normals[k];
                uvs[cursor] = uvs[k];
                cursor++;
            }
        }

        var indices = new List<uint>(n * n * 6 + 4 * n * 12);
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                uint a = (uint)(j * (n + 1) + i);
                uint b = a + 1;
                uint c = a + (uint)(n + 1);
                uint d = c + 1;
                indices.AddRange([a, b, d, a, d, c]);   // CCW from outside
            }
        for (int edge = 0; edge < 4; edge++)
            for (int i = 0; i < n; i++)
            {
                uint top0 = edge switch
                {
                    0 => (uint)i,
                    1 => (uint)(n * (n + 1) + i),
                    2 => (uint)(i * (n + 1)),
                    _ => (uint)(i * (n + 1) + n),
                };
                uint top1 = edge switch
                {
                    0 => top0 + 1,
                    1 => top0 + 1,
                    2 => top0 + (uint)(n + 1),
                    _ => top0 + (uint)(n + 1),
                };
                uint bottom0 = (uint)(edgeStart[edge] + i);
                uint bottom1 = bottom0 + 1;
                // Skirt walls are emitted DOUBLE-SIDED (both windings):
                // backface culling is on, crack viewing direction is
                // arbitrary, and per-edge winding bookkeeping is the kind
                // of off-by-one a review finds — 2×4·N extra hidden quads
                // per patch are cheaper than being clever (§31).
                indices.AddRange([top0, top1, bottom1, top0, bottom1, bottom0]);
                indices.AddRange([top0, bottom1, top1, top0, bottom0, bottom1]);
            }

        var mesh = new MeshData(positions, normals, uvs, [.. indices]);
        // Between the typical and the worst cell: one cliff should count, but not decide everything.
        double typical = totalMiss / (n * (n + 1));
        return new LodPatch(id, origin, mesh) { Relief = (origin.Length - _radius, 0.5 * Math.Min(worstMiss, 3.0 * typical)) };
    }
}
