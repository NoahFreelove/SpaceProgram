using System;
using System.IO;
using Demo.Common;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>Phase 6 round 5 acceptance (a): TextureData validation, the
/// StbImageSharp decode boundary (pixel order, channel normalization), and
/// the PngWriter/TextureLoader cross-library round trip. The orientation
/// fixtures are EXTERNALLY authored (Python stdlib zlib/struct, PIL for the
/// JPEG) so the row-0-= image-top convention (§36) is pinned against an
/// independent encoder, not against our own writer.</summary>
public class TextureTests
{
    // 2×2 RGBA PNG — row 0: red, green; row 1: blue, (255,255,0,128).
    // Generated offline: Python stdlib zlib/struct (no compression tricks).
    private static readonly byte[] Rgba2X2Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00,
        0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x02,
        0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x72,
        0xB6, 0x0D, 0x24, 0x00, 0x00, 0x00, 0x14, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0xF8, 0xCF, 0xC0, 0xF0, 0x1F, 0x0C,
        0x81, 0x34, 0x10, 0x30, 0x34, 0x00, 0x00, 0x47, 0x4B, 0x08,
        0x79, 0x13, 0xF1, 0x60, 0xD0, 0x00, 0x00, 0x00, 0x00, 0x49,
        0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    // 2×1 grayscale PNG — left pixel 0, right pixel 200. Same provenance.
    private static readonly byte[] Gray2X1Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00,
        0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x02,
        0x00, 0x00, 0x00, 0x01, 0x08, 0x00, 0x00, 0x00, 0x00, 0xD1,
        0x49, 0x20, 0x56, 0x00, 0x00, 0x00, 0x0B, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x60, 0x38, 0x01, 0x00, 0x00, 0xCB,
        0x00, 0xC9, 0x69, 0xC8, 0xC3, 0x6C, 0x00, 0x00, 0x00, 0x00,
        0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(2, 2, 15)]   // wrong buffer length
    [InlineData(2, 2, 17)]
    public void TextureData_Validate_RejectsBadShapes(int w, int h, int bytes)
    {
        var data = new TextureData(w, h, new byte[bytes]);
        Assert.Throws<InvalidOperationException>(() => data.Validate());
    }

    [Fact]
    public void TextureData_Validate_AcceptsExactBuffer()
    {
        new TextureData(3, 2, new byte[24]).Validate();
    }

    [Fact]
    public void Decode_Rgba2x2_PixelsInRowZeroTopOrder()
    {
        TextureData tex = TextureLoader.Decode(Rgba2X2Png);

        Assert.Equal(2, tex.Width);
        Assert.Equal(2, tex.Height);
        // Row 0 = the TOP of the authored image (§36): red, green first.
        Assert.Equal(new byte[]
        {
            255, 0, 0, 255,   0, 255, 0, 255,
            0, 0, 255, 255,   255, 255, 0, 128,
        }, tex.Pixels);
    }

    [Fact]
    public void Decode_GrayscalePng_ExpandsToRgbaWithOpaqueAlpha()
    {
        TextureData tex = TextureLoader.Decode(Gray2X1Png);

        Assert.Equal(2, tex.Width);
        Assert.Equal(1, tex.Height);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 200, 200, 200, 255 }, tex.Pixels);
    }

    [Fact]
    public void Decode_Jpeg_WithinLossyTolerance()
    {
        // 2×2 uniform (128,128,128) JPEG, quality 95 — authored offline via
        // PIL 12.1.1. Lossy codec: assert a small tolerance, exact alpha.
        byte[] jpeg = File.ReadAllBytes(JpegFixturePath.Value);
        TextureData tex = TextureLoader.Decode(jpeg);

        Assert.Equal(2, tex.Width);
        Assert.Equal(2, tex.Height);
        for (int i = 0; i < tex.Pixels.Length; i += 4)
        {
            Assert.InRange(tex.Pixels[i + 0], 125, 131);
            Assert.InRange(tex.Pixels[i + 1], 125, 131);
            Assert.InRange(tex.Pixels[i + 2], 125, 131);
            Assert.Equal(255, tex.Pixels[i + 3]);
        }
    }

    [Fact]
    public void Decode_Garbage_ThrowsInvalidData()
    {
        Assert.Throws<InvalidDataException>(
            () => TextureLoader.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        Assert.Throws<InvalidDataException>(
            () => TextureLoader.Decode(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void Load_MissingFile_ThrowsIoNotInvalidData()
    {
        Assert.Throws<FileNotFoundException>(
            () => TextureLoader.Load(Path.Combine(
                Path.GetTempPath(), "no-such-texture-9a1f.png")));
    }

    [Fact]
    public void PngWriter_RoundTrips_BitwiseThroughStbDecode()
    {
        // Cross-library: our hand-rolled writer, stb's reader. Distinct
        // per-pixel values in every channel catch order/stride mistakes.
        var pixels = new byte[3 * 2 * 4];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)(i * 7 + 3);
        var source = new TextureData(3, 2, pixels);

        TextureData decoded = TextureLoader.Decode(PngWriter.Encode(source));

        Assert.Equal(source.Width, decoded.Width);
        Assert.Equal(source.Height, decoded.Height);
        Assert.Equal(source.Pixels, decoded.Pixels);
    }

    [Fact]
    public void PngWriter_MultiStoredBlock_RoundTrips()
    {
        // 128×128 RGBA scanlines total 65,664 raw bytes > the 65,535-byte
        // stored-deflate block cap — forces the multi-block path.
        // Deterministic xorshift pixels (Invariant 6 test style).
        var pixels = new byte[128 * 128 * 4];
        ulong state = 0x9E3779B97F4A7C15UL;
        for (int i = 0; i < pixels.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            pixels[i] = (byte)state;
        }
        var source = new TextureData(128, 128, pixels);

        TextureData decoded = TextureLoader.Decode(PngWriter.Encode(source));

        Assert.Equal(source.Pixels, decoded.Pixels);
    }

    [Fact]
    public void PngWriter_ChunkCrcsAndZlibAdler_VerifiedInSuite()
    {
        // Review wf_6e7139d4 finding: stb checks neither chunk CRCs nor the
        // zlib Adler-32, so the round-trip tests alone leave both checksums
        // unexercised ("valid PNG" claimed on a single lenient decoder).
        // This test verifies them computationally: every chunk CRC is
        // recomputed in-test, and the IDAT stream is inflated through
        // .NET's ZLibStream, which validates the Adler-32 trailer.
        var pixels = new byte[2 * 2 * 4];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)(200 - i * 9);
        byte[] png = PngWriter.Encode(new TextureData(2, 2, pixels));

        int offset = 8;   // signature
        var idat = new MemoryStream();
        while (offset < png.Length)
        {
            int length = (png[offset] << 24) | (png[offset + 1] << 16)
                       | (png[offset + 2] << 8) | png[offset + 3];
            uint crc = 0xFFFFFFFF;
            for (int i = offset + 4; i < offset + 8 + length; i++)
            {
                crc ^= png[i];
                for (int k = 0; k < 8; k++)
                    crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            crc ^= 0xFFFFFFFF;
            uint stored = (uint)((png[offset + 8 + length] << 24)
                | (png[offset + 9 + length] << 16)
                | (png[offset + 10 + length] << 8)
                | png[offset + 11 + length]);
            Assert.Equal(stored, crc);

            string type = System.Text.Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT")
                idat.Write(png, offset + 8, length);
            offset += 12 + length;
        }

        idat.Position = 0;
        using var inflate = new System.IO.Compression.ZLibStream(
            idat, System.IO.Compression.CompressionMode.Decompress);
        var scanlines = new MemoryStream();
        inflate.CopyTo(scanlines);   // throws if the Adler-32 trailer is wrong
        byte[] raw = scanlines.ToArray();
        Assert.Equal((2 * 4 + 1) * 2, raw.Length);
        Assert.Equal(0, raw[0]);                             // filter byte, row 0
        Assert.Equal(pixels[..8], raw[1..9]);
        Assert.Equal(0, raw[9]);                             // filter byte, row 1
        Assert.Equal(pixels[8..], raw[10..]);
    }

    [Fact]
    public void PngWriter_ValidatesInput()
    {
        Assert.Throws<InvalidOperationException>(
            () => PngWriter.Encode(new TextureData(2, 2, new byte[3])));
        Assert.Throws<ArgumentNullException>(() => PngWriter.Encode(null!));
    }

    /// <summary>The 629-byte JPEG fixture, written to a temp file once per
    /// run (kept out of the source as a byte wall; the bytes ARE the
    /// fixture — regenerate with: PIL Image.new('RGB',(2,2),(128,)*3)
    /// .save(..., 'JPEG', quality=95)).</summary>
    private static readonly Lazy<string> JpegFixturePath = new(() =>
    {
        string path = Path.Combine(Path.GetTempPath(),
            $"engine-tests-gray2x2-{Environment.ProcessId}.jpg");
        File.WriteAllBytes(path, Convert.FromBase64String(Jpeg2X2Base64));
        return path;
    });

    // Same bytes as the provenance note above, base64 to keep the file sane.
    private const string Jpeg2X2Base64 =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAIBAQEBAQIBAQECAgICAgQDAgICAgUEBAMEBgUGBgYFBgYG" +
        "BwkIBgcJBwYGCAsICQoKCgoKBggLDAsKDAkKCgr/2wBDAQICAgICAgUDAwUKBwYHCgoKCgoKCgoKCgoK" +
        "CgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgr/wAARCAACAAIDASIAAhEBAxEB/8QA" +
        "HwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIh" +
        "MUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVW" +
        "V1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG" +
        "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQF" +
        "BgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAV" +
        "YnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOE" +
        "hYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq" +
        "8vP09fb3+Pn6/9oADAMBAAIRAxEAPwAooooA/9k=";
}
