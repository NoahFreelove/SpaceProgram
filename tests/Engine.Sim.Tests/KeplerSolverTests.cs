using System;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

public class KeplerSolverTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.0001)]
    [InlineData(0.1)]
    [InlineData(0.5)]
    [InlineData(0.9)]
    [InlineData(0.99)]
    public void Elliptic_ResidualBelow1e12_AcrossMeanAnomalyRange(double e)
    {
        for (int k = -40; k <= 40; k++)
        {
            double m = k * 0.61;   // dense, irrational-ish coverage incl. multi-revolution
            double ecc = KeplerSolver.SolveEccentricAnomaly(m, e);
            double mWrapped = Math.IEEERemainder(m, 2.0 * Math.PI);
            double residual = ecc - e * Math.Sin(ecc) - mWrapped;
            Assert.True(Math.Abs(residual) < 1e-12, $"e={e}, M={m}: residual {residual}");
        }
    }

    [Fact]
    public void Elliptic_ZeroMeanAnomaly_GivesZero()
    {
        Assert.Equal(0.0, KeplerSolver.SolveEccentricAnomaly(0.0, 0.7));
    }

    [Fact]
    public void Elliptic_CircularOrbit_AnomalyEqualsMeanAnomaly()
    {
        Assert.Equal(1.234, KeplerSolver.SolveEccentricAnomaly(1.234, 0.0), 15);
    }

    [Theory]
    [InlineData(1.0001)]
    [InlineData(1.1)]
    [InlineData(1.5)]
    [InlineData(3.0)]
    [InlineData(10.0)]
    public void Hyperbolic_ResidualBelow1e12Relative_AcrossMeanAnomalyRange(double e)
    {
        for (int k = -25; k <= 25; k++)
        {
            double m = k * 2.3;   // spans deep incoming/outgoing legs
            double hyp = KeplerSolver.SolveHyperbolicAnomaly(m, e);
            double residual = e * Math.Sinh(hyp) - hyp - m;
            Assert.True(Math.Abs(residual) < 1e-12 * Math.Max(1.0, Math.Abs(m)),
                $"e={e}, M={m}: residual {residual}");
        }
    }

    [Fact]
    public void Hyperbolic_ZeroMeanAnomaly_GivesZero()
    {
        Assert.Equal(0.0, KeplerSolver.SolveHyperbolicAnomaly(0.0, 1.5));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void Elliptic_RejectsOutOfRangeEccentricity(double e)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => KeplerSolver.SolveEccentricAnomaly(1.0, e));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.9)]
    public void Hyperbolic_RejectsOutOfRangeEccentricity(double e)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => KeplerSolver.SolveHyperbolicAnomaly(1.0, e));
    }

    /// <summary>Just off escape speed the usual first guess throws Newton far out, and near periapsis rounding used to
    /// keep it from settling. Found by random changes to an authored encounter; any flight can pass through here.</summary>
    [Theory] [InlineData(true)] [InlineData(false)]
    public void NearlyParabolicOrbitsConverge(bool hyperbolic)
    {
        for (int i = 0; i <= 90; i++)
            for (int j = 0; j <= 180; j++)
            {
                double off = Math.Pow(10, -8.99 + i * .1), m = Math.Pow(10, -16 + j * .1), e = hyperbolic ? 1 + off : 1 - off;
                if (e < 0 || !hyperbolic && m > Math.PI) continue;
                double x = hyperbolic ? KeplerSolver.SolveHyperbolicAnomaly(m, e) : KeplerSolver.SolveEccentricAnomaly(m, e);
                // The residual without subtracting nearly equal numbers, turned into an error of the anomaly.
                double d = hyperbolic ? e - 1 : 1 - e, sine = hyperbolic ? Math.Sinh(x) : Math.Sin(x);
                double half = hyperbolic ? Math.Sinh(x / 2) : Math.Sin(x / 2), cube = 0, term = x;
                if (Math.Abs(x) < 1) for (int n = 1; n < 12; n++) cube += term *= x * x / ((2 * n) * (2 * n + 1)) * (hyperbolic ? 1 : -1); else cube = sine - x;
                double residual = d * sine + (hyperbolic ? cube : -cube) - m, slope = d * (hyperbolic ? Math.Cosh(x) : Math.Cos(x)) + 2 * half * half;
                Assert.True(Math.Abs(residual / slope) <= 1e-12 * Math.Max(1, Math.Abs(x)), $"M={m:R} e={e:R}: {x:R} is off by {residual / slope:E1}");
                Assert.Equal(-x, hyperbolic ? KeplerSolver.SolveHyperbolicAnomaly(-m, e) : KeplerSolver.SolveEccentricAnomaly(-m, e));
            }
    }
}
