using System;
using System.Reflection;
using System.Text.Json;
using Engine.Core;
using Xunit;

namespace Engine.Sim.Tests;

// Numerical kernel pins precede the public controller integration. As in
// the existing transaction tests, reflection keeps internals non-public.
public class NBodySolverTests
{
    private static readonly Type SolverType = typeof(MoonFormation).Assembly.GetType("Engine.Sim.AdaptiveNBodySolver")!;
    private static object New(double[] mu, double[] radii, double[] state) =>
        Activator.CreateInstance(SolverType, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [mu, radii, state, .02, 0.0, 0L, new NBodyWindowOptions(), null, null], null)!;
    private static object? Call(object solver, string method, params object?[] args) =>
        SolverType.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(solver, args);
    private static void Advance(object solver, long tick) => Call(solver, "AdvanceTo", tick);
    private static double[] State(object solver, long tick) => (double[])Call(solver, "RootStateAt", (double)tick)!;
    private static string Save(object solver)
    {
        object checkpoint = Call(solver, "Capture")!;
        return JsonSerializer.Serialize(checkpoint, checkpoint.GetType());
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.7)]
    [InlineData(0.99)]
    [InlineData(1.01)]
    [InlineData(1.5)]
    public void RelativeTrajectoryMatchesIndependentKeplerSolution(double eccentricity)
    {
        const double mu = 1.01e14;
        var orbit = new OrbitalElements(eccentricity < 1 ? 1e7 : -1e7,
            eccentricity, 0, 0, 0, eccentricity < 1 ? .3 : -1, 0, mu);
        var initial = OrbitalMechanics.ToStateVectors(orbit, 0);
        double[] state = [0, 0, 0, 0, 0, 0,
            initial.Position.X, initial.Position.Y, initial.Position.Z,
            initial.Velocity.X, initial.Velocity.Y, initial.Velocity.Z];
        object solver = New([1e14, 1e12], [1, 1], state);
        const long tick = 500000;
        Advance(solver, tick);
        double[] actual = State(solver, tick);
        Vec3d position = new(actual[6] - actual[0], actual[7] - actual[1], actual[8] - actual[2]);
        var expected = OrbitalMechanics.ToStateVectors(orbit, tick * .02);
        Assert.True((position - expected.Position).Length / expected.Position.Length < 1e-7);
    }

    [Fact]
    public void RequestPartitionAndSerializedCheckpointPreserveAllBits()
    {
        double[] initial = [0, 0, 0, 0, 0, 0, 1e7, 0, 0, 0, Math.Sqrt(1.01e14 / 1e7), 0];
        object whole = New([1e14, 1e12], [1, 1], initial);
        object split = New([1e14, 1e12], [1, 1], initial);
        Advance(whole, 12345);
        for (long tick = 1; tick <= 12345; tick++) Advance(split, tick);
        Assert.Equal(Save(whole), Save(split));

        object middle = New([1e14, 1e12], [1, 1], initial);
        Advance(middle, 5432);
        object checkpoint = Call(middle, "Capture")!;
        string json = JsonSerializer.Serialize(checkpoint, checkpoint.GetType());
        object decoded = JsonSerializer.Deserialize(json, checkpoint.GetType())!;
        object restored = SolverType.GetMethod("Restore", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [decoded, .02, 0.0, 0L, new NBodyWindowOptions(), null, null])!;
        Assert.Equal(json, Save(restored));
        Advance(restored, 12345);
        Assert.Equal(Save(whole), Save(restored));
    }

    [Fact]
    public void LargeRootFrameTranslationPreservesRelativeEncounter()
    {
        double[] initial = [0, 0, 0, 0, 0, 0, 1e7, 0, 0, 0, Math.Sqrt(1.01e14 / 1e7), 0];
        double[] translated = (double[])initial.Clone();
        for (int body = 0; body < 2; body++)
        {
            translated[body * 6] += 1e12;
            translated[body * 6 + 1] -= 1e12;
            translated[body * 6 + 2] += 1e12;
        }
        object a = New([1e14, 1e12], [1, 1], initial);
        object b = New([1e14, 1e12], [1, 1], translated);
        Advance(a, 50000); Advance(b, 50000);
        double[] sa = State(a, 50000), sb = State(b, 50000);
        for (int axis = 0; axis < 3; axis++)
            Assert.True(Math.Abs((sa[axis + 6] - sa[axis]) - (sb[axis + 6] - sb[axis])) < .001);
    }

    [Fact]
    public void FractionalPredictionKeepsTheRequestedIntervalAndDoesNotMutateContinuation()
    {
        object solver = New([1e4, 1e4], [10, 10], [0, 0, 0, 0, 0, 0, 100, 0, 0, -12000, 0, 0]);
        string before = Save(solver);
        double[] state = (double[])Call(solver, "SampleRootState", .1)!;
        Assert.InRange(state[6] - state[0], 75.99, 76.01);
        Assert.Equal(before, Save(solver));
    }

    [Fact]
    public void ContinuousContactDetectsTwelveKilometersPerSecondPassWithinOneTick()
    {
        object solver = New([1e-10, 1e-10], [1, 1], [0, 0, 0, 0, 0, 0, 100, 0, 0, -12000, 0, 0]);
        Advance(solver, 1);
        long contactTick = (long)SolverType.GetProperty("ContactTick", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(solver)!;
        Assert.Equal(1, contactTick);
        double[] state = State(solver, 1);
        // Endpoints alone would be 100 m and 140 m apart, missing the hit.
        Assert.InRange(Math.Abs(state[6] - state[0]), 1.999, 2.003);
        Assert.True(Math.Abs(100 - 12000 * .02) > 2);
        // Continued requests cannot carry an unresolved contact through itself.
        Advance(solver, 100);
        Assert.Equal(1L, SolverType.GetProperty("RequestedTick", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(solver));
        Assert.Equal(state, State(solver, 100));
    }
}
