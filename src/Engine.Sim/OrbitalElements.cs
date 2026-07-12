using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Classical Keplerian elements relative to a parent body: (a, e, i, Ω, ω,
/// M₀ + epoch, μ of parent) — the contract's rails representation. SI units,
/// radians (Invariant 8). Immutable: on rails, propagation never rewrites
/// elements; state at time t is derived by evaluation (Phase 2 acceptance a
/// holds by construction).
/// </summary>
/// <remarks>
/// <para>
/// Regimes: elliptic (0 ≤ e &lt; 1, a &gt; 0) and hyperbolic (e &gt; 1,
/// a &lt; 0). Parabolic (|e − 1| &lt; 1e-9) is unsupported and rejected by
/// <see cref="Validate"/> — patched conics never require exactly-parabolic
/// arcs, and the maths there is numerically hostile (PRECISION.md §11).
/// </para>
/// <para>
/// Angles: inclination from the world X–Z plane (the ecliptic; world is
/// Y-up), ascending node measured in X–Z from +X, both per the
/// orbital↔world frame mapping in PRECISION.md §11. M₀ is the mean anomaly
/// (elliptic or hyperbolic per regime) at <see cref="EpochSeconds"/>.
/// </para>
/// </remarks>
/// <param name="SemiMajorAxis">a, meters. Positive elliptic, negative hyperbolic.</param>
/// <param name="Eccentricity">e, dimensionless.</param>
/// <param name="Inclination">i, radians, [0, π].</param>
/// <param name="LongitudeOfAscendingNode">Ω, radians.</param>
/// <param name="ArgumentOfPeriapsis">ω, radians.</param>
/// <param name="MeanAnomalyAtEpoch">M₀, radians.</param>
/// <param name="EpochSeconds">Absolute sim time t₀ the anomaly refers to, seconds.</param>
/// <param name="GravitationalParameter">μ of the PARENT body, m³/s².</param>
public readonly record struct OrbitalElements(
    double SemiMajorAxis,
    double Eccentricity,
    double Inclination,
    double LongitudeOfAscendingNode,
    double ArgumentOfPeriapsis,
    double MeanAnomalyAtEpoch,
    double EpochSeconds,
    double GravitationalParameter)
{
    /// <summary>True for the open (e &gt; 1) regime.</summary>
    public bool IsHyperbolic => Eccentricity > 1.0;

    /// <summary>n = √(μ/|a|³), radians/second. Valid in both regimes.</summary>
    public double MeanMotion =>
        Math.Sqrt(GravitationalParameter /
                  Math.Abs(SemiMajorAxis * SemiMajorAxis * SemiMajorAxis));

    /// <summary>Orbital period, seconds; +∞ for hyperbolic orbits.</summary>
    public double Period => IsHyperbolic ? double.PositiveInfinity : 2.0 * Math.PI / MeanMotion;

    /// <summary>Semi-latus rectum p = a(1 − e²), meters. Positive in both regimes.</summary>
    public double SemiLatusRectum => SemiMajorAxis * (1.0 - Eccentricity * Eccentricity);

    /// <summary>Periapsis distance a(1 − e), meters. Positive in both regimes.</summary>
    public double PeriapsisRadius => SemiMajorAxis * (1.0 - Eccentricity);

    /// <summary>Apoapsis distance a(1 + e), meters; +∞ for hyperbolic orbits.</summary>
    public double ApoapsisRadius =>
        IsHyperbolic ? double.PositiveInfinity : SemiMajorAxis * (1.0 + Eccentricity);

    /// <summary>
    /// Mean anomaly at absolute time t: M₀ + n·(t − t₀), one multiply-add —
    /// never incremented, so warp-order cannot change it (Invariant 5
    /// discipline applied to anomalies). Unwrapped; consumers use trig.
    /// </summary>
    public double MeanAnomalyAt(double timeSeconds) =>
        MeanAnomalyAtEpoch + MeanMotion * (timeSeconds - EpochSeconds);

    /// <summary>Throws when the elements are outside the supported domain:
    /// non-finite members, e &lt; 0, the parabolic band |e − 1| &lt; 1e-9,
    /// a-sign inconsistent with regime, or μ ≤ 0.</summary>
    public void Validate()
    {
        if (!double.IsFinite(SemiMajorAxis) || !double.IsFinite(Eccentricity) ||
            !double.IsFinite(Inclination) || !double.IsFinite(LongitudeOfAscendingNode) ||
            !double.IsFinite(ArgumentOfPeriapsis) || !double.IsFinite(MeanAnomalyAtEpoch) ||
            !double.IsFinite(EpochSeconds) || !double.IsFinite(GravitationalParameter))
            throw new InvalidOperationException("Orbital elements contain non-finite values.");
        if (Eccentricity < 0.0)
            throw new InvalidOperationException($"Negative eccentricity {Eccentricity}.");
        if (Math.Abs(Eccentricity - 1.0) < 1e-9)
            throw new InvalidOperationException(
                $"Parabolic orbits (e = {Eccentricity}) are unsupported (PRECISION.md §11).");
        if (GravitationalParameter <= 0.0)
            throw new InvalidOperationException($"Non-positive mu {GravitationalParameter}.");
        if (Eccentricity < 1.0 && SemiMajorAxis <= 0.0)
            throw new InvalidOperationException(
                $"Elliptic orbit (e = {Eccentricity}) requires a > 0, got {SemiMajorAxis}.");
        if (Eccentricity > 1.0 && SemiMajorAxis >= 0.0)
            throw new InvalidOperationException(
                $"Hyperbolic orbit (e = {Eccentricity}) requires a < 0, got {SemiMajorAxis}.");
    }
}

/// <summary>Parent-relative position and velocity at one instant (meters,
/// meters/second). The output of rails evaluation and the input to element
/// recovery; never stored as authoritative state on rails.</summary>
public readonly record struct OrbitalState(Vec3d Position, Vec3d Velocity);
