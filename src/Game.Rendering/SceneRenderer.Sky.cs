using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>The night sky: a painted one for each place, and the galaxies themselves when the view is pulled out among them.</summary>
public sealed partial class SceneRenderer
{
    private const int GalaxySteps = 48, StarsAtOnce = 16000;
    /// <summary>Light years over which the painted sky gives way to the galaxies themselves.</summary>
    private const double SkyHolds = 2, SkyGone = 60;

    /// <summary>Everything painted for one place.</summary>
    private sealed record PaintedSky(NightSky? Of, GpuTexture Galaxy, uint Stars, uint Buffer, int Count);
    private PaintedSky _usualSky = null!, _skyNow = null!; private PaintedSky? _ownSky; private ShaderProgram? _wheel;

    /// <summary>For a universe without galaxies: too far away to see.</summary>
    private static readonly GalaxyLook Nowhere = new("", true, new(1e9, 0, 0), Vec3d.UnitY, Vec3d.UnitX, 1, 1, 1, 0, 0, 0, .01, 1, Vector3.Zero, Vector3.Zero);
    private int GalaxySize => Careful ? 512 : 1024;

    private PaintedSky PaintUsualSky()
    {
        const int size = 1024; var cube = new GpuTexture(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.R11fG11fB10f, size, size, levels: 6);
        using (var program = ShaderProgram.Compute(_gl, "galaxy.comp")) { cube.BindImage(0); Dispatch(program, 16, size, size, 6, GalaxyWork); }
        _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits); cube.GenerateMipmaps(); return WithStars(null, cube, StarCatalog.Create(StarSeed, 16000));
    }
    private const ulong StarSeed = 20261222;

    private unsafe PaintedSky WithStars(NightSky? sky, GpuTexture cube, float[] stars)
    {
        int count = stars.Length / StarCatalog.FloatsPerStar; _gl.CreateBuffers(1, out uint buffer); _gl.CreateVertexArrays(1, out uint array);
        fixed (float* p = stars) _gl.NamedBufferStorage(buffer, (nuint)(Math.Max(1, stars.Length) * sizeof(float)), stars.Length > 0 ? p : null, BufferStorageMask.None);
        _gl.VertexArrayVertexBuffer(array, 0, buffer, 0, StarCatalog.FloatsPerStar * sizeof(float));
        for (uint a = 0; a < 2; a++) { _gl.EnableVertexArrayAttrib(array, a); _gl.VertexArrayAttribFormat(array, a, a == 0 ? 4 : 3, VertexAttribType.Float, false, a * 4 * sizeof(float)); _gl.VertexArrayAttribBinding(array, a, 0); }
        return new(sky, cube, array, buffer, count);
    }

    private ShaderProgram Wheel() => _wheel ??= ShaderProgram.Fullscreen(_gl, "galaxy.frag");

    private PaintedSky Paint(NightSky sky)
    {
        // Made ready here, where one waits anyway, and not in the middle of pulling out the map.
        _timers.Begin("night sky"); GpuTexture cube; Wheel();
        if (sky.Usual) cube = _usualSky.Galaxy;
        else
        {
            int size = GalaxySize; cube = new(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.R11fG11fB10f, size, size, levels: 6);
            using var program = ShaderProgram.Compute(_gl, "galaxysky.comp"); _cloudNoise.Bind(3); cube.BindImage(0, access: BufferAccessARB.ReadWrite); int first = 1;
            foreach (var galaxy in Ordered(sky, sky.Place))
            {
                SetGalaxy(program, galaxy, sky.Place); program.Set("uFirst", first); first = 0;
                Dispatch(program, 16, size, size, 6, galaxy.Elliptical ? 40 : GalaxySteps * 4); _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits);
            }
            if (first == 1) { SetGalaxy(program, Nowhere, sky.Place); program.Set("uFirst", 1); Dispatch(program, 16, size, size, 6, 40); _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits); }
            cube.GenerateMipmaps();
        }
        var painted = WithStars(sky, cube, StarCatalog.Create(StarSeed, 16000, sky, sky.Usual ? null : GlowOf(cube))); _timers.End(); return painted;
    }
    /// <summary>How bright a painted sky is, by direction, from a small copy of it.</summary>
    private unsafe Func<Vec3d, double> GlowOf(GpuTexture cube)
    {
        const int size = 64; var small = new float[size * size * 6 * 3]; int level = (int)Math.Log2(GalaxySize / size); fixed (float* p = small) _gl.GetTextureImage(cube.Handle, level, PixelFormat.Rgb, PixelType.Float, (uint)(small.Length * sizeof(float)), p);
        return way =>
        {
            // The way round of faceDirection in galaxysky.comp.
            double x = Math.Abs(way.X), y = Math.Abs(way.Y), z = Math.Abs(way.Z), m = Math.Max(x, Math.Max(y, z)); var (face, u, v) = m == x ? way.X > 0 ? (0, -way.Z, -way.Y) : (1, way.Z, -way.Y) : m == y ? way.Y > 0 ? (2, way.X, way.Z) : (3, way.X, -way.Z) : way.Z > 0 ? (4, way.X, -way.Y) : (5, -way.X, -way.Y);
            int Cell(double c) => Math.Clamp((int)((c / m + 1) / 2 * size), 0, size - 1); int at = ((face * size + Cell(v)) * size + Cell(u)) * 3; return small[at] * .2126 + small[at + 1] * .7152 + small[at + 2] * .0722;
        };
    }

    private void Discard(PaintedSky? sky)
    {
        if (sky is null) return; if (!ReferenceEquals(sky.Galaxy, _usualSky.Galaxy) || ReferenceEquals(sky, _usualSky)) sky.Galaxy.Dispose(); _gl.DeleteBuffer(sky.Buffer); _gl.DeleteVertexArray(sky.Stars);
    }

    /// <summary>Chooses the sky for this frame, painting it first if the place is new.</summary>
    private void ChooseSky(NightSky? sky)
    {
        var before = _skyNow;
        if (sky is null || sky.Usual && sky.Stars.Count == 0) _skyNow = _usualSky;
        else { if (!ReferenceEquals(_ownSky?.Of, sky)) { Discard(_ownSky); _ownSky = null; _ownSky = Paint(sky); } _skyNow = _ownSky!; }
        if (!ReferenceEquals(before, _skyNow)) { _lensSky?.Dispose(); _lensSky = null; }
    }

    /// <summary>Farthest first, the galaxy one is in last. The faintest smudges are left out when there are too many.</summary>
    private static IEnumerable<GalaxyLook> Ordered(NightSky sky, Vec3d eye) =>
        sky.Galaxies.OrderByDescending(g => g.Radius / Math.Max(1, (g.Middle - eye).Length)).Take(24).OrderByDescending(g => (g.Middle - eye).Length / g.Radius);

    private void SetGalaxy(ShaderProgram p, GalaxyLook g, in Vec3d eye)
    {
        Vec3d at = g.Turned(eye - g.Middle) / g.Radius, across = Vec3d.Cross(g.Zero, g.Axis); Vector3 V(in Vec3d v) => CameraRelative.ToRenderDirection(v);
        p.Set("uGalaxyEye", new Vector3((float)at.X, (float)at.Y, (float)at.Z)); p.Set("uGalaxyX", V(g.Zero)); p.Set("uGalaxyY", V(g.Axis)); p.Set("uGalaxyZ", V(across));
        p.Set("uGalaxyShape", new Vector4(g.Arms, (float)(1 / Math.Tan(g.Winding)), (float)g.Bar, (float)g.Bulge)); p.Set("uGalaxyBody", new Vector4((float)g.Thickness, (float)g.Dust, (float)g.Flatness, g.Elliptical ? 1 : 0));
        p.Set("uGalaxyYoung", g.Young); p.Set("uGalaxyOld", g.Old);
    }

    /// <summary>How far the painted sky has given way, 0 to 1.</summary>
    internal static double PulledOut(double lightYears) { double t = Math.Clamp(Math.Log(Math.Max(1e-9, lightYears) / SkyHolds) / Math.Log(SkyGone / SkyHolds), 0, 1); return t * t * (3 - 2 * t); }

    /// <summary>The galaxies as they are seen from where the view has been pulled out to.</summary>
    private void DrawGalaxies(NightSky sky, in Vec3d eye, double share)
    {
        var wheel = Wheel(); _cloudNoise.Bind(3); _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One); wheel.Set("uGain", (float)(GalaxyGain * share)); double tan = Math.Tan(_view.Camera.VerticalFovRadians / 2), aspect = (double)_scene.Width / _scene.Height; int steps = Careful ? 14 : 34;
        foreach (var g in Ordered(sky, eye))
        {
            // Only the part of the picture it can be in.
            double reach = g.Radius * (g.Elliptical ? 1.3 : 1.1); Vec3d to = g.Middle - eye, seen = _view.Camera.WorldOrientation.Conjugate().Rotate(to); double depth = -seen.Z; if (depth < -reach) continue;
            var (low, high) = ScreenRows(depth, seen.Y, reach, tan); var (left, right) = ScreenRows(depth, seen.X, reach, tan * aspect); int x0 = (int)(left * _scene.Width), x1 = (int)Math.Ceiling(right * _scene.Width), y0 = (int)(low * _scene.Height), y1 = (int)Math.Ceiling(high * _scene.Height); if (x1 <= x0 || y1 <= y0) continue;
            SetGalaxy(wheel, g, eye); _box = (x0, y0, x1 - x0, y1 - y0); wheel.Set("uSteps", steps); DrawInBox(wheel, _scene, g.Elliptical ? 8 : steps * 4);
        }
        _gl.BlendFunc(BlendingFactor.One, BlendingFactor.One);
    }
}
