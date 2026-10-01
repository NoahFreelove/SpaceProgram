using System;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Demo.Phase13c;

// Live-GL regression: actual output footprint and integrated brightness,
// not just a calculation that duplicates the shader's size formula.
internal sealed class ParticleResolutionCheck(WindowLoop loop) : IEngineApp
{
    private IPlatformContext _context = null!;
    private ForwardRenderer _renderer = null!;
    private readonly Vector3[] _point = [new(0, 0, -10)];
    private readonly double[] _energy = new double[2];
    private readonly int[] _width = new int[2];
    private int _frame;
    public double FixedDeltaTime => .02;
    public void Initialize(IPlatformContext context)
    {
        _context = context;
        var size = context.Window!.FramebufferSize;
        _renderer = new ForwardRenderer(context.Gl!, size.X, size.Y, 1, .5);
    }
    public void FixedTick() { }
    public void FrameUpdate(double delta) { }
    public void Render(double alpha)
    {
        if (_frame >= 2) return;
        _renderer.SetQuality(1, _frame == 0 ? .5 : 1);
        _renderer.BeginFrame(new FrameContext(new CameraState(Vec3d.Zero, QuatD.Identity, Math.PI / 3, .05), Vec3d.UnitY));
        _renderer.DrawParticles(_point, 40, Vector4.One);
        _renderer.EndFrame();
        var size = _context.Window!.FramebufferSize;
        var pixels = new byte[size.X * size.Y * 4];
        _context.Gl!.ReadBuffer(ReadBufferMode.Back);
        _context.Gl.ReadPixels<byte>(0, 0, (uint)size.X, (uint)size.Y, PixelFormat.Rgba, PixelType.UnsignedByte, pixels.AsSpan());
        int left = size.X, right = 0;
        int background = pixels[0];
        for (int y = size.Y / 2 - 64; y < size.Y / 2 + 64; y++)
            for (int x = size.X / 2 - 64; x < size.X / 2 + 64; x++)
            {
                int light = Math.Max(0, pixels[(y * size.X + x) * 4] - background);
                _energy[_frame] += light;
                if (light > 8) { left = Math.Min(left, x); right = Math.Max(right, x); }
            }
        _width[_frame] = right - left + 1;
        if (++_frame == 2)
        {
            double ratio = _energy[0] / _energy[1];
            Console.WriteLine($"Particle output widths: half={_width[0]}, full={_width[1]}; brightness ratio={ratio:F4}");
            if (_width[1] <= 0 || Math.Abs(_width[0] - _width[1]) > 3 || !double.IsFinite(ratio) || Math.Abs(ratio - 1) > .1)
                throw new InvalidOperationException("Particle appearance changes with scene resolution.");
            Console.WriteLine("PASS: output particle size/brightness are stable across scene resolutions.");
            loop.RequestExit();
        }
    }
    public void Shutdown() => _renderer.Dispose();
}
