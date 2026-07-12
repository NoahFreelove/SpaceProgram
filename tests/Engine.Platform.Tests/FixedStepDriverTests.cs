using System;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

public class FixedStepDriverTests
{
    private const double Dt = 0.02;

    [Fact]
    public void Advance_WholeTicksPlusResidual()
    {
        var driver = new FixedStepDriver(Dt);

        int ticks = driver.Advance(0.05);   // 2 ticks + 0.01 residual

        Assert.Equal(2, ticks);
        Assert.Equal(0.5, driver.Alpha, 9); // 0.01 / 0.02
    }

    [Fact]
    public void ShortFrames_AccumulateAcrossCalls()
    {
        var driver = new FixedStepDriver(Dt);

        Assert.Equal(0, driver.Advance(0.015));  // under one dt: no tick yet
        Assert.Equal(1, driver.Advance(0.015));  // 0.03 total: one tick, 0.01 left
        Assert.Equal(0.5, driver.Alpha, 9);
    }

    [Fact]
    public void ExactMultiples_LeaveZeroResidual()
    {
        var driver = new FixedStepDriver(0.25);  // exactly representable dt

        Assert.Equal(4, driver.Advance(1.0));
        Assert.Equal(0.0, driver.Alpha);
    }

    [Fact]
    public void Alpha_AlwaysInZeroToOne()
    {
        var driver = new FixedStepDriver(Dt);
        var rng = new Random(12345);            // fixed seed: deterministic test

        for (int i = 0; i < 10_000; i++)
        {
            driver.Advance(rng.NextDouble() * 0.1);
            Assert.InRange(driver.Alpha, 0.0, 0.9999999999999999);
        }
    }

    [Fact]
    public void LongFrame_IsCapped_AndBacklogIsDroppedNotReplayed()
    {
        var driver = new FixedStepDriver(Dt, maxTicksPerFrame: 8);

        int ticks = driver.Advance(1.0);         // 50 dt's worth of wall time

        Assert.Equal(8, ticks);                  // spiral-of-death guard

        // Conservation: everything fed in is either consumed by issued ticks,
        // dropped, or left as the sub-dt residual. (The exact dropped-tick
        // count is 41 or 42 depending on repr(0.02) rounding — asserting the
        // split, not conservation, would encode FP trivia into the test.)
        double residual = driver.Alpha * Dt;
        Assert.Equal(1.0, ticks * Dt + driver.DroppedSeconds + residual, 9);
        Assert.InRange(driver.DroppedSeconds, 0.5, 1.0);
        Assert.InRange(driver.Alpha, 0.0, 1.0);
        Assert.True(driver.Alpha < 1.0);

        // Next normal frame is NOT punished by leftover backlog.
        Assert.Equal(1, driver.Advance(Dt));
    }

    [Fact]
    public void DroppedSeconds_StaysZero_WhenKeepingUp()
    {
        var driver = new FixedStepDriver(Dt, maxTicksPerFrame: 8);
        for (int i = 0; i < 1000; i++)
            driver.Advance(0.016);
        Assert.Equal(0.0, driver.DroppedSeconds);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.001)]
    public void Advance_RejectsBadDurations(double frameSeconds)
    {
        var driver = new FixedStepDriver(Dt);
        Assert.Throws<ArgumentOutOfRangeException>(() => driver.Advance(frameSeconds));
    }

    [Theory]
    [InlineData(0.0, 8)]
    [InlineData(-0.02, 8)]
    [InlineData(double.NaN, 8)]
    [InlineData(0.02, 0)]
    public void Constructor_RejectsBadArguments(double dt, int maxTicks)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedStepDriver(dt, maxTicks));
    }
}
