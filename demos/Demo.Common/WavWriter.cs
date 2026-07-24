using System;
using System.Buffers.Binary;

namespace Demo.Common;

using Engine.Platform;

/// <summary>
/// Minimal RIFF/WAVE encoder — DEMO-SIDE for the same reason
/// <see cref="PngWriter"/> is: the engine loads audio, it does not author it.
/// Compiled into demos (which synthesize their placeholder sounds at first
/// run — the repo carries no binary assets, ratified round 4) and into
/// Engine.Platform.Tests as a LINKED source file.
/// </summary>
/// <remarks>
/// Emits the canonical 44-byte-header form: one <c>fmt </c> chunk (PCM,
/// 16-bit) and one <c>data</c> chunk, no LIST/fact chunks. That is the
/// subset <see cref="WavLoader"/> reads and the subset every other WAV
/// reader agrees on.
/// </remarks>
public static class WavWriter
{
    /// <summary>Encodes PCM data to .wav bytes.</summary>
    public static byte[] Encode(SoundData sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        sound.Validate();

        int dataBytes = sound.Samples.Length * sizeof(short);
        byte[] wav = new byte[44 + dataBytes];
        Span<byte> span = wav;

        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(36 + dataBytes));
        "WAVE"u8.CopyTo(span[8..]);

        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 16);            // PCM fmt chunk size
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 1);             // WAVE_FORMAT_PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], (ushort)sound.ChannelCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)sound.SampleRate);

        int blockAlign = sound.ChannelCount * sizeof(short);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], (uint)(sound.SampleRate * blockAlign));
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], 16);            // bits per sample

        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)dataBytes);
        for (int i = 0; i < sound.Samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + 2 * i)..], sound.Samples[i]);

        return wav;
    }
}
