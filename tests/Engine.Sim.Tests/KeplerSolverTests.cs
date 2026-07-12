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
}
