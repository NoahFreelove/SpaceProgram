using System;
using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Render targets and everything between the finished scene and the window.
public sealed partial class SceneRenderer
{
    private readonly record struct QualitySettings(int Samples, double Scale, int SkySteps, int HazeSteps, int CloudSteps, int CloudDivisor, int ShadowSize, double CellPixels, int BloomLevels, int TileSlots, int TileMaps, int ReliefSize, int ReliefLevels, (int Sun, int Around, int Out) ReliefEffort, double Scatter, bool TreeShadows, int ScatterTriangles, int PlumeSteps, long PlumePixels, int StoneShadows);
    private static QualitySettings SettingsOf(RenderQuality quality) => quality switch
    {
        RenderQuality.Low => new(2, .62, 12, 5, 20, 3, 1024, 16, 5, 640, 65, 256, 3, (36, 4, 5), .35, false, 400_000, 22, 60_000, 0),
        RenderQuality.Medium => new(2, 1, 18, 7, 34, 2, 2048, 12, 6, 1024, 65, 512, 4, (56, 8, 7), .7, true, 2_000_000, 28, 400_000, 1024),
        _ => new(4, 1, 28, 10, 56, 2, 4096, 9, 7, 2048, 65, 768, 4, (80, 12, 8), 1, true, 6_000_000, 36, 900_000, 2048),
    };
    private QualitySettings Settings => SettingsOf(_quality);

    private RenderTarget _scene = null!, _resolved = null!, _clouds = null!, _cloudsSmooth = null!, _cloudsFar = null!, _cloudsFarSmooth = null!, _cloudsShown = null!, _shadowTarget = null!;
    private RenderTarget[] _bloom = [];
    private GpuTexture _exposure = null!;
    private ShaderProgram _resolve = null!, _bloomDown = null!, _bloomUp = null!, _histogram = null!, _expose = null!, _composite = null!;
    private uint _histogramBuffer;
    private int _framesSinceCut;
    private long _lastFrame;
    private Engine.Core.Vec3d _lastEye;

    private unsafe void CreateTargets()
    {
        if (_resolve is null)
        {
            _resolve = ShaderProgram.Fullscreen(_gl, "resolve.frag"); _bloomDown = ShaderProgram.Fullscreen(_gl, "bloomdown.frag"); _bloomUp = ShaderProgram.Fullscreen(_gl, "bloomup.frag");
            _histogram = ShaderProgram.Compute(_gl, "histogram.comp"); _expose = ShaderProgram.Compute(_gl, "exposure.comp"); _composite = ShaderProgram.Graphics(_gl, "composite.vert", "composite.frag");
            _gl.CreateBuffers(1, out _histogramBuffer); var zero = new uint[128]; fixed (uint* p = zero) _gl.NamedBufferStorage(_histogramBuffer, 512, p, BufferStorageMask.None);
            _exposure = new(_gl, TextureTarget.Texture2D, SizedInternalFormat.R32f, 1, 1); float one = 1; _gl.TextureSubImage2D(_exposure.Handle, 0, 0, 0, 1, 1, PixelFormat.Red, PixelType.Float, &one);
        }
        DisposeSizedTargets(); var s = Settings; int w = Math.Max(1, (int)(Width * s.Scale)), h = Math.Max(1, (int)(Height * s.Scale));
        _gl.GetInteger(GLEnum.MaxSamples, out int most);
        _scene = new(_gl, w, h, SizedInternalFormat.Rgba16f, SizedInternalFormat.DepthComponent32f, Math.Max(2, Math.Min(most, s.Samples))); _resolved = new(_gl, w, h, SizedInternalFormat.Rgba16f);
        // Clouds are soft, so past about 1080 lines extra rays buy nothing.
        int divisor = _quality == RenderQuality.High && h <= 1100 ? 1 : s.CloudDivisor;
        RenderTarget CloudTarget(int divisor) => new(_gl, Math.Max(1, w / divisor), Math.Max(1, h / divisor), SizedInternalFormat.Rgba16f, second: SizedInternalFormat.R32f);
        _clouds = CloudTarget(divisor); _cloudsSmooth = CloudTarget(divisor); (_cloudsFar, _cloudsFarSmooth) = divisor > 2 ? (CloudTarget(2), CloudTarget(2)) : (_clouds, _cloudsSmooth); _cloudsShown = _cloudsSmooth;
        _shadowTarget2?.Dispose(); _shadowTarget2 = null; _shadowTarget = new(_gl, s.ShadowSize, s.ShadowSize, null, SizedInternalFormat.DepthComponent32f);
        _bloom = new RenderTarget[s.BloomLevels]; for (int i = 0; i < _bloom.Length; i++) _bloom[i] = new(_gl, Math.Max(1, w >> i + 1), Math.Max(1, h >> i + 1), SizedInternalFormat.R11fG11fB10f);
        _framesSinceCut = 0;
    }
    private void DisposeSizedTargets() { _scene?.Dispose(); _resolved?.Dispose(); _clouds?.Dispose(); _cloudsSmooth?.Dispose(); if (_cloudsFar != _clouds) { _cloudsFar?.Dispose(); _cloudsFarSmooth?.Dispose(); } _shadowTarget?.Dispose(); foreach (var level in _bloom) level.Dispose(); }

    private void RenderPost()
    {
        _gl.Disable(EnableCap.DepthTest); _gl.Disable(EnableCap.CullFace); _gl.Disable(EnableCap.Blend); _gl.DepthMask(false); int samples = Math.Max(2, Settings.Samples);
        _timers.Begin("resolve"); _resolved.Bind(); _scene.Color!.Bind(0); _exposure.Bind(1); _resolve.Set("uSamples", samples); DrawFullscreen(_resolve, _resolved, 9);

        _timers.Begin("bloom"); var source = _resolved;
        for (int i = 0; i < _bloom.Length; i++) { _bloom[i].Bind(); source.Color!.Bind(0); _bloomDown.Set("uLimit", i == 0 ? 60f : 0f); DrawFullscreen(_bloomDown, _bloom[i], 13); source = _bloom[i]; }

        _timers.Begin("exposure"); Meter(_bloom[Math.Min(2, _bloom.Length - 1)]);

        _timers.Begin("bloom up"); _gl.Enable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        for (int i = _bloom.Length - 1; i > 0; i--) { _bloom[i - 1].Bind(); _bloom[i].Color!.Bind(0); _bloomUp.Set("uWeight", .58f); DrawFullscreen(_bloomUp, _bloom[i - 1], 9); }
        _gl.Disable(EnableCap.Blend);

        _timers.Begin("composite"); _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0); _gl.Viewport(0, 0, (uint)Width, (uint)Height);
        _resolved.Color!.Bind(0); _bloom[0].Color!.Bind(1); _exposure.Bind(2); var composite = For(_composite, null); composite.Set("uDisc", SunDisc); composite.Set("uBloomAmount", .055f); composite.Set("uManualExposure", _view.Exposure); composite.Set("uSharpen", Settings.Scale < 1 ? 1f : 0f); DrawFullscreen(composite, Width, Height, 16);
    }

    private void Meter(RenderTarget source)
    {
        // A jump of the camera is a cut: the eye should not visibly adjust to a new scene.
        var eye = _view.Camera.WorldPosition; double scale = Math.Max(1000, _host?.Altitude ?? 1e9); if ((eye - _lastEye).Length > scale * 3) _framesSinceCut = 0; _lastEye = eye;
        long now = Stopwatch.GetTimestamp(); double dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds, 1 / 120.0, 1 / 15.0); _lastFrame = now;
        _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 3, _histogramBuffer); source.Color!.Bind(0); _histogram.Use(); _gl.DispatchCompute((uint)(source.Width + 15) / 16, (uint)(source.Height + 15) / 16, 1); _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit);
        _exposure.BindImage(0, access: BufferAccessARB.ReadWrite); _expose.Set("uAdapt", _framesSinceCut++ < 12 ? 1f : (float)(1 - Math.Exp(-dt * 1.8))); _expose.Set("uRange", new Vector2(.03f, Math.Max(.03f, Math.Min(_view.ExposureCeiling, _starCeiling)))); _expose.Set("uPixels", source.Width * source.Height * 11f); _starCeiling = float.MaxValue;
        _expose.Use(); _gl.DispatchCompute(1, 1, 1); _gl.MemoryBarrier(MemoryBarrierMask.TextureFetchBarrierBit | MemoryBarrierMask.ShaderStorageBarrierBit | MemoryBarrierMask.ShaderImageAccessBarrierBit);
    }

    private void DisposeTargets() { DisposeSizedTargets(); _exposure.Dispose(); _gl.DeleteBuffer(_histogramBuffer); foreach (var p in new[] { _resolve, _bloomDown, _bloomUp, _histogram, _expose, _composite }) p.Dispose(); }
}
