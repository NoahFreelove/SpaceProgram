using System;
using System.IO;
using Demo.Common;
using Engine.Platform;

namespace Demo.Phase4;

/// <summary>
/// Synthesizes the demo's placeholder sounds beside the executable at
/// startup. The repo carries no binary assets (ratified round 4), so the
/// audio demo generates its own the way Demo.Phase2 generates its planet
/// textures — and, like the Phase 6 sample model, regenerates them every run
/// so an old or hand-edited file cannot make the demo lie.
/// </summary>
/// <remarks>
/// Deterministic: the noise comes from a SplitMix64-finalizer hash of the
/// sample index, not <see cref="Random"/>, so two runs produce byte-identical
/// files. Everything is mono — positional sources need mono (§37).
/// </remarks>
internal static class SampleSounds
{
    private const int SampleRate = 22050;

    /// <summary>Writes engine.wav and beep.wav into
    /// <paramref name="directory"/>, creating it if needed.</summary>
    public static void Generate(string directory)
    {
        Directory.CreateDirectory(directory);
        Write(Path.Combine(directory, "engine.wav"), BuildEngineRumble());
        Write(Path.Combine(directory, "beep.wav"), BuildBeep());
    }

    private static void Write(string path, SoundData sound) =>
        File.WriteAllBytes(path, WavWriter.Encode(sound));

    /// <summary>
    /// A 2-second seamless rocket rumble: two low sines at exact multiples of
    /// the loop frequency (so they meet themselves at the splice) over
    /// low-passed noise whose tail is crossfaded onto its head.
    /// </summary>
    private static SoundData BuildEngineRumble()
    {
        const double durationSeconds = 2.0;
        int length = (int)(durationSeconds * SampleRate);
        int crossfade = SampleRate / 4;

        // Two-pole-ish low-passed hash noise: the body of the rumble.
        double[] noise = new double[length + crossfade];
        double lowState = 0.0, lowerState = 0.0;
        for (int i = 0; i < noise.Length; i++)
        {
            double white = Hash01(i) * 2.0 - 1.0;
            lowState += (white - lowState) * 0.08;
            lowerState += (lowState - lowerState) * 0.08;
            noise[i] = lowerState * 6.0;
        }

        // Crossfade the tail over the head so the loop point is inaudible.
        for (int i = 0; i < crossfade; i++)
        {
            double blend = i / (double)crossfade;
            noise[i] = noise[i] * blend + noise[length + i] * (1.0 - blend);
        }

        // The cascaded low pass leaves a DC offset; a constant subtraction
        // cannot break the loop splice and buys back the headroom.
        double mean = 0.0;
        for (int i = 0; i < length; i++) mean += noise[i];
        mean /= length;

        short[] samples = new short[length];
        for (int i = 0; i < length; i++)
        {
            noise[i] -= mean;
            double phase = 2.0 * Math.PI * i / SampleRate;
            double tone = 0.55 * Math.Sin(phase * 45.0)      // 45 Hz = 90 loop cycles
                        + 0.25 * Math.Sin(phase * 90.0)      // first harmonic
                        + 0.12 * Math.Sin(phase * 134.5);    // 269 cycles: keeps it from humming
            double value = 0.55 * tone + 0.45 * noise[i];
            samples[i] = ToSample(value * 0.6);
        }

        return new SoundData(SampleRate, 1, samples);
    }

    /// <summary>A short two-tone ping for mode and SOI transitions.</summary>
    private static SoundData BuildBeep()
    {
        int length = SampleRate * 18 / 100;                  // 0.18 s
        short[] samples = new short[length];
        for (int i = 0; i < length; i++)
        {
            double t = i / (double)SampleRate;
            double envelope = Math.Min(1.0, i / 200.0) * Math.Pow(1.0 - i / (double)length, 2.0);
            double value = envelope * (0.7 * Math.Sin(2.0 * Math.PI * 880.0 * t)
                                     + 0.3 * Math.Sin(2.0 * Math.PI * 1320.0 * t));
            samples[i] = ToSample(value * 0.5);
        }

        return new SoundData(SampleRate, 1, samples);
    }

    private static short ToSample(double value) =>
        (short)Math.Round(Math.Clamp(value, -1.0, 1.0) * 32767.0, MidpointRounding.AwayFromZero);

    /// <summary>SplitMix64 finalizer over the sample index — the same hash the
    /// Phase 2 sample textures use, for the same reason: cheap, deterministic,
    /// and free of the neighbour correlation a single xorshift leaves behind.
    /// </summary>
    private static double Hash01(int index)
    {
        ulong x = (ulong)index * 0x9E3779B97F4A7C15UL + 0x2545F4914F6CDD1DUL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        x ^= x >> 31;
        return (x >> 11) * (1.0 / 9007199254740992.0);
    }
}
