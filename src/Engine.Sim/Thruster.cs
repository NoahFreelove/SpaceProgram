using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// One force application point on a vessel, body-fixed. This is the engine's
/// ENTIRE notion of an engine: no fuel, no ignition sequence, no gimbal — the
/// game moves <see cref="Throttle"/>, and if it wants gimballing it re-mounts
/// the thruster through the chokepoint. Design record:
/// docs/PROPOSAL-PHASE-10-ATTITUDE.md.
/// </summary>
/// <param name="Position">Mount point in the body frame, meters, measured from
/// the body-frame ORIGIN — not from the centre of mass. The torque arm is
/// computed against the LIVE centre of mass, which moves as tanks drain.</param>
/// <param name="Direction">Unit direction, body frame, of the FORCE ON THE
/// VESSEL (i.e. where the nozzle points, negated).</param>
/// <param name="MaxThrustNewtons">Thrust at full throttle, N, ≥ 0.</param>
/// <param name="ExhaustVelocity">Effective vₑ for THIS thruster, m/s, &gt; 0.
/// Per-thruster because RCS and a main engine differ ~3× in Isp, and one
/// vessel-wide vₑ would silently mis-bill propellant whenever both fire
/// (ratified decision 5).</param>
/// <param name="Throttle">Commanded throttle in [0, 1]. Moved by
/// <see cref="Vessel.SetThrottle"/>, not by re-mounting.</param>
public readonly record struct Thruster(
    Vec3d Position,
    Vec3d Direction,
    double MaxThrustNewtons,
    double ExhaustVelocity,
    double Throttle)
{
    /// <summary>A mounted thruster at rest — throttle 0.</summary>
    public Thruster(in Vec3d position, in Vec3d direction, double maxThrustNewtons, double exhaustVelocity)
        : this(position, direction, maxThrustNewtons, exhaustVelocity, 0.0)
    {
    }

    /// <summary>Current force magnitude, N: <see cref="MaxThrustNewtons"/> ×
    /// <see cref="Throttle"/>.</summary>
    public double ThrustNewtons => MaxThrustNewtons * Throttle;

    /// <summary>Current mass flow, kg/s, ≥ 0: T/vₑ.</summary>
    public double MassFlow => ThrustNewtons / ExhaustVelocity;

    /// <summary>
    /// Throws when the mount is not physically usable: non-finite or negative
    /// thrust, non-positive vₑ, throttle outside [0, 1], or a direction that is
    /// not unit length (1e-9 tolerance — the same rule
    /// <see cref="BodyRotation.Validate"/> applies to spin axes).
    /// </summary>
    public void Validate()
    {
        if (!double.IsFinite(MaxThrustNewtons) || MaxThrustNewtons < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxThrustNewtons), MaxThrustNewtons,
                "Thruster max thrust must be finite and >= 0.");
        if (!double.IsFinite(ExhaustVelocity) || ExhaustVelocity <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(ExhaustVelocity), ExhaustVelocity,
                "Thruster exhaust velocity must be finite and > 0.");
        if (!double.IsFinite(Throttle) || Throttle < 0.0 || Throttle > 1.0)
            throw new ArgumentOutOfRangeException(nameof(Throttle), Throttle,
                "Throttle must be within [0, 1].");
        if (!double.IsFinite(Position.X) || !double.IsFinite(Position.Y) || !double.IsFinite(Position.Z))
            throw new ArgumentOutOfRangeException(nameof(Position), Position.ToString(),
                "Thruster position must be finite.");
        if (Math.Abs(Direction.Length - 1.0) > 1e-9)
            throw new ArgumentOutOfRangeException(nameof(Direction), Direction.ToString(),
                $"Thruster direction must be unit length (got {Direction.Length}).");
    }
}
