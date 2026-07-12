using System;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

public class SimClockTests
{
    /// <summary>
    /// PHASE 0 ACCEPTANCE: advance 100 simulated years at dt = 0.02 with zero
    /// accumulated error vs tickCount * dt computed directly. Mixes per-tick
    /// and bulk advancement (the warp path) — both must land on the identical
    /// tick count, and seconds must equal the direct product bit-for-bit.
    /// </summary>
    [Fact]
    public void Acceptance_100Years_At20ms_ZeroAccumulatedError()
    {
        const double dt = 0.02;
        const long ticksPerDay = 4_320_000;              // 86400 s / 0.02 s
        const long totalTicks = ticksPerDay * 36_525;    // 100 Julian years = 157,788,000,000 ticks

        var clock = new SimClock(dt);

        for (int i = 0; i < 1_000_000; i++)              // one million single ticks...
            clock.Advance();
        clock.Advance(totalTicks - 1_000_000);           // ...then bulk (time-warp path)

        Assert.Equal(totalTicks, clock.TickCount);
        Assert.Equal(totalTicks * dt, clock.CurrentSeconds);           // EXACT, no tolerance
        Assert.Equal(totalTicks * dt, clock.ToSeconds(clock.Now));     // stored timestamps agree
    }

    /// <summary>
    /// Documents WHY Invariant 5 exists: naive t += dt accumulation drifts;
    /// tick-based time cannot. Uses dt = 0.1 whose accumulation error is a
    /// classic guaranteed-nonzero case (0.1 summed 10× ≠ 1.0 in binary).
    /// </summary>
    [Fact]
    public void NaiveAccumulation_Drifts_TickBasedTimeDoesNot()
    {
        const double dt = 0.1;
        var clock = new SimClock(dt);
        double naive = 0.0;

        for (int i = 0; i < 10; i++)
        {
            naive += dt;        // forbidden pattern (Invariant 5)
            clock.Advance();
        }

        Assert.Equal(1.0, clock.CurrentSeconds);   // 10 * 0.1 rounds to exactly 1.0
        Assert.NotEqual(1.0, naive);               // 0.1+0.1+... does not
    }

    [Fact]
    public void CurrentSeconds_IncludesEpoch()
    {
        var clock = new SimClock(0.02, epochSeconds: 5000.0);
        clock.Advance(100);
        Assert.Equal(5000.0 + 100 * 0.02, clock.CurrentSeconds);
    }

    [Fact]
    public void Advance_Negative_Throws()
    {
        var clock = new SimClock(0.02);
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(-1));
    }

    [Fact]
    public void Advance_Zero_IsLegalNoOp()
    {
        var clock = new SimClock(0.02);
        clock.Advance(0);
        Assert.Equal(0L, clock.TickCount);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.02)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Constructor_RejectsBadTimestep(double dt)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimClock(dt));
    }

    [Fact]
    public void SimTime_Arithmetic_And_Comparison()
    {
        var t0 = new SimTime(100);
        var t1 = t0 + 50;

        Assert.Equal(new SimTime(150), t1);
        Assert.Equal(50L, t1 - t0);
        Assert.Equal(-50L, t0 - t1);
        Assert.Equal(new SimTime(90), t0 - 10);
        Assert.Equal(new SimTime(110), t0.AddTicks(10));
        Assert.True(t0 < t1);
        Assert.True(t1 >= t0);
        Assert.Equal(SimTime.Zero, new SimTime(0));
        Assert.Equal("SimTime(150)", t1.ToString());
    }
}
