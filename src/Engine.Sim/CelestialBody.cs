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

    internal CelestialBody(
        string name, double gravitationalParameter, double radius,
        CelestialBody? parent, OrbitalElements? orbit,
        BodyRotation? rotation = null, AtmosphereModel? atmosphere = null,
        TerrainModel? terrain = null, double? seaLevelAltitude = null,
        double? physicsAltitude = null,
        IReadOnlyList<AtmosphereSpecies>? atmosphereSpecies = null)
    {
        rotation?.Validate();
        atmosphere?.Validate();
        terrain?.Validate();
        // Phase 9b (pre-ratified): the surface may never poke out of the
        // atmosphere — rails must always hit the forced-entry event before
        // any surface exists to hit (the amplitude-vs-atmosphere property
        // was flagged as unguarded JSON data by review wf_38cbf671).
        if (atmosphere is { } a)
        {
            if (terrain is { } tr && tr.AmplitudeMeters >= a.TopAltitude)
                throw new ArgumentException(
                    $"Terrain amplitude {tr.AmplitudeMeters} m must stay below " +
                    $"the atmosphere top {a.TopAltitude} m on '{name}'.");
            if (seaLevelAltitude is { } sl && sl >= a.TopAltitude)
                throw new ArgumentException(
                    $"Sea level {sl} m must stay below the atmosphere top " +
                    $"{a.TopAltitude} m on '{name}'.");
        }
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
            if (o.GravitationalParameter != parent!.GravitationalParameter)
                throw new ArgumentException(
                    $"Orbit of '{name}' carries mu {o.GravitationalParameter} but parent " +
                    $"'{parent.Name}' has mu {parent.GravitationalParameter}.");
        }

        Name = name;
        GravitationalParameter = gravitationalParameter;
        Radius = radius;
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
        SoiRadius = parent is null
            ? double.PositiveInfinity
            : LaplaceSoiRadius(orbit!.Value.SemiMajorAxis,
                               gravitationalParameter, parent.GravitationalParameter);

        // Two ways an explicit physics altitude can be quietly meaningless
        // (review wf_a03022bb) — both are refused rather than accepted and
        // ignored. Below the atmosphere top it can never fire, because
        // Phase 7 forces physics at the air boundary first. Above the SOI it
        // never releases, and the vessel is stuck at the 100x warp cap
        // forever.
        if (physicsAltitude is not null)
        {
            if (atmosphere is { } air && PhysicsAltitude < air.TopAltitude)
                throw new ArgumentOutOfRangeException(nameof(physicsAltitude), PhysicsAltitude,
                    $"'{name}' has air to {air.TopAltitude} m, which already forces physics; a " +
                    "lower physics altitude could never take effect.");
            if (PhysicsExitRadius >= SoiRadius)
                throw new ArgumentOutOfRangeException(nameof(physicsAltitude), PhysicsAltitude,
                    $"'{name}' would keep vessels in physics out to {PhysicsExitRadius:N0} m, " +
                    $"beyond its sphere of influence ({SoiRadius:N0} m) — nothing could ever " +
                    "return to rails.");
        }

        parent?._children.Add(this);
    }

    /// <summary>Laplace sphere-of-influence radius a·(μ/μ_parent)^(2/5),
    /// meters. The single implementation (design record §3); the
    /// constructor and StarSystemValidator both call it, so the numbers
    /// are bit-identical by construction.</summary>
    internal static double LaplaceSoiRadius(double semiMajorAxis, double mu, double parentMu) =>
        semiMajorAxis * Math.Pow(mu / parentMu, 0.4);

    /// <summary>
    /// Sphere-of-influence radius, meters: a·(μ/μ_parent)^(2/5), the classic
    /// Laplace SOI (∞ for the root). Patched conics treat this as a hard
    /// boundary; crossing it reparents vessels via the Phase 4 mode
    /// controller. Computed once — elements are immutable on rails.
    /// </summary>
    public double SoiRadius { get; }

    /// <summary>Unique name within the system.</summary>
    public string Name { get; }

    /// <summary>μ of THIS body, m³/s² — the μ its children and vessels orbit under.</summary>
    public double GravitationalParameter { get; }

    /// <summary>Mean physical radius, meters (display/collision scale, not orbital data).</summary>
    public double Radius { get; }

    /// <summary>Parent in the hierarchy; null for the root star.</summary>
    public CelestialBody? Parent { get; }

    /// <summary>Rails elements around <see cref="Parent"/>; null for the root.</summary>
    public OrbitalElements? Orbit { get; }

    /// <summary>Analytic spin (Phase 7); null = inertially fixed.</summary>
    public BodyRotation? Rotation { get; }

    /// <summary>Atmosphere (Phase 7); null = airless.</summary>
    public AtmosphereModel? Atmosphere { get; }

    /// <summary>As authored in the physical form (Phase 12); null for
    /// legacy-form and airless bodies, and null after save/load — species
    /// are system-definition data, not sim state (design record
    /// decision 11).</summary>
    public IReadOnlyList<AtmosphereSpecies>? AtmosphereSpecies { get; }

    /// <summary>Analytic terrain (Phase 9b); null = the exact datum
    /// sphere, bit-identical to Phase 7 behavior.</summary>
    public TerrainModel? Terrain { get; }

    /// <summary>Ocean surface altitude above the datum sphere, meters
    /// (Phase 9b); null = no ocean. Splashdown is simply touchdown at the
    /// water radius; whether water differs from land is a game rule
    /// reading <see cref="TerrainModel.HeightAt"/> against this.</summary>
    public double? SeaLevelAltitude { get; }

    /// <summary>True when the touchdown surface deviates from the datum
    /// sphere — the mode controller's fast path keys on this.</summary>
    public bool HasElevatedSurface => Terrain is not null || SeaLevelAltitude is not null;

    /// <summary>THE surface of record (Phase 9b, ruled public): the radius
    /// a vessel touches down at along <paramref name="bodyFixedDirection"/>
    /// — solid terrain or the ocean surface, whichever is higher. Pure and
    /// deterministic; rendering and touchdown both consume this function,
    /// so the drawn ground IS the physics ground.</summary>
    public double SurfaceRadiusAt(in Vec3d bodyFixedDirection)
    {
        double solid = Radius + (Terrain?.HeightAt(bodyFixedDirection) ?? 0.0);
        return SeaLevelAltitude is { } sea ? Math.Max(solid, Radius + sea) : solid;
    }

    /// <summary>Altitude of the atmosphere top above the body center,
    /// meters: Radius + TopAltitude, or just Radius when airless — the
    /// boundary below which rails propagation is forbidden (Phase 7).</summary>
    public double AtmosphereTopRadius =>
        Radius + (Atmosphere?.TopAltitude ?? 0.0);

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
    public double PhysicsAltitude { get; }

    /// <summary>Radius at or below which a rails vessel is forced into
    /// PHYSICS.</summary>
    public double PhysicsEntryRadius => Radius + PhysicsAltitude;

    /// <summary>Radius at or above which a coasting PHYSICS vessel may return
    /// to rails — the hysteresis band's upper edge.</summary>
    public double PhysicsExitRadius => Radius + PhysicsAltitude * PhysicsExitMargin;

    /// <summary>Direct satellites, in load order.</summary>
    public IReadOnlyList<CelestialBody> Children => _children;

    /// <summary>Parent-relative state at absolute time t (root: zeros).</summary>
    public OrbitalState ParentRelativeState(double timeSeconds) =>
        Orbit is { } o
            ? OrbitalMechanics.ToStateVectors(o, timeSeconds)
            : new OrbitalState(Vec3d.Zero, Vec3d.Zero);

    /// <summary>Absolute (root-centered) position at time t, composed up the
    /// chain on demand (Invariant 3).</summary>
    public Vec3d AbsolutePosition(double timeSeconds) =>
        Parent is null
            ? Vec3d.Zero
            : Parent.AbsolutePosition(timeSeconds) + ParentRelativeState(timeSeconds).Position;

    /// <summary>Absolute position and velocity at time t.</summary>
    public OrbitalState AbsoluteState(double timeSeconds)
    {
        if (Parent is null)
            return new OrbitalState(Vec3d.Zero, Vec3d.Zero);
        OrbitalState parent = Parent.AbsoluteState(timeSeconds);
        OrbitalState local = ParentRelativeState(timeSeconds);
        return new OrbitalState(parent.Position + local.Position, parent.Velocity + local.Velocity);
    }
}
