using System;
using System.IO;

namespace Demo.Common;

using Engine.Rendering;

/// <summary>
/// Minimal PNG encoder — DEMO-SIDE by ratified design (the engine loads
/// images, it does not author them; review wf_6e7139d4 moved it here from
/// Engine.Rendering to match the proposal's "demo-side PNG writer").
/// Compiled into each demo and into Engine.Rendering.Tests as a LINKED
/// source file, where it authors generated sample textures (the repo
/// carries no binary assets, ratified round 4) and test fixtures. Emits
/// RGBA8, non-interlaced, filter 0, STORED deflate blocks — bytewise-valid
/// PNG per RFC 2083 with zero compression dependencies (StbImageSharp is
/// read-only, and a write package would be an unjustified dependency).
/// Larger than a compressed PNG; irrelevant at sample-texture sizes.
/// </summary>
public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Encodes the image to PNG bytes. Row 0 of
    /// <see cref="TextureData.Pixels"/> becomes the top image row (the
    /// engine UV convention, §36 — decode via <see cref="TextureLoader"/>
    /// round-trips pixels bitwise).</summary>
    public static byte[] Encode(TextureData image)
    {
        ArgumentNullException.ThrowIfNull(image);
        image.Validate();

        using var stream = new MemoryStream();
        // Signature as raw bytes (0x89 > 0x7F would double-encode in a
        // UTF-8 u8 literal).
        stream.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        WriteBigEndian(ihdr, image.Width);
        WriteBigEndian(ihdr[4..], image.Height);
        ihdr[8] = 8;    // bit depth
        ihdr[9] = 6;    // color type: RGBA
        ihdr[10] = 0;   // deflate
        ihdr[11] = 0;   // adaptive filtering
        ihdr[12] = 0;   // no interlace
        WriteChunk(stream, "IHDR", ihdr);

        // Scanlines: filter byte 0 + raw RGBA row.
        int stride = image.Width * 4;
        var raw = new byte[(stride + 1) * image.Height];
        for (int y = 0; y < image.Height; y++)
            Array.Copy(image.Pixels, y * stride, raw, y * (stride + 1) + 1, stride);

        WriteChunk(stream, "IDAT", ZlibStore(raw));
        WriteChunk(stream, "IEND", []);
        return stream.ToArray();
    }

    /// <summary>Zlib wrapper around STORED deflate blocks (BTYPE=00,
    /// ≤ 65535 bytes each) + Adler-32.</summary>
    private static byte[] ZlibStore(byte[] raw)
    {
        using var s = new MemoryStream();
        s.WriteByte(0x78);   // 32K window, deflate
        s.WriteByte(0x01);   // no preset dict, fastest-compression flag; FCHECK valid
        int offset = 0;
        do
        {
            int len = Math.Min(65535, raw.Length - offset);
            bool final = offset + len == raw.Length;
            s.WriteByte((byte)(final ? 1 : 0));
            s.WriteByte((byte)(len & 0xFF));
            s.WriteByte((byte)(len >> 8));
            s.WriteByte((byte)(~len & 0xFF));
            s.WriteByte((byte)((~len >> 8) & 0xFF));
            s.Write(raw, offset, len);
            offset += len;
        }
        while (offset < raw.Length);

        uint a = 1, b = 0;
        foreach (byte value in raw)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        Span<byte> adler = stackalloc byte[4];
        WriteBigEndian(adler, (int)((b << 16) | a));
        s.Write(adler);
        return s.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        WriteBigEndian(header, data.Length);
        for (int i = 0; i < 4; i++)
            header[4 + i] = (byte)type[i];
        stream.Write(header);
        stream.Write(data);

        uint crc = 0xFFFFFFFF;
        for (int i = 0; i < 4; i++)
            crc = CrcTable[(crc ^ header[4 + i]) & 0xFF] ^ (crc >> 8);
        foreach (byte value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        Span<byte> trailer = stackalloc byte[4];
        WriteBigEndian(trailer, (int)(crc ^ 0xFFFFFFFF));
        stream.Write(trailer);
    }

    private static void WriteBigEndian(Span<byte> target, int value)
    {
        target[0] = (byte)(value >> 24);
        target[1] = (byte)(value >> 16);
        target[2] = (byte)(value >> 8);
        target[3] = (byte)value;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
