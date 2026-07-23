using System;
using System.IO;
using StbImageSharp;

namespace Engine.Rendering;

/// <summary>
/// The StbImageSharp boundary (the contract's fixed image dependency,
/// first used Phase 6 round 5). Decodes PNG/JPEG (plus the other stb
/// formats) into <see cref="TextureData"/>; every source normalizes to
/// RGBA8 with alpha = 255 filled for alpha-less sources. Pure CPU — no
/// GL, fully headless-testable. Upload via
/// <see cref="ForwardRenderer.CreateTexture"/>.
/// </summary>
public static class TextureLoader
{
    /// <summary>Loads and decodes an image file. IO failures (missing file,
    /// permissions) propagate as their natural IO exceptions; decode
    /// failures throw <see cref="InvalidDataException"/> (the
    /// <see cref="GltfMeshLoader"/> convention).</summary>
    public static TextureData Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Decode(File.ReadAllBytes(path));
    }

    /// <summary>Decodes an in-memory encoded image (a .glb-embedded PNG,
    /// a file already read). Throws <see cref="InvalidDataException"/> when
    /// the bytes are not a decodable image.</summary>
    public static TextureData Decode(ReadOnlySpan<byte> encodedBytes)
    {
        if (encodedBytes.IsEmpty)
            throw new InvalidDataException("Empty image data.");
        ImageResult image;
        try
        {
            image = ImageResult.FromMemory(
                encodedBytes.ToArray(), ColorComponents.RedGreenBlueAlpha);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Image decode failed: {ex.Message}", ex);
        }
        return new TextureData(image.Width, image.Height, image.Data);
    }
}
