using System;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Owned GL texture of any dimension with immutable storage.</summary>
internal sealed class GpuTexture : IDisposable
{
    private readonly GL _gl;
    internal uint Handle { get; }
    internal TextureTarget Target { get; }
    internal SizedInternalFormat Format { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal int Depth { get; }
    internal int Levels { get; }

    internal GpuTexture(GL gl, TextureTarget target, SizedInternalFormat format, int width, int height, int depth = 1, int levels = 1, int samples = 1, bool repeat = false)
    {
        _gl = gl; Target = target; Format = format; Width = width; Height = height; Depth = depth; Levels = levels;
        gl.CreateTextures(target, 1, out uint handle); Handle = handle;
        if (target == TextureTarget.Texture2DMultisample) { gl.TextureStorage2DMultisample(handle, (uint)samples, format, (uint)width, (uint)height, true); return; }
        if (target is TextureTarget.Texture3D or TextureTarget.Texture2DArray) gl.TextureStorage3D(handle, (uint)levels, format, (uint)width, (uint)height, (uint)depth);
        else gl.TextureStorage2D(handle, (uint)levels, format, (uint)width, (uint)height);
        var wrap = (int)(repeat ? GLEnum.Repeat : GLEnum.ClampToEdge);
        gl.TextureParameter(handle, TextureParameterName.TextureWrapS, wrap);
        gl.TextureParameter(handle, TextureParameterName.TextureWrapT, wrap);
        gl.TextureParameter(handle, TextureParameterName.TextureWrapR, wrap);
        gl.TextureParameter(handle, TextureParameterName.TextureMinFilter, (int)(levels > 1 ? GLEnum.LinearMipmapLinear : GLEnum.Linear));
        gl.TextureParameter(handle, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
    }

    /// <summary>Uploads tightly packed RGB floats into a two-dimensional texture.</summary>
    internal unsafe GpuTexture Upload(ReadOnlySpan<float> rgb)
    {
        if (rgb.Length != Width * Height * 3) throw new ArgumentException("Pixel count mismatch.", nameof(rgb));
        fixed (float* p = rgb) _gl.TextureSubImage2D(Handle, 0, 0, 0, (uint)Width, (uint)Height, PixelFormat.Rgb, PixelType.Float, p);
        return this;
    }
    internal void Bind(uint unit) => _gl.BindTextureUnit(unit, Handle);
    internal void BindImage(uint unit, int level = 0, BufferAccessARB access = BufferAccessARB.WriteOnly) =>
        _gl.BindImageTexture(unit, Handle, level, true, 0, access, (InternalFormat)Format);
    /// <summary>Reads along the strip of ground that a pixel near the horizon covers.</summary>
    internal void SetAnisotropy(float reads) => _gl.TextureParameter(Handle, (TextureParameterName)GLEnum.TextureMaxAnisotropy, reads);
    internal void GenerateMipmaps() => _gl.GenerateTextureMipmap(Handle);
    public void Dispose() => _gl.DeleteTexture(Handle);
}

/// <summary>Framebuffer over textures it owns.</summary>
internal sealed class RenderTarget : IDisposable
{
    private readonly GL _gl;
    private uint _colorOnly;
    internal uint Handle { get; }
    internal GpuTexture? Color { get; }
    internal GpuTexture? Second { get; }
    internal GpuTexture? Depth { get; }
    internal int Width { get; }
    internal int Height { get; }

    internal RenderTarget(GL gl, int width, int height, SizedInternalFormat? color, SizedInternalFormat? depth = null, int samples = 1, SizedInternalFormat? second = null)
    {
        _gl = gl; Width = width; Height = height; gl.CreateFramebuffers(1, out uint handle); Handle = handle;
        var target = samples > 1 ? TextureTarget.Texture2DMultisample : TextureTarget.Texture2D;
        if (color is { } c) { Color = new(gl, target, c, width, height, samples: samples); gl.NamedFramebufferTexture(handle, FramebufferAttachment.ColorAttachment0, Color.Handle, 0); }
        else { gl.NamedFramebufferDrawBuffer(handle, ColorBuffer.None); gl.NamedFramebufferReadBuffer(handle, ColorBuffer.None); }
        if (second is { } s)
        {
            Second = new(gl, target, s, width, height, samples: samples); gl.NamedFramebufferTexture(handle, FramebufferAttachment.ColorAttachment1, Second.Handle, 0);
            gl.NamedFramebufferDrawBuffers(handle, 2, [ColorBuffer.ColorAttachment0, ColorBuffer.ColorAttachment1]);
        }
        if (depth is { } d) { Depth = new(gl, target, d, width, height, samples: samples); gl.NamedFramebufferTexture(handle, FramebufferAttachment.DepthAttachment, Depth.Handle, 0); }
        var status = gl.CheckNamedFramebufferStatus(handle, FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete) throw new InvalidOperationException($"Framebuffer {width}x{height} {color} {depth} x{samples}: {status}.");
    }
    internal void Bind() { _gl.BindFramebuffer(FramebufferTarget.Framebuffer, Handle); _gl.Viewport(0, 0, (uint)Width, (uint)Height); }
    /// <summary>Binds the colour alone, so that a shader may read the depth while drawing.</summary>
    internal void BindColor()
    {
        if (_colorOnly == 0) { _gl.CreateFramebuffers(1, out _colorOnly); _gl.NamedFramebufferTexture(_colorOnly, FramebufferAttachment.ColorAttachment0, Color!.Handle, 0); }
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _colorOnly); _gl.Viewport(0, 0, (uint)Width, (uint)Height);
    }
    public void Dispose() { _gl.DeleteFramebuffer(Handle); if (_colorOnly != 0) _gl.DeleteFramebuffer(_colorOnly); Color?.Dispose(); Second?.Dispose(); Depth?.Dispose(); }
}
