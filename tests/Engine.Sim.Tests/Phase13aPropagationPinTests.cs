using System;
using System.Globalization;
using System.IO;
using System.Text;
using Engine.Core;
using Engine.Sim;
using Xunit;

namespace Engine.Sim.Tests;

/// <summary>
/// Phase 13a acceptance (f): BEFORE any body becomes mutable, pin that an
/// unmutated system propagates bit-identically to today's (pre-13a)
/// behavior. Loads the real Phase 11 demo system, advances a
/// <see cref="SimClock"/> by an exact tick count to 100 years of sim time
/// (Invariant 5 — no <c>t += dt</c>), and compares every body's absolute
/// position and velocity against constants captured from commit
/// <c>fc13a9c</c> (see <c>tools/gen_phase13a_propagation_pin.md</c>) via
/// <see cref="BitConverter.DoubleToInt64Bits"/> — exact bits, no tolerance.
/// Later Phase 13a tasks that touch <see cref="CelestialBody"/> must keep
/// this green; a mismatch means the rails propagation path itself moved,
/// not just that mutability was added.
/// </summary>
public class Phase13aPropagationPinTests
{
    /// <summary>Same resolution existing tests use for the Content-linked
    /// Demo.Phase11 system file (see <c>SystemValidationTests</c>).</summary>
    private static readonly string SystemJsonPath =
        Path.Combine(AppContext.BaseDirectory, "testdata", "phase11-system.json");

    /// <summary>dt convention every other Sim test uses.</summary>
    private const double FixedDeltaTime = 0.02;

    /// <summary>100 Julian years, seconds (task brief, verbatim).</summary>
    private const double HundredYearsSeconds = 3155760000.0;

    /// <summary>
    /// Evidence generator (house pattern: <c>AttitudeEvidence.Generate</c>,
    /// <c>LegacyIntegratorGoldenTests.Capture</c>). Skipped by default; flip
    /// to <c>[Fact]</c> and read the failure text to regenerate the
    /// constants below. Run once on unmodified main at commit
    /// <c>fc13a9c</c> to produce the values pinned in
    /// <see cref="UnmutatedSystem_100YearPropagation_BitIdenticalToPhase12"/>.
    /// </summary>
    [Fact(Skip = "Evidence generator — flip to [Fact] and read the failure text.")]
    public void Generate()
    {
        StarSystem system = StarSystem.LoadFromJsonFile(SystemJsonPath);
        var clock = new SimClock(FixedDeltaTime);
        long ticks = checked((long)(HundredYearsSeconds / FixedDeltaTime));
        Assert.Equal(HundredYearsSeconds, ticks * FixedDeltaTime);
        clock.Advance(ticks);
        Assert.Equal(HundredYearsSeconds, clock.CurrentSeconds);

        var sb = new StringBuilder();
        sb.AppendLine("=== Phase 13a propagation pin — measured on this machine ===");
        sb.AppendLine($"ticks = {ticks}, dt = {R(FixedDeltaTime)}, t = {R(clock.CurrentSeconds)}");
        foreach (CelestialBody body in system.Bodies)
        {
            OrbitalState state = body.AbsoluteState(clock.CurrentSeconds);
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{body.Name}: P=({R(state.Position.X)}, {R(state.Position.Y)}, {R(state.Position.Z)}) " +
                $"V=({R(state.Velocity.X)}, {R(state.Velocity.Y)}, {R(state.Velocity.Z)})"));
        }
        Assert.Fail(sb.ToString());
    }

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reference constants captured from <see cref="Generate"/> on
    /// unmutated main, commit <c>fc13a9c</c> (2026-08-02) — see
    /// <c>tools/gen_phase13a_propagation_pin.md</c>.
    /// </summary>
    [Fact]
    public void UnmutatedSystem_100YearPropagation_BitIdenticalToPhase12()
    {
        StarSystem system = StarSystem.LoadFromJsonFile(SystemJsonPath);
        var clock = new SimClock(FixedDeltaTime);
        long ticks = checked((long)(HundredYearsSeconds / FixedDeltaTime));

        // Invariant 5: tick math is exact, not accumulated. 100 years / 0.02 s
        // is an exact integer number of ticks, and multiplying back out
        // reproduces the 100-year mark to the bit.
        Assert.Equal(157_788_000_000L, ticks);
        Assert.Equal(BitConverter.DoubleToInt64Bits(HundredYearsSeconds),
                     BitConverter.DoubleToInt64Bits(ticks * FixedDeltaTime));

        clock.Advance(ticks);
        Assert.Equal(BitConverter.DoubleToInt64Bits(HundredYearsSeconds),
                     BitConverter.DoubleToInt64Bits(clock.CurrentSeconds));
        double t = clock.CurrentSeconds;   // the clock-advanced time, not the raw constant

        AssertBody(system, t, "Helios",
            0.0, 0.0, 0.0,
            0.0, 0.0, 0.0);
        AssertBody(system, t, "Hermia",
            37282463811.708496, -7650637614.332462, 51733368054.17964,
            29813.049897534405, -215.656763712484, -30856.54571741518);
        AssertBody(system, t, "Venera",
            -18521774237.108784, 2604851919.896756, -72025701854.28255,
            -41010.87257616186, 2066.6653304183587, 10543.881563917912);
        AssertBody(system, t, "Terra",
            -24602058007.2019, 0.0, -145031894334.23483,
            -29854.123821906058, 0.0, 5093.350282610124);
        AssertBody(system, t, "Luna",
            -24310122528.753265, -33074633.46026846, -145255338401.3503,
            -30529.16656639339, 7.4715651161006775, 4276.6069495072825);
        AssertBody(system, t, "Selene",
            -24547783089.36369, -31470063.58028205, -144929066653.51413,
            -28298.58243708255, -290.33143935888864, 4203.116426092699);
        AssertBody(system, t, "Ares",
            89557051654.9382, 2148068810.259923, -207675785335.67755,
            -21328.382577022767, 768.8164728381709, -11654.644997125404);
        AssertBody(system, t, "Zeus",
            -766068019661.7704, 18350440264.2177, 281695497761.3489,
            4351.752656059602, -48.90023696691765, 11649.445414235208);
        AssertBody(system, t, "Io-like",
            -766233001107.918, 18350090330.911373, 282084312441.17804,
            20307.513801092264, -54.92957487925628, 18348.707952476652);

        static void AssertBody(
            StarSystem system, double t, string name,
            double px, double py, double pz,
            double vx, double vy, double vz)
        {
            OrbitalState state = system[name].AbsoluteState(t);
            AssertBit(px, state.Position.X, $"{name}.Position.X");
            AssertBit(py, state.Position.Y, $"{name}.Position.Y");
            AssertBit(pz, state.Position.Z, $"{name}.Position.Z");
            AssertBit(vx, state.Velocity.X, $"{name}.Velocity.X");
            AssertBit(vy, state.Velocity.Y, $"{name}.Velocity.Y");
            AssertBit(vz, state.Velocity.Z, $"{name}.Velocity.Z");
        }

        static void AssertBit(double expected, double actual, string label)
        {
            Assert.True(
                BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
                $"{label}: expected {expected:R}, got {actual:R}");
        }
    }
}
