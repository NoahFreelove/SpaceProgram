using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Game.Client.Capture;

/// <summary>Small RGB PNG writer for screenshots.</summary>
internal static class PngEncoder
{
    /// <summary>GL rows are bottom-up; box-filters down when the framebuffer is an integer multiple of the target width.</summary>
    internal static (int Width, int Height, byte[] Rgb) FlipAndReduce(byte[] rgba, int width, int height, int targetWidth)
    {
        int k = targetWidth > 0 && width % targetWidth == 0 ? width / targetWidth : 1, w = width / k, h = height / k;
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int j = 0; j < k; j++) for (int i = 0; i < k; i++) sum += rgba[((height - 1 - (y * k + j)) * width + x * k + i) * 4 + c];
                    rgb[(y * w + x) * 3 + c] = (byte)(sum / (k * k));
                }
        return (w, h, rgb);
    }

    internal static byte[] Encode(int width, int height, byte[] rgb)
    {
        using var output = new MemoryStream(); output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header, width); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height); header[8] = 8; header[9] = 2;
        Chunk(output, "IHDR", header);
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, true))
            for (int y = 0; y < height; y++) { zlib.WriteByte(0); zlib.Write(rgb, y * width * 3, width * 3); }
        Chunk(output, "IDAT", data.ToArray()); Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(number, data.Length); output.Write(number);
        var body = new byte[4 + data.Length]; Encoding.ASCII.GetBytes(type, body); data.CopyTo(body, 4); output.Write(body);
        uint crc = 0xFFFFFFFF; foreach (byte b in body) { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1; }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc); output.Write(number);
    }
}
