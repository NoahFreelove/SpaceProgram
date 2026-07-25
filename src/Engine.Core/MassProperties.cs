using System;

namespace Engine.Core;

/// <summary>
/// Rigid-body mass properties in a body-fixed frame: total mass, the centre of
/// mass as an offset from the body-frame ORIGIN, and the inertia tensor about
/// that CENTRE OF MASS (not about the origin).
/// </summary>
/// <remarks>
/// <para>
/// This is the composition vehicle between game and engine. The game builds it
/// from its part tree — the engine never sees the tree — and hands the
/// aggregate over through
/// <c>SimulationModeController.SetMassProperties</c>. Design record:
/// docs/PROPOSAL-PHASE-10-ATTITUDE.md.
/// </para>
/// <para>
/// A null <see cref="InertiaAboutCom"/> means EXACTLY the zero tensor: all the
/// mass at one point. It is the natural state of a single point-mass part, and
/// it is also what a vessel carries when the game has not given it rotational
/// inertia — the two nulls line up deliberately (decision 8).
/// </para>
/// </remarks>
/// <param name="MassKg">Total mass, kg, finite and &gt; 0.</param>
/// <param name="CenterOfMass">Offset from the body-frame origin to the centre
/// of mass, meters.</param>
/// <param name="InertiaAboutCom">Tensor about <paramref name="CenterOfMass"/>,
/// or null for "all mass at one point".</param>
public readonly record struct MassProperties(
    double MassKg, Vec3d CenterOfMass, InertiaTensor? InertiaAboutCom)
{
    /// <summary>A part with all its mass at one point — no tensor of its own.
    /// Two of these combined DO have inertia: the parallel-axis terms.</summary>
    public static MassProperties PointMass(double massKg, in Vec3d position) =>
        new(massKg, position, null);

    /// <summary>
    /// One part: its mass, where its own centre of mass sits in the vessel
    /// frame, how it is rotated, and its tensor about its own centre in its OWN
    /// frame (null for a point mass). The tensor is rotated into the vessel
    /// frame here — this is what lets a part be mounted at an angle.
    /// </summary>
    public static MassProperties Part(
        double massKg, in Vec3d centerOfMass, in QuatD orientation,
        in InertiaTensor? inertiaAboutOwnCom) =>
        new(massKg, centerOfMass, inertiaAboutOwnCom?.Rotated(orientation));

    /// <summary>
    /// Two parts as one rigid body: masses add, the centre of mass is the
    /// mass-weighted mean, and each tensor is parallel-axis shifted to the
    /// combined centre before summing. The result's tensor is null only when
    /// the composed tensor is exactly zero — i.e. every part is a point mass
    /// and they are all at the same point.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Either operand is
    /// invalid (see <see cref="Validate"/>).</exception>
    public static MassProperties Combine(in MassProperties a, in MassProperties b)
    {
        a.Validate();
        b.Validate();
        double mass = a.MassKg + b.MassKg;
        Vec3d com = (a.CenterOfMass * a.MassKg + b.CenterOfMass * b.MassKg) / mass;

        InertiaTensor combined = InertiaTensor.Zero;
        bool any = false;
        Accumulate(a);
        Accumulate(b);
        return new MassProperties(mass, com, any ? combined : null);

        void Accumulate(in MassProperties part)
        {
            Vec3d offset = part.CenterOfMass - com;
            if (part.InertiaAboutCom is { } own)
            {
                combined += own;
                any = true;
            }
            if (offset != Vec3d.Zero)
            {
                combined += InertiaTensor.PointMass(part.MassKg, offset);
                any = true;
            }
        }
    }

    /// <summary>
    /// Fold over many parts, LEFT TO RIGHT in the given order. Floating-point
    /// summation is order-dependent, so a game that wants bit-identical results
    /// across runs must keep a stable part order (Invariant 6) — the engine
    /// does not sort for it.
    /// </summary>
    /// <exception cref="ArgumentException">Empty span — an aggregate of
    /// nothing has no centre of mass.</exception>
    public static MassProperties Combine(ReadOnlySpan<MassProperties> parts)
    {
        if (parts.Length == 0)
            throw new ArgumentException("Need at least one part.", nameof(parts));
        MassProperties total = parts[0];
        total.Validate();
        for (int i = 1; i < parts.Length; i++)
            total = Combine(total, parts[i]);
        return total;
    }

    /// <summary>
    /// Throws when mass is non-finite or ≤ 0, or the centre of mass is
    /// non-finite. Does NOT require an invertible tensor — that is a
    /// vessel-level requirement, checked at the chokepoint where the aggregate
    /// is handed over (decision 10).
    /// </summary>
    public void Validate()
    {
        if (!double.IsFinite(MassKg) || MassKg <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MassKg), MassKg,
                "Mass must be finite and > 0.");
        if (!double.IsFinite(CenterOfMass.X) ||
            !double.IsFinite(CenterOfMass.Y) ||
            !double.IsFinite(CenterOfMass.Z))
            throw new ArgumentOutOfRangeException(nameof(CenterOfMass),
                CenterOfMass.ToString(), "Centre of mass must be finite.");
    }
}
