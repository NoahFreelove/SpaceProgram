using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// A vessel-as-a-point on rails (Phase 2): orbital elements around a parent
/// body, evaluated analytically at any time. Parent-relative storage only
/// (Invariant 3). Mode switching (rails ↔ physics) arrives in Phase 4 and
/// will route exclusively through the mode chokepoint (Invariant 7) — which
/// is why <see cref="Orbit"/> has no public setter now.
/// </summary>
public sealed class Vessel
{
    public Vessel(string name, CelestialBody parent, OrbitalElements orbit)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Vessel needs a name.", nameof(name));
        orbit.Validate();
        if (orbit.GravitationalParameter != parent.GravitationalParameter)
            throw new ArgumentException(
                $"Orbit mu {orbit.GravitationalParameter} does not match parent " +
                $"'{parent.Name}' mu {parent.GravitationalParameter}.", nameof(orbit));

        Name = name;
        Parent = parent;
        Orbit = orbit;
    }

    /// <summary>Display name.</summary>
    public string Name { get; }

    /// <summary>The body whose sphere of influence the vessel is in.</summary>
    public CelestialBody Parent { get; }

    /// <summary>Rails elements around <see cref="Parent"/>. Immutable on
    /// rails; Phase 4's mode controller becomes the sole mutator.</summary>
    public OrbitalElements Orbit { get; }

    /// <summary>Parent-relative state at absolute time t.</summary>
    public OrbitalState ParentRelativeState(double timeSeconds) =>
        OrbitalMechanics.ToStateVectors(Orbit, timeSeconds);

    /// <summary>Absolute (root-centered) position at time t, composed on
    /// demand (Invariant 3).</summary>
    public Vec3d AbsolutePosition(double timeSeconds) =>
        Parent.AbsolutePosition(timeSeconds) + ParentRelativeState(timeSeconds).Position;
}
