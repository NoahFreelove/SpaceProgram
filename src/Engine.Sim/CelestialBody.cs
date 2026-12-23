using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// One body in the patched-conics hierarchy (sun → planets → moons), on
/// rails. Stores PARENT-RELATIVE state only, as orbital elements
/// (Invariant 3): absolute coordinates are composed up the chain on demand
/// by <see cref="AbsolutePosition"/> / <see cref="AbsoluteState"/>, never
/// stored anywhere.
/// </summary>
public sealed class CelestialBody
{
    private readonly List<CelestialBody> _children = [];
    private readonly List<Crater> _craters = [];
    internal NBodyWindow? WindowInternal { get; private set; }
    internal void SetWindowInternal(NBodyWindow? window) => WindowInternal = window;

    internal CelestialBody(
        string name, double gravitationalParameter, double radius,
        CelestialBody? parent, OrbitalElements? orbit,
        BodyRotation? rotation = null, AtmosphereModel? atmosphere = null,
        TerrainModel? terrain = null, double? seaLevelAltitude = null,
        double? physicsAltitude = null,
        IReadOnlyList<AtmosphereSpecies>? atmosphereSpecies = null,
        double luminosity = 0, OrbitalElements? pair = null, double? pairSoiRadius = null)
    {
        rotation?.Validate();
        atmosphere?.Validate();
        terrain?.Validate();
        // Phase 9b (pre-ratified): the surface may never poke out of the
        // atmosphere — rails must always hit the forced-entry event before
        // any surface exists to hit (the amplitude-vs-atmosphere property
        // was flagged as unguarded JSON data by review wf_38cbf671). Kept at
        // this ORIGINAL top-of-constructor position (task review finding 2,
        // 13a fix round 1): moving it after the checks below would change
        // which exception a multi-fault input throws, breaking "bit-identical
        // constructor behavior." Extracted into ValidateAtmosphereSurfaceAgainst
        // (Phase 13a) so BodyStateController.SetAtmosphere can re-run the
        // identical check against a candidate replacement atmosphere.
        ValidateAtmosphereSurfaceAgainst(name, atmosphere, terrain, seaLevelAltitude);
        if (seaLevelAltitude is { } sea
            && (!double.IsFinite(sea) || sea <= -radius))
            throw new ArgumentOutOfRangeException(nameof(seaLevelAltitude));
        if (physicsAltitude is { } pa && (!double.IsFinite(pa) || pa <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(physicsAltitude), pa,
                "Physics altitude must be finite and > 0.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Body needs a name.", nameof(name));
        if (!double.IsFinite(gravitationalParameter) || gravitationalParameter <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(gravitationalParameter),
                gravitationalParameter, "mu must be finite and > 0 (JSON '1e400' parses to Infinity).");
        if (!double.IsFinite(radius) || radius <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(radius),
                radius, "Radius must be finite and > 0.");
        if (parent is null != orbit is null)
            throw new ArgumentException("Root bodies have no orbit; children need one.");
        if (orbit is { } o)
        {
            o.Validate();
            // One of a pair goes round the empty point under the pull of the other (PRECISION.md §86).
            if (pairSoiRadius is null && o.GravitationalParameter != parent!.GravitationalParameter)
                throw new ArgumentException(
                    $"Orbit of '{name}' carries mu {o.GravitationalParameter} but parent " +
                    $"'{parent.Name}' has mu {parent.GravitationalParameter}.");
        }

        if (!double.IsFinite(luminosity) || luminosity < 0)
            throw new ArgumentOutOfRangeException(nameof(luminosity), luminosity, "Luminosity must be finite and not negative.");

        Name = name;
        GravitationalParameter = gravitationalParameter;
        Radius = radius;
        Luminosity = luminosity;
        Pair = pair;
        IsOfPair = pairSoiRadius is not null;
        Parent = parent;
        Orbit = orbit;
        Rotation = rotation;
        Atmosphere = atmosphere;
        AtmosphereSpecies = atmosphereSpecies;
        Terrain = terrain;
        SeaLevelAltitude = seaLevelAltitude;
        // Round 7: below this altitude a vessel must be integrated. Where the
        // body has air the answer already exists — the atmosphere top, which
        // rails cannot represent anyway (Phase 7). Airless bodies fall back to
        // a scale-free fraction of the radius, which is a game-feel choice,
        // not physics, and is overridable per body.
        PhysicsAltitude = physicsAltitude
            ?? atmosphere?.TopAltitude
            ?? DefaultPhysicsAltitudeFraction * radius;
        // Round 7 (pre-ratified), kept at this ORIGINAL later position (after
        // PhysicsAltitude is resolved; task review finding 2, 13a fix round 1):
        // this body's frozen PhysicsAltitude may never sit below the
        // atmosphere top, or a lower physics altitude could never take effect
        // (review wf_a03022bb). Extracted into
        // ValidateAtmospherePhysicsAltitudeAgainst (Phase 13a, addendum A8) —
        // shared verbatim (same exception type, same message text) with
        // BodyStateController.SetAtmosphere's re-validation of a candidate
        // replacement atmosphere, via ValidateAtmosphereCandidateInternal.
        ValidateAtmospherePhysicsAltitudeAgainst(name, atmosphere, PhysicsAltitude);
        SoiRadius = parent is null
            ? double.PositiveInfinity
            : pairSoiRadius ?? SoiRadiusFor(orbit!.Value.SemiMajorAxis, orbit.Value.Eccentricity,
                           gravitationalParameter, parent.GravitationalParameter, parent.Parent is null);

        // An explicit physics altitude at or beyond the SOI is quietly
        // meaningless (review wf_a03022bb): the vessel would be stuck at the
        // 100x warp cap forever, never releasing back to rails. Only
        // meaningful to check when explicit — a derived default never picks
        // a value this large.
        if (physicsAltitude is not null && PhysicsExitRadius >= SoiRadius)
            throw new ArgumentOutOfRangeException(nameof(physicsAltitude), PhysicsAltitude,
                $"'{name}' would keep vessels in physics out to {PhysicsExitRadius:N0} m, " +
                $"beyond its sphere of influence ({SoiRadius:N0} m) — nothing could ever " +
                "return to rails.");

        parent?._children.Add(this);
    }

    /// <summary>The same body as it stands, hung under another parent object; its children are
    /// not copied. For <see cref="StarSystem.Copy"/>. The source has already passed every
    /// check, possibly before its orbit or sphere of influence changed, so none is repeated.</summary>
    internal CelestialBody(CelestialBody source, CelestialBody? parent)
    {
        Name = source.Name;
        GravitationalParameter = source.GravitationalParameter;
        Radius = source.Radius;
        Luminosity = source.Luminosity;
        Pair = source.Pair;
        IsOfPair = source.IsOfPair;
        Parent = parent;
        Orbit = source.Orbit;
        Rotation = source.Rotation;
        Atmosphere = source.Atmosphere;
        AtmosphereSpecies = source.AtmosphereSpecies;
        Terrain = source.Terrain;
        SeaLevelAltitude = source.SeaLevelAltitude;
        PhysicsAltitude = source.PhysicsAltitude;
        SoiRadius = source.SoiRadius;
        _craters.AddRange(source._craters);
        parent?._children.Add(this);
    }

    /// <summary>
    /// Terrain-amplitude and sea-level-vs-atmosphere-top: two of the three
    /// atmosphere-shape checks the constructor enforces, at its ORIGINAL
    /// top-of-constructor position (task review finding 2, 13a fix round 1 —
    /// moving these after the name/mu/radius/etc. checks would change which
    /// exception a multi-fault input throws). Shared verbatim — same
    /// exception type, same message text, at both call sites — between the
    /// constructor and <see cref="ValidateAtmosphereCandidateInternal"/>:
    /// Phase 13a's <c>BodyStateController.SetAtmosphere</c> re-runs exactly
    /// this check against a candidate replacement atmosphere before mutating
    /// anything (design record addendum A8) — a body that could never have
    /// been constructed this way can never be mutated into that shape
    /// either. The third check (physics altitude) is
    /// <see cref="ValidateAtmospherePhysicsAltitudeAgainst"/>, kept separate
    /// because ITS original position is later in the constructor, after
    /// <see cref="PhysicsAltitude"/> is resolved.
    /// </summary>
    private static void ValidateAtmosphereSurfaceAgainst(
        string name, AtmosphereModel? atmosphere, TerrainModel? terrain,
        double? seaLevelAltitude)
    {
        if (atmosphere is not { } a)
            return;
        if (terrain is { } tr && tr.AmplitudeMeters >= a.TopAltitude)
            throw new ArgumentException(
                $"Terrain amplitude {tr.AmplitudeMeters} m must stay below " +
                $"the atmosphere top {a.TopAltitude} m on '{name}'.");
        if (seaLevelAltitude is { } sl && sl >= a.TopAltitude)
            throw new ArgumentException(
                $"Sea level {sl} m must stay below the atmosphere top " +
                $"{a.TopAltitude} m on '{name}'.");
    }

    /// <summary>
    /// The third atmosphere-shape check: this body's frozen
    /// <see cref="PhysicsAltitude"/> must stay at or above the atmosphere
    /// top, or rails could never hit the forced-entry event before a
    /// physics-forcing altitude exists to hit. Kept separate from
    /// <see cref="ValidateAtmosphereSurfaceAgainst"/> (task review finding 2,
    /// 13a fix round 1) because its ORIGINAL constructor position is LATER —
    /// after <see cref="PhysicsAltitude"/> is resolved — and restoring
    /// bit-identical constructor behavior means preserving that exact
    /// position, not just the check's logic. Shared verbatim with
    /// <see cref="ValidateAtmosphereCandidateInternal"/>, same reasoning as
    /// the surface check above.
    /// </summary>
    private static void ValidateAtmospherePhysicsAltitudeAgainst(
        string name, AtmosphereModel? atmosphere, double physicsAltitude)
    {
        if (atmosphere is not { } a)
            return;
        if (physicsAltitude < a.TopAltitude)
            throw new ArgumentOutOfRangeException(nameof(physicsAltitude), physicsAltitude,
                $"'{name}' has air to {a.TopAltitude} m, which already forces physics; a " +
                "lower physics altitude could never take effect.");
    }

    /// <summary>Laplace sphere-of-influence radius a·(μ/μ_parent)^(2/5),
    /// meters. The single implementation (design record §3); the
    /// constructor and StarSystemValidator both call it, so the numbers
    /// are bit-identical by construction.</summary>
    internal static double LaplaceSoiRadius(double semiMajorAxis, double mu, double parentMu) =>
        semiMajorAxis * Math.Pow(mu / parentMu, 0.4);

    /// <summary>The sphere of influence a body on a given orbit gets. Laplace's radius scales with distance
    /// from the parent, and the semi-major axis stands in for that distance; on a comet's orbit it is tens of
    /// times the distance at which the body actually meets planets, so a comet round the star uses its
    /// periapsis distance instead. Otherwise a massive one would adopt whole planets as it passed.</summary>
    internal static double SoiRadiusFor(double semiMajorAxis, double eccentricity, double mu, double parentMu, bool orbitsRoot) =>
        LaplaceSoiRadius(orbitsRoot && eccentricity is >= CometEccentricity and < 1 ? semiMajorAxis * (1 - eccentricity) : semiMajorAxis, mu, parentMu);
    internal const double CometEccentricity = 0.95;

    /// <summary>
    /// Sphere-of-influence radius, meters: a·(μ/μ_parent)^(2/5), the classic
    /// Laplace SOI (∞ for the root). Patched conics treat this as a hard
    /// boundary; crossing it reparents vessels via the Phase 4 mode
    /// controller. Computed once at construction time; mutable only through
    /// <see cref="SetSoiRadiusInternal"/> (Phase 13a — a mass change moves
    /// it, see design record §3.1).
    /// </summary>
    public double SoiRadius { get; private set; }

    /// <summary>Unique name within the system.</summary>
    public string Name { get; }

    /// <summary>μ of THIS body, m³/s² — the μ its children and vessels orbit under.
    /// Mutable only through <see cref="SetGravitationalParameterInternal"/>
    /// (Phase 13a — see the mutator group's doc comment below).</summary>
    public double GravitationalParameter { get; private set; }

    /// <summary>Mean physical radius, meters (display/collision scale, not orbital data).</summary>
    public double Radius { get; private set; }

    /// <summary>Light it gives, the Sun being 1. Zero for everything that is not a star.</summary>
    public double Luminosity { get; }

    /// <summary>How the first two children go round each other, if this is the empty point between them rather than a body
    /// (PRECISION.md §86). Null for everything that can be stood on or fallen into.</summary>
    public OrbitalElements? Pair { get; }

    /// <summary>True for a point between two bodies: it has their mass together, and nothing is there.</summary>
    public bool IsBarycentre => Pair is not null;

    /// <summary>Whether this is what worlds go round, and not a world: a sun, the point between two of
    /// them, or the root.</summary>
    public bool IsCentre => Parent is null || Luminosity > 0 || IsBarycentre;

    /// <summary>The body itself; for the point between two, the heavier of them, which stands for both
    /// wherever they look like one.</summary>
    public CelestialBody Heaviest => !IsBarycentre ? this
        : (_children[0].GravitationalParameter >= _children[1].GravitationalParameter ? _children[0] : _children[1]).Heaviest;

    /// <summary>What this body and its moons go round together, and nearest to it: its sun, or the point between two.</summary>
    public CelestialBody Centre { get { var b = this; while (!b.IsCentre) b = b.Parent!; return b; } }

    /// <summary>True for one of the two that go round their parent, which is then a barycentre.</summary>
    public bool IsOfPair { get; }

    /// <summary>Parent in the hierarchy; null for the root star. Mutable
    /// only through <see cref="SetParentInternal"/> (Phase 13b, B10).</summary>
    public CelestialBody? Parent { get; private set; }

    /// <summary>Rails elements around <see cref="Parent"/>; null for the root.
    /// Mutable only through <see cref="SetOrbitInternal"/> (Phase 13a).</summary>
    public OrbitalElements? Orbit { get; private set; }

    /// <summary>Analytic spin (Phase 7); null = inertially fixed.</summary>
    public BodyRotation? Rotation { get; private set; }

    /// <summary>Atmosphere (Phase 7); null = airless. Mutable only through
    /// <see cref="SetAtmosphereInternal"/> (Phase 13a).</summary>
    public AtmosphereModel? Atmosphere { get; private set; }

    /// <summary>As authored in the physical form (Phase 12); null for
    /// legacy-form and airless bodies, and null after save/load — species
    /// are system-definition data, not sim state (design record
    /// decision 11). Mutable only through <see cref="SetAtmosphereInternal"/>,
    /// which nulls this alongside <see cref="Atmosphere"/> (Phase 13a, A8) —
    /// a changed atmosphere invalidates the authored species list, since it
    /// no longer describes what produced the new profile.</summary>
    public IReadOnlyList<AtmosphereSpecies>? AtmosphereSpecies { get; private set; }

    /// <summary>Analytic terrain (Phase 9b); null = the exact datum
    /// sphere, bit-identical to Phase 7 behavior.</summary>
    public TerrainModel? Terrain { get; private set; }

    /// <summary>Ocean surface altitude above the datum sphere, meters
    /// (Phase 9b); null = no ocean. Splashdown is simply touchdown at the
    /// water radius; whether water differs from land is a game rule
    /// reading <see cref="TerrainModel.HeightAt"/> against this.</summary>
    public double? SeaLevelAltitude { get; private set; }

    /// <summary>Impact craters composed onto the datum sphere (Phase 13a),
    /// in insertion order — the same order <see cref="SurfaceRadiusAt"/>
    /// sums them in. Mutable only through <see cref="AddCraterInternal"/>,
    /// which also enforces <see cref="MaxCratersPerBody"/>.</summary>
    public IReadOnlyList<Crater> Craters => _craters;

    /// <summary>Hard cap on craters retained per body (Phase 13a, addendum
    /// A4) — a structural rule enforced by <see cref="AddCraterInternal"/>
    /// itself, not chokepoint validation (there is nothing to validate:
    /// exceeding it just means the smallest crater is dropped).</summary>
    public const int MaxCratersPerBody = 64;

    /// <summary>True when the touchdown surface deviates from the datum
    /// sphere — the mode controller's fast path keys on this.</summary>
    public bool HasElevatedSurface =>
        Terrain is not null || SeaLevelAltitude is not null || _craters.Count > 0;

    /// <summary>THE surface of record (Phase 9b, ruled public): the radius
    /// a vessel touches down at along <paramref name="bodyFixedDirection"/>
    /// — solid terrain plus every crater's contribution (Phase 13a), or the
    /// ocean surface, whichever is higher. Pure and deterministic; rendering
    /// and touchdown both consume this function, so the drawn ground IS the
    /// physics ground.</summary>
    public double SurfaceRadiusAt(in Vec3d bodyFixedDirection)
    {
        double solid = Radius + (Terrain?.HeightAt(bodyFixedDirection) ?? 0.0);
        for (int i = 0; i < _craters.Count; i++)
            solid += CraterProfile.Evaluate(_craters[i], bodyFixedDirection, Radius);
        return SeaLevelAltitude is { } sea ? Math.Max(solid, Radius + sea) : solid;
    }

    /// <summary>Altitude of the atmosphere top above the body center,
    /// meters: Radius + TopAltitude, or just Radius when airless — the
    /// boundary below which rails propagation is forbidden (Phase 7).</summary>
    public double AtmosphereTopRadius =>
        Radius + (Atmosphere?.TopAltitude ?? 0.0);

    /// <summary>
    /// A sound UPPER bound on <see cref="SurfaceRadiusAt"/> over the whole
    /// body — the highest ground anything could hit.
    /// </summary>
    /// <remarks>
    /// Term by term against that method's own composition: solid ground is
    /// <c>Radius + Terrain.HeightAt</c>, and <see cref="TerrainModel"/>'s
    /// amplitude is a documented HARD bound on <c>|height|</c>; each crater
    /// adds <see cref="CraterProfile.Evaluate"/>, whose maximum over any
    /// direction is that crater's own <see cref="Crater.RimHeightMeters"/>
    /// (the bowl branch peaks at the rim, the outer branch decays from it); an
    /// ocean is a <c>Math.Max</c> against <c>Radius + SeaLevelAltitude</c>, so
    /// it is taken the same way here. Summing the rims is conservative for
    /// overlapping craters and exact for the overwhelmingly common case of
    /// none at all, where this is simply <see cref="Radius"/>.
    /// </remarks>
    public double HighestSurfaceRadius
    {
        get
        {
            double solid = Radius + (Terrain?.AmplitudeMeters ?? 0.0);
            for (int i = 0; i < _craters.Count; i++)
                solid += _craters[i].RimHeightMeters;
            return SeaLevelAltitude is { } sea ? Math.Max(solid, Radius + sea) : solid;
        }
    }

    /// <summary>The radius above which nothing of this body is in the way of
    /// an orbit: the top of its air or <see cref="HighestSurfaceRadius"/>,
    /// whichever is higher (§80).</summary>
    public double ClearRadius => Math.Max(AtmosphereTopRadius, HighestSurfaceRadius);

    /// <summary>
    /// Fraction of the radius used as the physics altitude when a body has
    /// neither air nor an explicit value: 2%, scale-free so it means the same
    /// thing for a 10 km asteroid and a 70 000 km gas giant. Terra's 2% is
    /// 127 km against a real 140 km atmosphere top — close enough that the
    /// default reads as "the height where a landing approach begins".
    /// </summary>
    public const double DefaultPhysicsAltitudeFraction = 0.02;

    /// <summary>How far above <see cref="PhysicsEntryRadius"/> a vessel must
    /// climb before it may return to rails. 10% of the entry altitude — a
    /// constant, not a knob (Invariant 10): without it a grazing orbit would
    /// flip modes every few ticks.</summary>
    public const double PhysicsExitMargin = 1.1;

    /// <summary>
    /// Altitude above the datum sphere below which a vessel must run in
    /// PHYSICS mode (PRECISION.md §38). From JSON, else the atmosphere top,
    /// else <see cref="DefaultPhysicsAltitudeFraction"/> × radius.
    /// </summary>
    /// <remarks>Measured from <see cref="Radius"/>, the same reference the
    /// atmosphere uses. <see cref="SeaLevelAltitude"/> is Phase 9b's OCEAN
    /// surface, which is a different thing and deliberately not the
    /// datum here.</remarks>
    public double PhysicsAltitude { get; private set; }

    /// <summary>Radius at or below which a rails vessel is forced into
    /// PHYSICS.</summary>
    public double PhysicsEntryRadius => Radius + PhysicsAltitude;

    /// <summary>Radius at or above which a coasting PHYSICS vessel may return
    /// to rails — the hysteresis band's upper edge.</summary>
    public double PhysicsExitRadius => Radius + PhysicsAltitude * PhysicsExitMargin;

    /// <summary>Direct satellites, in load order.</summary>
    public IReadOnlyList<CelestialBody> Children => _children;

    /// <summary>Parent-relative state at absolute time t (root: zeros).</summary>
    public OrbitalState ParentRelativeState(double timeSeconds)
    {
        if (WindowInternal is { } window)
        {
            OrbitalState root = window.RootState(this, timeSeconds);
            OrbitalState parent = Parent!.AbsoluteState(timeSeconds);
            return new OrbitalState(root.Position - parent.Position, root.Velocity - parent.Velocity);
        }
        return Orbit is { } o ? OrbitalMechanics.ToStateVectors(o, timeSeconds)
            : new OrbitalState(Vec3d.Zero, Vec3d.Zero);
    }

    /// <summary>Absolute (root-centered) position at time t, composed up the
    /// chain on demand (Invariant 3).</summary>
    public Vec3d AbsolutePosition(double timeSeconds) =>
        WindowInternal is { } window ? window.RootState(this, timeSeconds).Position : Parent is null
            ? Vec3d.Zero
            : Parent.AbsolutePosition(timeSeconds) + ParentRelativeState(timeSeconds).Position;

    /// <summary>Absolute position and velocity at time t.</summary>
    public OrbitalState AbsoluteState(double timeSeconds)
    {
        if (WindowInternal is { } window) return window.RootState(this, timeSeconds);
        if (Parent is null)
            return new OrbitalState(Vec3d.Zero, Vec3d.Zero);
        OrbitalState parent = Parent.AbsoluteState(timeSeconds);
        OrbitalState local = ParentRelativeState(timeSeconds);
        return new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
    }

    // ---- chokepoint-only mutators (Phase 13a) ---------------------------
    //
    // A body used to be immutable after construction; Phase 13a needs mass
    // change (SetMass μ cascade), atmosphere edits, and impact craters, all
    // mirroring how Vessel did it in Phase 4 (Vessel.cs:21-28): ALL mutation
    // happens inside BodyStateController (Task 5) — the mutators here are
    // internal so no game code can bypass the chokepoint; from outside this
    // assembly the body is read-only. These five are DUMB setters with no
    // validation of their own (the chokepoint validates); the one exception
    // is AddCraterInternal's cap enforcement, which is a structural rule
    // about how many craters are retained, not a validation of input.

    internal void SetGravitationalParameterInternal(double mu) => GravitationalParameter = mu;

    internal void SetOrbitInternal(in OrbitalElements elements) => Orbit = elements;

    /// <summary>
    /// Re-runs <see cref="ValidateAtmosphereSurfaceAgainst"/> then
    /// <see cref="ValidateAtmospherePhysicsAltitudeAgainst"/> against THIS
    /// body's current <see cref="Terrain"/>/<see cref="SeaLevelAltitude"/>/
    /// <see cref="PhysicsAltitude"/> for a candidate replacement atmosphere,
    /// throwing exactly what the constructor would have thrown had the body
    /// been built with <paramref name="candidate"/> from the start (design
    /// record addendum A8) — same order as the constructor runs them (surface
    /// checks, then physics altitude), even though the two now live at
    /// different positions inside the constructor itself (task review
    /// finding 2, 13a fix round 1). Called by
    /// <c>BodyStateController.SetAtmosphere</c> BEFORE
    /// <see cref="SetAtmosphereInternal"/> — nothing on this body changes
    /// until <paramref name="candidate"/> passes every check. Unlike the
    /// other four mutators this is not itself a mutator (no state changes),
    /// but it is internal for the same reason: only the chokepoint may call
    /// it, immediately before the matching internal setter.
    /// </summary>
    internal void ValidateAtmosphereCandidateInternal(AtmosphereModel? candidate)
    {
        ValidateAtmosphereSurfaceAgainst(Name, candidate, Terrain, SeaLevelAltitude);
        ValidateAtmospherePhysicsAltitudeAgainst(Name, candidate, PhysicsAltitude);
    }

    /// <summary>Dumb setter. Also nulls <see cref="AtmosphereSpecies"/> (A8):
    /// the authored species list describes the atmosphere it was derived
    /// from, and once that atmosphere is replaced the species no longer
    /// describe anything real.</summary>
    internal void SetAtmosphereInternal(AtmosphereModel? atmosphere)
    {
        Atmosphere = atmosphere;
        AtmosphereSpecies = null;
    }

    internal void SetSoiRadiusInternal(double soiRadius) => SoiRadius = soiRadius;

    /// <summary>Appends a crater, then enforces <see cref="MaxCratersPerBody"/>
    /// (addendum A4): a strict left-to-right scan for the smallest
    /// <see cref="Crater.RadiusMeters"/> (ties keep the EARLIEST occurrence
    /// as the drop target, since only a strictly smaller radius moves the
    /// candidate), and that one crater is removed. Removal preserves the
    /// relative order of everything else.</summary>
    internal void AddCraterInternal(in Crater crater)
    {
        _craters.Add(crater);
        if (_craters.Count <= MaxCratersPerBody) return;
        int drop = 0;
        for (int i = 1; i < _craters.Count; i++)
            if (_craters[i].RadiusMeters < _craters[drop].RadiusMeters) drop = i;
        _craters.RemoveAt(drop);
    }

    // ---- chokepoint-only mutators (Phase 13b, B10) -----------------------
    //
    // A body's place in the hierarchy used to be fixed at construction time
    // (Parent assigned once in the ctor, _children append-only). Phase 13b's
    // disruption/reparent transaction (BodyTransaction.Commit, Task 6) needs
    // to move a body under a different parent after construction — e.g. an
    // SOI-membership recompute, or a disrupted body's survivors reparented
    // elsewhere — and to add/remove bodies from the system entirely
    // (StarSystem.AddBodyInternal / RemoveBodyInternal, below). These mirror
    // the group above: DUMB, chokepoint-trusting, no validation of their own
    // (no cycle check, no SOI/orbit recompute — the transaction recomputes
    // those separately, under the new parent's μ, and validates the RESULT
    // hierarchy before ever calling these). Internal so no game code can
    // bypass the chokepoint; from outside this assembly the hierarchy is
    // read-only. NOTHING calls these yet — Task 6 is the first caller.

    /// <summary>
    /// Moves this body to <paramref name="newParent"/> (or to/from
    /// rootless), fixing <see cref="Children"/> on BOTH sides: removes this
    /// body from its CURRENT <see cref="Parent"/>'s list first (order of the
    /// remaining siblings is preserved — an ordinary list removal shifts
    /// later entries down, it never reorders them), then appends this body
    /// to <paramref name="newParent"/>'s list (order-preserving: always at
    /// the end, never re-sorted), then updates <see cref="Parent"/> itself.
    /// A null <paramref name="newParent"/> or a null current <see cref="Parent"/>
    /// simply skips that side's list operation — null-to-parent (a rootless
    /// body gaining one) and parent-to-null (a body becoming rootless) both
    /// fall out of the same logic, no special-casing needed.
    /// <see cref="ReferenceEquals"/>-same <paramref name="newParent"/> as the
    /// CURRENT <see cref="Parent"/> is a GUARANTEED no-op (checked first,
    /// before any list mutation): child order is load-bearing elsewhere in
    /// this codebase (e.g. a Phase 11 "home body" convention walking
    /// <see cref="Children"/> in document order), and Task 6's transaction
    /// is expected to call this unconditionally for every body it
    /// recomputes a parent for, including the common case where the parent
    /// didn't actually change — that call must never silently reorder an
    /// unrelated sibling list. Does NOT touch <see cref="SoiRadius"/> or
    /// <see cref="Orbit"/> — the transaction recomputes both separately
    /// (design record §8.2 steps 3–5) before or after this call as it sees
    /// fit; this method is pointer/list surgery only.
    /// </summary>
    internal void SetParentInternal(CelestialBody? newParent)
    {
        if (ReferenceEquals(newParent, Parent)) return;
        Parent?._children.Remove(this);
        newParent?._children.Add(this);
        Parent = newParent;
    }

    /// <summary>
    /// Removes <paramref name="child"/> from THIS body's <see cref="Children"/>
    /// list only (order of the remaining children is preserved, same
    /// shift-down as <see cref="SetParentInternal"/>). Does NOT touch
    /// <paramref name="child"/>'s own <see cref="Parent"/> — this is the
    /// list-side half of removing a body from the system entirely (see
    /// <see cref="StarSystem.RemoveBodyInternal"/>, which requires the
    /// caller to have already detached every child), where the removed
    /// object is discarded rather than reparented. A genuine reparent
    /// (the body survives and moves elsewhere) is <see cref="SetParentInternal"/>,
    /// which updates both sides in one call.
    /// </summary>
    internal void DetachChildInternal(CelestialBody child) => _children.Remove(child);

    /// <summary>Gives the body another size, spin and ground, as a giant impact does. Whatever craters it had went with the old ground.</summary>
    internal void ReshapeInternal(in BodyShape shape)
    {
        Radius = shape.Radius; Rotation = shape.Rotation; Terrain = shape.Terrain; SeaLevelAltitude = shape.SeaLevelAltitude; PhysicsAltitude = shape.PhysicsAltitude; if (shape.NewGround) { _craters.Clear(); Remade = true; }
    }
    /// <summary>Whether a collision melted this world all over since its system was written down, so that nothing that is known about its ground is true any more.</summary>
    public bool Remade { get; internal set; }
    internal BodyShape Shape => new(Radius, Rotation, Terrain, SeaLevelAltitude, PhysicsAltitude, false);
}
