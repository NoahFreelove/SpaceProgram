using System;
using System.Buffers.Binary;
using System.IO;
using Demo.Common;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>
/// Phase 6 round 6 acceptance (b) and (c): WAV decoding pinned against
/// fixtures this code did not author.
/// </summary>
/// <remarks>
/// The three standard files come from Python's stdlib <c>wave</c> module — a
/// different implementation, which is what makes them evidence rather than a
/// tautology. The exotic ones (IEEE float, WAVE_FORMAT_EXTENSIBLE, chunk
/// padding, ADPCM, truncation) are hand-built to the RIFF spec because
/// <c>wave</c> writes PCM 8/16-bit only; that is stated plainly rather than
/// dressed up as third-party. The hardest case IS third-party: OpenAL Soft's
/// own capture output (see below). Generator: tools/make_wav_fixtures.py
/// (stdlib only — this machine has no SciPy).
/// </remarks>
public sealed class WavLoaderTests
{
    // wave module: 1 channel, 16-bit, 8000 Hz, samples 0, 1, -1, 32767, -32768
    private const string Mono16Base64 =
        "UklGRi4AAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YQoAAAAAAAEA////fwCA";

    // wave module: 1 channel, 8-bit unsigned, 8000 Hz, bytes 0, 128, 255, 64
    private const string Mono8Base64 =
        "UklGRigAAABXQVZFZm10IBAAAAABAAEAQB8AAEAfAAABAAgAZGF0YQQAAAAAgP9A";

    // wave module: 2 channels, 16-bit, 22050 Hz, frames (1,-1) (2,-2) (3,-3)
    private const string Stereo16Base64 =
        "UklGRjAAAABXQVZFZm10IBAAAAABAAIAIlYAAIhYAQAEABAAZGF0YQwAAAABAP//AgD+/wMA/f8=";

    // hand-built: 1 channel, 32-bit IEEE float, 48000 Hz, values
    // 0, 1, -1, 0.5, -0.5, 2, -2, NaN
    private const string Float32Base64 =
        "UklGRkQAAABXQVZFZm10IBAAAAADAAEAgLsAAADuAgAEACAAZGF0YSAAAAAAAAAAAACAPwAAgL8A" +
        "AAA/AAAAvwAAAEAAAADAAADAfw==";

    // hand-built: WAVE_FORMAT_EXTENSIBLE wrapping 16-bit PCM, 8000 Hz, 100, -100, 300
    private const string Extensible16Base64 =
        "UklGRkIAAABXQVZFZm10ICgAAAD+/wEAQB8AAIA+AAACABAAFgAQAAQAAAABAAAAAAAQAIAAAKoA" +
        "OJtxZGF0YQYAAABkAJz/LAE=";

    // hand-built: an odd-sized (5-byte) LIST chunk plus its pad byte ahead of data
    private const string OddChunk16Base64 =
        "UklGRjYAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAATElTVAUAAABJTkZPeABkYXRhBAAA" +
        "AAcA+f8=";

    // Authored by OpenAL SOFT's own wave-writer backend (ALSOFT_DRIVERS=wave,
    // 48 kHz stereo): WAVE_FORMAT_EXTENSIBLE wrapping IEEE float32 — the
    // combination Python's stdlib `wave` refuses outright. The 'fmt ' chunk is
    // byte-for-byte as OpenAL Soft wrote it; only the data chunk was cut to
    // 24 frames (and the two size fields adjusted) to keep the fixture small.
    private const string AlSoftCaptureBase64 =
        "UklGRvwAAABXQVZFZm10ICgAAAD+/wIAgLsAAADcBQAIACAAFgAgAAMAAAADAAAAAAAQAIAAAKoA" +
        "OJtxZGF0YcAAAAD71OI9AAAAMrJs5D0AAIAxatjlPQAAAACwE+c9AAAAAPwX6D0AAIAxZu/oPQAA" +
        "gDH8k+k9AACAMQIM6j0AAIAx1EvqPQAAAACKXeo9AACAMSg56j0AAIAx/OPpPQAAgDHJXuk9AAAA" +
        "AAiq6D0AAIAxrsPnPQAAgDG/p+Y9AAAAAExe5T0AAIAxkuLjPQAAgDHwOeI9AACAMVZe4D0AAIAx" +
        "0FXePQAAgDEGG9w9AAAAAOKx2T0AAIAxbBzXPQAAAAA=";

    // hand-built: IMA ADPCM (format tag 0x0011)
    private const string AdpcmBase64 =
        "UklGRjQAAABXQVZFZm10IBAAAAARAAEAQB8AAAAAAAAAAAQAZGF0YRAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAA";

    // hand-built: 'data' declares 100 bytes, 8 present
    private const string Truncated16Base64 =
        "UklGRiwAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YWQAAAABAAIAAwAEAA==";

    // Refusal-path fixtures added after review wf_185bdc54 proved seven guards
    // could be deleted with the suite still green.
    private const string ThreeChannelBase64 =
        "UklGRjAAAABXQVZFZm10IBAAAAABAAMAQB8AAIC7AAAGABAAZGF0YQwAAAAAAAEAAgADAAQABQA=";
    private const string DataBeforeFmtBase64 =
        "UklGRigAAABXQVZFZGF0YQQAAAABAAIAZm10IBAAAAABAAEAQB8AAIA+AAACABAA";
    private const string ExtensibleShortFmtBase64 =
        "UklGRioAAABXQVZFZm10IBIAAAD+/wEAQB8AAIA+AAACABAAAABkYXRhBAAAAAEAAgA=";
    private const string Odd16DataBytesBase64 =
        "UklGRicAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YQMAAAABAgM=";
    private const string StereoOddSamplesBase64 =
        "UklGRioAAABXQVZFZm10IBAAAAABAAIAQB8AAAB9AAAEABAAZGF0YQYAAAABAAIAAwA=";
    // RIFF size field says 0; the buffer is intact and must decode anyway (§37).
    private const string LyingRiffSizeBase64 =
        "UklGRgAAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YQQAAAAJAPf/";
    // A 'JUNK' chunk declaring 0xFFFFFFF0 bytes — this HUNG the first
    // implementation (the advance was computed in int and went backwards).
    private const string ChunkPastEndBase64 =
        "UklGRjAAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAASlVOS/D///9kYXRhBAAAAAEAAgA=";
    private const string HugeSampleRateBase64 =
        "UklGRigAAABXQVZFZm10IBAAAAABAAEA//////7///8CABAAZGF0YQQAAAABAAIA";
    // float32 0.75/32767 and 1.75/32767 (both signs): nearest gives 1 and 2,
    // truncation would give 0 and 1.
    private const string RoundToNearestBase64 =
        "UklGRjQAAABXQVZFZm10IBAAAAADAAEAQB8AAAB9AAAEACAAZGF0YRAAAACAAcA3gAHAt8ABYDjA" +
        "AWC4";

    [Fact]
    public void Mono16_DecodesSamplesRateAndDuration()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(Mono16Base64));

        Assert.Equal(8000, sound.SampleRate);
        Assert.Equal(1, sound.ChannelCount);
        Assert.Equal(new short[] { 0, 1, -1, 32767, -32768 }, sound.Samples);
        Assert.Equal(5, sound.FrameCount);
        Assert.Equal(5 / 8000.0, sound.DurationSeconds);
    }

    /// <summary>8-bit WAV is UNSIGNED with 128 as silence — the one place a
    /// naive cast would put a DC offset on every sample (PRECISION.md §37).</summary>
    [Fact]
    public void Mono8_UnsignedIsRebasedToSigned()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(Mono8Base64));

        Assert.Equal(1, sound.ChannelCount);
        Assert.Equal(new short[] { -32768, 0, 32512, -16384 }, sound.Samples);
    }

    [Fact]
    public void Stereo16_KeepsInterleavedOrder()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(Stereo16Base64));

        Assert.Equal(22050, sound.SampleRate);
        Assert.Equal(2, sound.ChannelCount);
        Assert.Equal(new short[] { 1, -1, 2, -2, 3, -3 }, sound.Samples);
        Assert.Equal(3, sound.FrameCount);
    }

    /// <summary>Float samples clamp to [−1, 1], scale by 32767, and round half
    /// AWAY from zero (0.5 → 16384, not 16383); NaN becomes silence.</summary>
    [Fact]
    public void Float32_ClampsScalesAndRoundsHalfAwayFromZero()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(Float32Base64));

        Assert.Equal(48000, sound.SampleRate);
        Assert.Equal(
            new short[] { 0, 32767, -32767, 16384, -16384, 32767, -32767, 0 },
            sound.Samples);
    }

    [Fact]
    public void Extensible_UnwrapsSubFormatGuidToPcm16()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(Extensible16Base64));

        Assert.Equal(8000, sound.SampleRate);
        Assert.Equal(new short[] { 100, -100, 300 }, sound.Samples);
    }

    /// <summary>RIFF pads odd-sized chunks to even boundaries; missing the pad
    /// byte would desynchronize the walk and lose the 'data' chunk.</summary>
    [Fact]
    public void OddSizedChunk_IsSkippedWithItsPadByte()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(OddChunk16Base64));

        Assert.Equal(new short[] { 7, -7 }, sound.Samples);
    }

    /// <summary>
    /// The hardest real-world case, from a real encoder: OpenAL Soft's own
    /// capture output is EXTENSIBLE + float32 + stereo at once. The expected
    /// shorts were computed offline by an independent implementation of the
    /// documented rule (clamp, ×32767, round half away from zero) — see
    /// tools/make_wav_fixtures.py, part 2 — so this pins the conversion, not
    /// just "it parsed".
    /// </summary>
    [Fact]
    public void OpenAlSoftCapture_ExtensibleFloatStereo_MatchesAnIndependentConversion()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(AlSoftCaptureBase64));

        Assert.Equal(48000, sound.SampleRate);
        Assert.Equal(2, sound.ChannelCount);
        Assert.Equal(24, sound.FrameCount);
        Assert.Equal(
            new short[]
            {
                3629, 0, 3655, 0, 3677, 0, 3697, 0, 3713, 0, 3727, 0, 3737, 0, 3745, 0,
                3749, 0, 3750, 0, 3747, 0, 3742, 0, 3734, 0, 3723, 0, 3708, 0, 3690, 0,
                3670, 0, 3646, 0, 3620, 0, 3590, 0, 3557, 0, 3522, 0, 3483, 0, 3442, 0,
            },
            sound.Samples);
    }

    [Fact]
    public void UnsupportedFormatTag_ThrowsNamingTheTag()
    {
        var error = Assert.Throws<InvalidDataException>(
            () => WavLoader.Decode(Convert.FromBase64String(AdpcmBase64)));

        Assert.Contains("0x0011", error.Message);
    }

    [Fact]
    public void TruncatedDataChunk_Throws()
    {
        var error = Assert.Throws<InvalidDataException>(
            () => WavLoader.Decode(Convert.FromBase64String(Truncated16Base64)));

        Assert.Contains("truncated", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The one that used to HANG: a chunk declaring 0xFFFFFFF0 bytes. The first
    /// implementation advanced the walk in <c>int</c>, so the cast went
    /// negative, the offset moved backwards, and the loop never terminated
    /// (review wf_185bdc54). A timeout would be a hung test run, so the guard
    /// is the assertion.
    /// </summary>
    [Fact]
    public void ChunkDeclaringMoreThanRemains_IsRejected_AndTerminates()
    {
        var error = Assert.Throws<InvalidDataException>(
            () => WavLoader.Decode(Convert.FromBase64String(ChunkPastEndBase64)));

        Assert.Contains("JUNK", error.Message);
    }

    /// <summary>Every refusal is an <see cref="InvalidDataException"/> naming
    /// what was found — not an OverflowException from an unchecked cast, and
    /// not a mis-decode.</summary>
    [Theory]
    [InlineData(ThreeChannelBase64, "3 channels")]
    [InlineData(DataBeforeFmtBase64, "before")]
    [InlineData(ExtensibleShortFmtBase64, "EXTENSIBLE")]
    [InlineData(Odd16DataBytesBase64, "odd")]
    [InlineData(StereoOddSamplesBase64, "frames")]
    [InlineData(HugeSampleRateBase64, "4294967295")]
    public void MalformedFiles_AreRefusedByName(string base64, string expectedInMessage)
    {
        var error = Assert.Throws<InvalidDataException>(
            () => WavLoader.Decode(Convert.FromBase64String(base64)));

        Assert.Contains(expectedInMessage, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>§37: the RIFF size field is ignored in favour of the actual
    /// buffer length, because streamed writers leave it wrong.</summary>
    [Fact]
    public void LyingRiffSizeField_IsIgnored()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(LyingRiffSizeBase64));

        Assert.Equal(new short[] { 9, -9 }, sound.Samples);
    }

    /// <summary>
    /// Float conversion rounds to NEAREST rather than truncating. Note what is
    /// deliberately NOT claimed: away-from-zero and to-even cannot be told
    /// apart here, because a float32 is m·2^e, so 32767·value is an exact
    /// midpoint only at ±0.5 — and ±16383.5 goes to ±16384 under both modes
    /// (PRECISION.md §37).
    /// </summary>
    [Fact]
    public void Float32_RoundsToNearest_RatherThanTruncating()
    {
        SoundData sound = WavLoader.Decode(Convert.FromBase64String(RoundToNearestBase64));

        Assert.Equal(new short[] { 1, -1, 2, -2 }, sound.Samples);
    }

    [Fact]
    public void NonRiffBytes_Throw()
    {
        Assert.Throws<InvalidDataException>(() => WavLoader.Decode("this is not a wav file at all"u8));
        Assert.Throws<InvalidDataException>(() => WavLoader.Decode("RIFF"u8));
    }

    /// <summary>Missing files surface as IO exceptions unchanged — the same
    /// boundary convention as TextureLoader and GltfMeshLoader.</summary>
    [Fact]
    public void Load_MissingFile_PropagatesIoException()
    {
        string missing = Path.Combine(Path.GetTempPath(), "no-such-sound-" + Guid.NewGuid().ToString("N") + ".wav");

        Assert.Throws<FileNotFoundException>(() => WavLoader.Load(missing));
    }

    [Fact]
    public void WavWriter_RoundTripsThroughTheLoader_Bitwise()
    {
        short[] samples = new short[512];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(i * 37 - 8192);
        var original = new SoundData(32000, 2, samples);

        SoundData decoded = WavLoader.Decode(WavWriter.Encode(original));

        Assert.Equal(original.SampleRate, decoded.SampleRate);
        Assert.Equal(original.ChannelCount, decoded.ChannelCount);
        Assert.Equal(original.Samples, decoded.Samples);
    }

    /// <summary>
    /// The writer's header is verified field by field here, NOT by handing it
    /// back to <see cref="WavLoader"/>: a round trip through a matched pair of
    /// bugs would still pass. (Same reasoning as the round-5 review finding
    /// that PngWriter's checksums were unverifiable by the suite.)
    /// </summary>
    [Fact]
    public void WavWriter_HeaderFieldsAreSpecCompliant()
    {
        var sound = new SoundData(44100, 2, new short[] { 1, 2, 3, 4 });

        byte[] wav = WavWriter.Encode(sound);
        ReadOnlySpan<byte> span = wav;

        Assert.Equal(44 + 8, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal((uint)(wav.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(span[4..]));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", System.Text.Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(span[16..]));   // PCM fmt size
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(span[20..]));     // WAVE_FORMAT_PCM
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(span[22..]));     // channels
        Assert.Equal(44100u, BinaryPrimitives.ReadUInt32LittleEndian(span[24..]));
        Assert.Equal(44100u * 4, BinaryPrimitives.ReadUInt32LittleEndian(span[28..]));  // byte rate
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(span[32..]));     // block align
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(span[34..]));    // bits
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(span[40..]));    // data bytes
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(span[44..]));
        Assert.Equal(4, BinaryPrimitives.ReadInt16LittleEndian(span[50..]));
    }
}
