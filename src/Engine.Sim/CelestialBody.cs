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
        CelestialBody? parent, OrbitalElements? orbit)
    {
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
        SoiRadius = parent is null
            ? double.PositiveInfinity
            : orbit!.Value.SemiMajorAxis *
              Math.Pow(gravitationalParameter / parent.GravitationalParameter, 0.4);
        parent?._children.Add(this);
    }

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
