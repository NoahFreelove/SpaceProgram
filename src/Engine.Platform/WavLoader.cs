using System;
using System.Buffers.Binary;
using System.IO;

namespace Engine.Platform;

/// <summary>
/// RIFF/WAVE decoding into <see cref="SoundData"/>. Hand-rolled rather than
/// taken as a dependency: the subset we accept is a few dozen lines of header
/// walking, and every byte of it is headlessly testable.
/// </summary>
/// <remarks>
/// <para>
/// Accepted (PRECISION.md §37): PCM 8-bit unsigned, PCM 16-bit signed, IEEE
/// 32-bit float, and <c>WAVE_FORMAT_EXTENSIBLE</c> wrapping any of those.
/// Mono and stereo only. Everything else — ADPCM, µ-law, 24-bit, 5.1 —
/// raises <see cref="InvalidDataException"/> naming what was found, on the
/// principle that a silent wrong-sounding conversion is worse than a refusal.
/// </para>
/// <para>
/// Unknown chunks (LIST, fact, cue, …) are skipped, honouring the RIFF rule
/// that an odd-sized chunk is followed by a pad byte.
/// </para>
/// </remarks>
public static class WavLoader
{
    private const ushort FormatPcm = 0x0001;
    private const ushort FormatIeeeFloat = 0x0003;
    private const ushort FormatExtensible = 0xFFFE;

    /// <summary>Reads and decodes a .wav file.</summary>
    /// <remarks>IO exceptions propagate unchanged (missing file, no
    /// permission); malformed or unsupported audio raises
    /// <see cref="InvalidDataException"/>.</remarks>
    public static SoundData Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Decode(File.ReadAllBytes(path));
    }

    /// <summary>Decodes .wav bytes already in memory.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a RIFF/WAVE
    /// file, are truncated, or use a format outside the accepted subset.</exception>
    public static SoundData Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12)
            throw new InvalidDataException($"not a WAV file: {bytes.Length} bytes is shorter than a RIFF header");

        if (Tag(bytes[..4]) == "RIFX")
            throw new InvalidDataException("big-endian RIFX WAV files are not supported");
        if (Tag(bytes[..4]) != "RIFF" || Tag(bytes.Slice(8, 4)) != "WAVE")
            throw new InvalidDataException(
                $"not a RIFF/WAVE file: header is '{Tag(bytes[..4])}'/'{Tag(bytes.Slice(8, 4))}'");

        ushort formatTag = 0, channels = 0, bitsPerSample = 0;
        int sampleRate = 0;
        bool haveFormat = false;

        // The RIFF size field is unreliable (streamed writers leave it at 0 or
        // 0xFFFFFFFF), so the actual buffer length bounds the chunk walk.
        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            string id = Tag(bytes.Slice(offset, 4));
            long declared = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset + 4, 4));
            int body = offset + 8;
            long remaining = bytes.Length - body;

            // EVERY chunk is bounds-checked, not just the two we care about: a
            // declared size past the buffer used to send the walk backwards
            // (the advance was computed in int, so 0xFFFFFFF0 cast negative)
            // and loop forever — review wf_185bdc54.
            if (declared > remaining)
                throw new InvalidDataException(
                    $"chunk '{id}' declares {declared} bytes; only {remaining} remain (truncated file)");

            if (id == "fmt ")
            {
                if (declared < 16)
                    throw new InvalidDataException($"'fmt ' chunk declares {declared} bytes; 16 is the minimum");

                ReadOnlySpan<byte> fmt = bytes.Slice(body, (int)declared);
                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(fmt[..2]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(2, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(14, 2));

                // Range-checked rather than `checked((int))`: an absurd rate is
                // malformed input, and malformed input raises
                // InvalidDataException, never OverflowException (§37).
                uint rate = BinaryPrimitives.ReadUInt32LittleEndian(fmt.Slice(4, 4));
                if (rate == 0 || rate > int.MaxValue)
                    throw new InvalidDataException($"sample rate {rate} is out of range");
                sampleRate = (int)rate;

                if (formatTag == FormatExtensible)
                {
                    // WAVE_FORMAT_EXTENSIBLE: the real tag is the first two
                    // bytes of the 16-byte SubFormat GUID at cbSize + 6.
                    if (declared < 40)
                        throw new InvalidDataException(
                            $"WAVE_FORMAT_EXTENSIBLE needs a 40-byte 'fmt ' chunk, got {declared}");
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Slice(24, 2));
                }

                haveFormat = true;
            }
            else if (id == "data")
            {
                if (!haveFormat)
                    throw new InvalidDataException("'data' chunk appears before 'fmt ' chunk");

                return DecodeSamples(bytes.Slice(body, (int)declared), formatTag, channels, sampleRate, bitsPerSample);
            }

            // Chunks are word-aligned: an odd size is followed by a pad byte.
            // Computed in long and checked for forward progress, so no chunk
            // header can send the walk backwards or off the end.
            long next = (long)body + declared + (declared & 1);
            if (next <= offset || next > bytes.Length)
                throw new InvalidDataException(
                    $"chunk '{id}' of {declared} bytes leaves the file at offset {next}");
            offset = (int)next;
        }

        throw new InvalidDataException(haveFormat
            ? "WAV file has no 'data' chunk"
            : "WAV file has no 'fmt ' chunk");
    }

    private static SoundData DecodeSamples(
        ReadOnlySpan<byte> data, ushort formatTag, ushort channels, int sampleRate, ushort bitsPerSample)
    {
        if (channels is not (1 or 2))
            throw new InvalidDataException($"only mono and stereo are supported, got {channels} channels");
        if (sampleRate <= 0)
            throw new InvalidDataException($"sample rate must be positive, got {sampleRate}");

        short[] samples = formatTag switch
        {
            FormatPcm when bitsPerSample == 8 => FromPcm8(data),
            FormatPcm when bitsPerSample == 16 => FromPcm16(data),
            FormatIeeeFloat when bitsPerSample == 32 => FromFloat32(data),
            FormatPcm => throw new InvalidDataException(
                $"{bitsPerSample}-bit PCM is not supported (8- and 16-bit are)"),
            FormatIeeeFloat => throw new InvalidDataException(
                $"{bitsPerSample}-bit IEEE float is not supported (32-bit is)"),
            _ => throw new InvalidDataException(
                $"WAV format tag 0x{formatTag:X4} is not supported (PCM 0x0001 and IEEE float 0x0003 are)"),
        };

        if (samples.Length % channels != 0)
            throw new InvalidDataException(
                $"'data' holds {samples.Length} samples, not a whole number of {channels}-channel frames");

        var sound = new SoundData(sampleRate, channels, samples);
        sound.Validate();
        return sound;
    }

    /// <summary>8-bit WAV samples are UNSIGNED with 128 as silence:
    /// <c>(s − 128) &lt;&lt; 8</c> maps 0→−32768, 128→0, 255→+32512.</summary>
    private static short[] FromPcm8(ReadOnlySpan<byte> data)
    {
        short[] samples = new short[data.Length];
        for (int i = 0; i < data.Length; i++)
            samples[i] = (short)((data[i] - 128) << 8);
        return samples;
    }

    private static short[] FromPcm16(ReadOnlySpan<byte> data)
    {
        if (data.Length % 2 != 0)
            throw new InvalidDataException($"16-bit 'data' chunk has an odd byte count ({data.Length})");

        short[] samples = new short[data.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(2 * i, 2));
        return samples;
    }

    /// <summary>
    /// 32-bit float samples are nominally in [−1, 1]: clamp (so a hot mix
    /// cannot wrap), scale by 32767, round to nearest.
    /// </summary>
    /// <remarks>
    /// Two honesty notes (review wf_185bdc54). The NaN branch is explicit but
    /// NOT observable: .NET's float→short conversion already saturates NaN to
    /// 0, so the guard documents intent rather than changing behaviour.
    /// Likewise <see cref="MidpointRounding.AwayFromZero"/> cannot be
    /// distinguished from <c>ToEven</c> here — a float32 is m·2^e, so
    /// 32767·value is an exact midpoint only at ±0.5, and ±16383.5 rounds to
    /// ±16384 either way. What IS pinned is nearest-vs-truncation.
    /// </remarks>
    private static short[] FromFloat32(ReadOnlySpan<byte> data)
    {
        if (data.Length % 4 != 0)
            throw new InvalidDataException($"32-bit float 'data' chunk length {data.Length} is not a multiple of 4");

        short[] samples = new short[data.Length / 4];
        for (int i = 0; i < samples.Length; i++)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(4 * i, 4));
            if (float.IsNaN(value)) { samples[i] = 0; continue; }
            double clamped = Math.Clamp(value, -1.0f, 1.0f);
            samples[i] = (short)Math.Round(clamped * 32767.0, MidpointRounding.AwayFromZero);
        }
        return samples;
    }

    private static string Tag(ReadOnlySpan<byte> four) =>
        System.Text.Encoding.ASCII.GetString(four);
}
