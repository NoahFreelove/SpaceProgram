using System;

namespace Engine.Sim;

/// <summary>
/// Kepler equation solvers, elliptic and hyperbolic. Newton iteration with
/// robust initial guesses; convergence criteria documented in
/// PRECISION.md §10. Deterministic: same inputs produce bit-identical
/// outputs (fixed iteration policy, no early heuristics), and
/// non-convergence throws rather than returning garbage.
/// </summary>
public static class KeplerSolver
{
    private const double TwoPi = 2.0 * Math.PI;
    private const int MaxIterations = 64;
    private const double StepTolerance = 1e-13;   // on |ΔE| relative to max(1, |E|)

    /// <summary>
    /// Solves E − e·sin(E) = M for the eccentric anomaly E, elliptic regime
    /// (0 ≤ e &lt; 1). M is reduced to [−π, π] first (Danby's guess expects
    /// it; only trig of E is ever consumed, so branch choice is free).
    /// Guess: E₀ = M + 0.85·e·sign(sin M) (Danby 1987).
    /// </summary>
    public static double SolveEccentricAnomaly(double meanAnomalyRadians, double eccentricity)
    {
        if (!(eccentricity >= 0.0) || eccentricity >= 1.0)
            throw new ArgumentOutOfRangeException(nameof(eccentricity), eccentricity,
                "Elliptic solver requires 0 <= e < 1.");
        if (!double.IsFinite(meanAnomalyRadians))
            throw new ArgumentOutOfRangeException(nameof(meanAnomalyRadians));

        double m = Math.IEEERemainder(meanAnomalyRadians, TwoPi);
        double sinM = Math.Sin(m);
        double e = eccentricity;
        double anomaly = m + 0.85 * e * Math.Sign(sinM);

        for (int i = 0; i < MaxIterations; i++)
        {
            double f = anomaly - e * Math.Sin(anomaly) - m;
            double fPrime = 1.0 - e * Math.Cos(anomaly);   // ≥ 1 − e > 0
            double step = f / fPrime;
            anomaly -= step;
            if (Math.Abs(step) <= StepTolerance * Math.Max(1.0, Math.Abs(anomaly)))
                return anomaly;
        }
        throw new InvalidOperationException(
            $"Kepler (elliptic) failed to converge: M={meanAnomalyRadians}, e={eccentricity}.");
    }

    /// <summary>
    /// Solves e·sinh(H) − H = M for the hyperbolic anomaly H (e &gt; 1).
    /// Guess: H₀ = asinh(M/e) — exact as e→∞, monotone-safe everywhere;
    /// f′ = e·cosh(H) − 1 ≥ e − 1 &gt; 0 keeps Newton well-conditioned.
    /// </summary>
    public static double SolveHyperbolicAnomaly(double meanAnomalyRadians, double eccentricity)
    {
        if (!(eccentricity > 1.0))
            throw new ArgumentOutOfRangeException(nameof(eccentricity), eccentricity,
                "Hyperbolic solver requires e > 1.");
        if (!double.IsFinite(meanAnomalyRadians))
            throw new ArgumentOutOfRangeException(nameof(meanAnomalyRadians));

        double e = eccentricity;
        double anomaly = Math.Asinh(meanAnomalyRadians / e);

        for (int i = 0; i < MaxIterations; i++)
        {
            double f = e * Math.Sinh(anomaly) - anomaly - meanAnomalyRadians;
            double fPrime = e * Math.Cosh(anomaly) - 1.0;
            double step = f / fPrime;
            anomaly -= step;
            if (Math.Abs(step) <= StepTolerance * Math.Max(1.0, Math.Abs(anomaly)))
                return anomaly;
        }
        throw new InvalidOperationException(
            $"Kepler (hyperbolic) failed to converge: M={meanAnomalyRadians}, e={eccentricity}.");
    }
}
