using System;
using System.Text.Json.Serialization;

namespace Engine.Sim;

/// <summary>SI-unit error bounds and maximum lifetime for a bounded
/// n-body window. Values must be finite and positive; lifetime cannot
/// exceed 1e8 seconds. A window contains at most 32 massive bodies.</summary>
/// <param name="CollideOnContact">What touches in this window is dealt with by <see cref="GiantImpact"/>, without anybody being asked.
/// A window like this also ends by itself.</param>
public sealed record NBodyWindowOptions(
    double RelativeTolerance = 1e-10,
    double AbsolutePositionToleranceMeters = 1e-3,
    double AbsoluteVelocityToleranceMetersPerSecond = 1e-6,
    double MaxWindowSimSeconds = 1e8,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CollideOnContact = false)
{
    internal void Validate(double fixedDt)
    {
        if (!double.IsFinite(RelativeTolerance) || RelativeTolerance <= 0 ||
            !double.IsFinite(AbsolutePositionToleranceMeters) || AbsolutePositionToleranceMeters <= 0 ||
            !double.IsFinite(AbsoluteVelocityToleranceMetersPerSecond) || AbsoluteVelocityToleranceMetersPerSecond <= 0)
            throw new ArgumentOutOfRangeException(nameof(NBodyWindowOptions), "nbody-invalid-tolerance: tolerances must be finite and positive.");
        if (!double.IsFinite(MaxWindowSimSeconds) || MaxWindowSimSeconds < fixedDt || MaxWindowSimSeconds > 1e8)
            throw new ArgumentOutOfRangeException(nameof(MaxWindowSimSeconds), "nbody-window-too-long: lifetime must cover at least one tick and cannot exceed 1e8 seconds.");
    }
}
