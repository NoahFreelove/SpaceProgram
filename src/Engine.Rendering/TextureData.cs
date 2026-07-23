using System;

namespace Engine.Rendering;

/// <summary>
/// Decoded RGBA8 image, CPU-side and headless-testable. Tightly packed,
/// 4 bytes per pixel, row-major with <b>row 0 = the TOP of the source
/// image</b> — the engine's UV convention is the glTF/image convention
/// (v = 0 samples row 0, i.e. the image top), so decoded pixels upload
/// verbatim with no vertical flip anywhere (PRECISION.md §36).
/// </summary>
/// <param name="Width">Width in pixels, ≥ 1.</param>
/// <param name="Height">Height in pixels, ≥ 1.</param>
/// <param name="Pixels">RGBA8 bytes, length Width × Height × 4.</param>
public sealed record TextureData(int Width, int Height, byte[] Pixels)
{
    /// <summary>Throws if dimensions are non-positive or the pixel buffer
    /// length does not match Width × Height × 4. Called by
    /// <see cref="ForwardRenderer.CreateTexture"/>; callable from tests.</summary>
    public void Validate()
    {
        if (Width < 1 || Height < 1)
            throw new InvalidOperationException(
                $"Texture dimensions must be positive (got {Width}×{Height}).");
        long expected = (long)Width * Height * 4;
        if (Pixels.LongLength != expected)
            throw new InvalidOperationException(
                $"Pixel buffer length {Pixels.LongLength} != Width×Height×4 = {expected}.");
    }
}
