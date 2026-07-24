using System;

namespace Engine.Platform;

/// <summary>
/// Decoded PCM audio in memory: 16-bit signed samples, interleaved when
/// stereo (L, R, L, R, …). Pure CPU — a <see cref="SoundData"/> exists with
/// or without an audio device, which is what makes decoding testable
/// headlessly (PRECISION.md §37).
/// </summary>
/// <remarks>
/// 16-bit signed is the single in-memory representation: it is what OpenAL
/// consumes for mono/stereo without extensions, and it is the format every
/// input we accept converts to (8-bit unsigned and 32-bit float both widen
/// or narrow into it at decode time — see <see cref="WavLoader"/>).
/// </remarks>
/// <param name="SampleRate">Frames per second, e.g. 44100.</param>
/// <param name="ChannelCount">1 (mono) or 2 (stereo).</param>
/// <param name="Samples">Interleaved samples; length is
/// <c>FrameCount * ChannelCount</c>.</param>
public sealed record SoundData(int SampleRate, int ChannelCount, short[] Samples)
{
    /// <summary>Sample frames — one frame is one sample per channel.</summary>
    public int FrameCount => ChannelCount == 0 ? 0 : Samples.Length / ChannelCount;

    /// <summary>Playing time in seconds at the authored rate (pitch 1).</summary>
    public double DurationSeconds => SampleRate == 0 ? 0.0 : FrameCount / (double)SampleRate;

    /// <summary>
    /// Throws <see cref="ArgumentException"/> unless the rate is positive, the
    /// channel count is 1 or 2, and the sample array divides evenly into frames.
    /// </summary>
    public void Validate()
    {
        if (SampleRate <= 0)
            throw new ArgumentException($"sample rate must be positive, got {SampleRate}", nameof(SampleRate));
        if (ChannelCount is not (1 or 2))
            throw new ArgumentException($"channel count must be 1 or 2, got {ChannelCount}", nameof(ChannelCount));
        ArgumentNullException.ThrowIfNull(Samples);
        if (Samples.Length % ChannelCount != 0)
            throw new ArgumentException(
                $"sample count {Samples.Length} is not a whole number of {ChannelCount}-channel frames",
                nameof(Samples));
    }

    /// <summary>
    /// Downmixes to mono, which is what positional playback requires (OpenAL
    /// spatializes mono sources only — PRECISION.md §37). Already-mono data is
    /// returned as-is (same instance).
    /// </summary>
    /// <remarks>
    /// The mix is <c>(L + R) / 2</c> summed in int and divided with truncation
    /// toward zero. No headroom scaling and no dithering: the sum of two
    /// shorts cannot overflow an int, and the halving cannot exceed the short
    /// range, so the operation is exact-by-construction and needs no clamp.
    /// </remarks>
    public SoundData ToMono()
    {
        Validate();
        if (ChannelCount == 1) return this;

        short[] mono = new short[FrameCount];
        for (int i = 0; i < mono.Length; i++)
            mono[i] = (short)((Samples[2 * i] + Samples[2 * i + 1]) / 2);
        return new SoundData(SampleRate, 1, mono);
    }
}
