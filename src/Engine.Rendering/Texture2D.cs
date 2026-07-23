using System;
using Silk.NET.OpenGL;

namespace Engine.Rendering;

/// <summary>
/// A texture uploaded to the GPU. Created only by
/// <see cref="ForwardRenderer.CreateTexture"/> (internal ctor — the
/// <see cref="Mesh"/> ownership precedent). Sampling state is fixed, not
/// configurable (Invariant 10): mipmapped trilinear, REPEAT wrap on both
/// axes, anisotropy min(driver max, 8) — chosen for grazing-angle planet
/// surfaces, documented in PRECISION.md §36. Dispose outside frames.
/// </summary>
public sealed class Texture2D : IDisposable
{
    private readonly GL _gl;
    private uint _handle;
    private bool _disposed;

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    internal unsafe Texture2D(GL gl, TextureData data)
    {
        data.Validate();
        _gl = gl;
        Width = data.Width;
        Height = data.Height;

        _handle = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _handle);
        // RGBA8 rows are always 4-byte aligned, so the default unpack
        // alignment of 4 is correct for every width.
        fixed (byte* pixels = data.Pixels)
        {
            gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8,
                (uint)data.Width, (uint)data.Height, 0,
                PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        }
        gl.GenerateMipmap(TextureTarget.Texture2D);
        gl.TexParameter(TextureTarget.Texture2D,
            TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        gl.TexParameter(TextureTarget.Texture2D,
            TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D,
            TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        gl.TexParameter(TextureTarget.Texture2D,
            TextureParameterName.TextureWrapT, (int)TextureWrapMode.Repeat);
        // Anisotropy is core in GL 4.6 (the contract's fixed profile).
        gl.GetFloat(GLEnum.MaxTextureMaxAnisotropy, out float maxAniso);
        gl.TexParameter(TextureTarget.Texture2D,
            TextureParameterName.TextureMaxAnisotropy, MathF.Min(maxAniso, 8f));
        gl.BindTexture(TextureTarget.Texture2D, 0);
    }

    internal void Bind(TextureUnit unit)
    {
        _gl.ActiveTexture(unit);
        _gl.BindTexture(TextureTarget.Texture2D, _handle);
    }

    /// <summary>Releases the GL texture. Idempotent.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _gl.DeleteTexture(_handle);
        _handle = 0;
    }
}
