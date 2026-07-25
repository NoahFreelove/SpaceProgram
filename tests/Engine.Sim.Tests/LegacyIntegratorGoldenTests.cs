using System;
using System.Text;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 10 acceptance (h): the pre-Phase-10 linear integrator, pinned to
/// EXACT bits. Phase 10 routes the Phase 4/7 overloads through a shared core
/// that also carries attitude, so "the old path is unchanged" cannot be
/// checked by comparing it against the new one — that would be circular. These
/// constants were captured from the build at commit 832e4a8, BEFORE
/// PhysicsIntegrator was touched, by running <see cref="Capture"/>.
/// </summary>
public class LegacyIntegratorGoldenTests
{
    private const double Mu = 3.986004418e14;

    /// <summary>Regenerate the constants below. Flip to [Fact] and read the
    /// failure text; it prints round-trippable doubles.</summary>
    [Fact(Skip = "Generator — see the class remarks.")]
    public void Capture()
    {
        var sb = new StringBuilder();
        foreach ((string name, PhysicsIntegrator.PhysicsState result) in Cases())
            sb.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{name}: P=({result.Position.X:R}, {result.Position.Y:R}, {result.Position.Z:R}) " +
                $"V=({result.Velocity.X:R}, {result.Velocity.Y:R}, {result.Velocity.Z:R}) " +
                $"M={result.Mass:R}"));
        Assert.Fail(sb.ToString());
    }

    /// <summary>The three regimes the linear path has: coasting, thrusting
    /// with mass depletion, and thrusting inside an atmosphere.</summary>
    private static (string, PhysicsIntegrator.PhysicsState)[] Cases()
    {
        var start = new PhysicsIntegrator.PhysicsState(
            new Vec3d(6.778e6, 1234.5, -4321.0),
            new Vec3d(12.5, 7669.0, -3.25),
            2000.0);
        var thrustDir = new Vec3d(0.3, 0.8, -0.5).Normalized();
        var atmosphere = new AtmosphereModel(1.225, 8500.0, 140000.0, "N2/O2");
        var drag = new PhysicsIntegrator.DragEnvironment(
            atmosphere, 6.371e6, new Vec3d(0.0, 7.2921159e-5, 0.0), 12.5);

        // 80 km up and descending fast: the drag case must actually be INSIDE
        // the atmosphere, or it silently degenerates into the vacuum case.
        var reentry = new PhysicsIntegrator.PhysicsState(
            new Vec3d(6.451e6, 1234.5, -4321.0),
            new Vec3d(-1900.0, 7100.0, 15.0),
            2000.0);

        return [
            ("coast", Run(start, thrustDir, 0.0, null)),
            ("burn", Run(start, thrustDir, 4500.0, null)),
            ("drag", Run(reentry, thrustDir, 4500.0, drag)),
        ];

        static PhysicsIntegrator.PhysicsState Run(
            PhysicsIntegrator.PhysicsState state, in Vec3d dir, double thrust,
            in PhysicsIntegrator.DragEnvironment? drag)
        {
            for (int i = 0; i < 50; i++)
                state = PhysicsIntegrator.Step(state, Mu, dir, thrust, 3000.0, drag, 0.02);
            return state;
        }
    }

    [Fact]
    public void Coast_IsBitIdenticalToPrePhase10()
    {
        PhysicsIntegrator.PhysicsState s = Cases()[0].Item2;
        Assert.Equal(6778008.161858691, s.Position.X);
        Assert.Equal(8903.497573745988, s.Position.Y);
        Assert.Equal(-4324.2472337272475, s.Position.Z);
        Assert.Equal(3.823724530253082, s.Velocity.X);
        Assert.Equal(7668.993511364818, s.Velocity.Y);
        Assert.Equal(-3.2444667673861334, s.Velocity.Z);
        Assert.Equal(2000.0, s.Mass);
    }

    [Fact]
    public void Burn_IsBitIdenticalToPrePhase10()
    {
        PhysicsIntegrator.PhysicsState s = Cases()[1].Item2;
        Assert.Equal(6778008.502870506, s.Position.X);
        Assert.Equal(8904.406938308783, s.Position.Y);
        Assert.Equal(-4324.815586578994, s.Position.Z);
        Assert.Equal(4.505833613263687, s.Velocity.X);
        Assert.Equal(7670.812467751566, s.Velocity.Y);
        Assert.Equal(-4.381314509096893, s.Velocity.Z);
        Assert.Equal(1998.5000000000014, s.Mass);
    }

    [Fact]
    public void Drag_IsBitIdenticalToPrePhase10()
    {
        PhysicsIntegrator.PhysicsState s = Cases()[2].Item2;
        Assert.Equal(6449097.913573853, s.Position.X);
        Assert.Equal(8326.590088109282, s.Position.Y);
        Assert.Equal(-4307.167324958185, s.Position.Z);
        Assert.Equal(-1903.990650561623, s.Velocity.X);
        Assert.Equal(7083.509517890943, s.Velocity.Y);
        Assert.Equal(12.62012397349597, s.Velocity.Z);
        Assert.Equal(1998.5000000000014, s.Mass);
    }
}
