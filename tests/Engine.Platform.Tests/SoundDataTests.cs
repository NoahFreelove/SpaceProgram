using System;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>Phase 6 round 6 acceptance (d): the CPU-side sound container.</summary>
public sealed class SoundDataTests
{
    [Fact]
    public void FrameCountAndDuration_AccountForChannels()
    {
        var stereo = new SoundData(44100, 2, new short[8]);

        Assert.Equal(4, stereo.FrameCount);
        Assert.Equal(4 / 44100.0, stereo.DurationSeconds);
    }

    [Fact]
    public void Validate_RejectsMalformedData()
    {
        Assert.Throws<ArgumentException>(() => new SoundData(0, 1, new short[2]).Validate());
        Assert.Throws<ArgumentException>(() => new SoundData(-8000, 1, new short[2]).Validate());
        Assert.Throws<ArgumentException>(() => new SoundData(8000, 0, new short[2]).Validate());
        Assert.Throws<ArgumentException>(() => new SoundData(8000, 3, new short[3]).Validate());
        Assert.Throws<ArgumentException>(() => new SoundData(8000, 2, new short[3]).Validate());
        Assert.Throws<ArgumentNullException>(() => new SoundData(8000, 1, null!).Validate());
    }

    /// <summary>
    /// The downmix is (L + R) / 2 summed in int and truncated toward zero.
    /// The sum of two shorts cannot overflow an int and the halving cannot
    /// leave the short range, so no clamp is needed — including at the
    /// asymmetric extreme (32767 + −32768) / 2, which truncates to 0.
    /// </summary>
    [Fact]
    public void ToMono_AveragesChannels_ExactlyAndWithoutClamping()
    {
        var stereo = new SoundData(48000, 2, new short[]
        {
            32767, 32767,      // both rails high
            -32768, -32768,    // both rails low
            32767, -32768,     // asymmetric: sum -1, truncates toward zero
            100, 0,            // odd sum: 50
            -100, -1,          // negative odd sum: -101/2 -> -50 (toward zero)
        });

        SoundData mono = stereo.ToMono();

        Assert.Equal(1, mono.ChannelCount);
        Assert.Equal(48000, mono.SampleRate);
        Assert.Equal(new short[] { 32767, -32768, 0, 50, -50 }, mono.Samples);
    }

    [Fact]
    public void ToMono_OnMonoData_ReturnsTheSameInstance()
    {
        var mono = new SoundData(8000, 1, new short[] { 1, 2, 3 });

        Assert.Same(mono, mono.ToMono());
    }

    [Fact]
    public void ToMono_ValidatesFirst()
    {
        Assert.Throws<ArgumentException>(() => new SoundData(8000, 2, new short[3]).ToMono());
    }
}
