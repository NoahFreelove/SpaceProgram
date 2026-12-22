using System;
using Engine.Core;
namespace Engine.Sim;

// Two vessels acting on each other: pushing, being moved out of one another, and becoming one rigid body.
public sealed partial class SimulationModeController
{
    /// <summary>
    /// Gives a PHYSICS vessel an impulse at a point, and another one the exact opposite at the same point, so the pair's
    /// linear and angular momentum do not change. Tick-boundary operation.
    /// </summary>
    /// <param name="against">The vessel that is pushed back, or null when the ground (or a craft standing on it) takes the reaction.</param>
    /// <param name="impulse">On <paramref name="vessel"/>, newton seconds, parent-inertial axes.</param>
    /// <param name="point">Where it acts, parent-relative metres.</param>
    /// <param name="twist">Extra angular impulse on <paramref name="vessel"/>, newton metre seconds, parent-inertial axes.</param>
    /// <exception cref="InvalidOperationException">A vessel is not in PHYSICS mode, or the two have different parents.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An argument is not finite.</exception>
    public void Push(Vessel vessel, Vessel? against, in Vec3d impulse, in Vec3d point, in Vec3d twist = default)
    {
        RequireFree(vessel); if (against is not null) RequirePair(vessel, against);
        double size = impulse.LengthSquared + point.LengthSquared + twist.LengthSquared;
        if (!double.IsFinite(size)) throw new ArgumentOutOfRangeException(nameof(impulse), "An impulse must be finite.");
        vessel.ApplyImpulseInternal(impulse, point, twist); against?.ApplyImpulseInternal(-impulse, point, -twist);
    }

    /// <summary>Moves two PHYSICS vessels apart by a vector, the lighter one further, so that their common centre of mass stays
    /// where it is. For taking overlapping hulls out of one another; velocities are untouched.</summary>
    /// <param name="separation">How much further <paramref name="vessel"/> ends up from <paramref name="other"/>, metres.</param>
    public void MoveApart(Vessel vessel, Vessel? other, in Vec3d separation)
    {
        RequireFree(vessel); if (other is not null) RequirePair(vessel, other);
        if (!(separation.Length <= 10000)) throw new ArgumentOutOfRangeException(nameof(separation));
        double share = other is null ? 1 : other.MassKg / (vessel.MassKg + other.MassKg);
        vessel.ShiftInternal(separation * share, separation * share, Vec3d.Zero);
        Vec3d back = separation * (share - 1); other?.ShiftInternal(back, back, Vec3d.Zero);
    }

    /// <summary>
    /// Makes two PHYSICS vessels one rigid body: <paramref name="vessel"/> keeps flying with the mass of both and
    /// <paramref name="other"/> is removed. Position, velocity and spin follow from the pair's common centre of mass, linear
    /// momentum and angular momentum, all of which are conserved to rounding; whatever they still moved against each other is lost
    /// as heat, as it must be. The attitude stays that of <paramref name="vessel"/>.
    /// </summary>
    /// <param name="joined">Rigid properties of the pair in the body frame of <paramref name="vessel"/>.</param>
    /// <exception cref="ArgumentException">The joined mass is not the sum of the two, or its inertia is singular or missing.</exception>
    public void Join(Vessel vessel, Vessel other, in MassProperties joined)
    {
        RequirePair(vessel, other); joined.Validate();
        double mass = vessel.MassKg + other.MassKg;
        if (Math.Abs(joined.MassKg - mass) > 1e-9 * mass) throw new ArgumentException($"The pair weighs {mass} kg, not {joined.MassKg} kg.", nameof(joined));
        if (joined.InertiaAboutCom is not { IsInvertible: true } inertia) throw new ArgumentException("A joined craft needs a regular inertia tensor.",
            nameof(joined));
        double share = other.MassKg / mass;
        Vec3d apart = other.PhysicsPosition - vessel.PhysicsPosition, drift = other.PhysicsVelocity - vessel.PhysicsVelocity;
        // Σ m·(r − c)×(v − u) of two bodies is the reduced mass times their relative position and velocity.
        Vec3d momentum = Vec3d.Cross(apart, drift) * (vessel.MassKg * share) + vessel.SpinMomentum() + other.SpinMomentum();
        Vec3d before = other.PreviousPhysicsPosition - vessel.PreviousPhysicsPosition;
        vessel.ShiftInternal(apart * share, before * share, drift * share);
        vessel.SetMassPropertiesInternal(joined.MassKg, null); vessel.SetRigidPropertiesInternal(joined.CenterOfMass, joined.InertiaAboutCom);
        vessel.SetSpinInternal(inertia.Solve(vessel.Orientation.Conjugate().Rotate(momentum)));
        Remove(other);
    }

    /// <summary>Gives a vessel another name, for one that is flown from a different part of itself from now on.</summary>
    /// <exception cref="ArgumentException">The name is empty or another vessel has it.</exception>
    public void Rename(Vessel vessel, string name)
    {
        RequireRegistered(vessel); if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A vessel needs a name.", nameof(name));
        foreach (var other in Vessels) if (!ReferenceEquals(other, vessel)
            && other.Name == name) throw new ArgumentException($"Vessel '{name}' already registered.", nameof(name));
        vessel.Name = name; RescheduleTransition(vessel);
    }

    private void RequireFree(Vessel vessel)
    {
        RequireRegistered(vessel);
        if (vessel.Mode != VesselMode.Physics) throw new InvalidOperationException($"'{vessel.Name}' is not in physics mode; only integrated vessels can be pushed.");
    }
    private void RequirePair(Vessel a, Vessel b)
    {
        RequireFree(a); RequireFree(b);
        if (ReferenceEquals(a, b)) throw new ArgumentException("A vessel cannot act on itself.");
        if (!ReferenceEquals(a.Parent, b.Parent)) throw new InvalidOperationException($"'{a.Name}' and '{b.Name}' belong to different worlds.");
    }
}
