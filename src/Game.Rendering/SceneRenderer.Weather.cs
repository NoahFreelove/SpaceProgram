using System;
using System.Threading.Tasks;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Clouds drift over the ground, and what lies below changes them: deserts dry the air, forests feed towers, even decks keep to the sea.
public sealed partial class SceneRenderer
{
    private const int LandSize = 48;

    /// <summary>Makes the map of land below a body's clouds as soon as its ground is known. Craters are too small to matter.</summary>
    private unsafe void LearnLand(BodyFrame body)
    {
        if (body.Look.Clouds is null || body.Resources.Land is not null || body.Shape.Ground is null) return;
        var map = new GpuTexture(_gl, TextureTarget.TextureCubeMap, SizedInternalFormat.RG8, LandSize, LandSize); body.Resources.Land = map;
        fixed (byte* p = LandBelow(body.Shape, LandSize)) { _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1); _gl.TextureSubImage3D(map.Handle, 0, 0, 0, 0, LandSize, LandSize, 6, PixelFormat.RG, PixelType.UnsignedByte, p); _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4); }
    }

    /// <summary>Share of land and its moisture for every texel of a cube map, 0 to 255.</summary>
    internal static byte[] LandBelow(SurfaceShape shape, int size)
    {
        var map = new byte[size * size * 6 * 2]; double smallest = shape.Radius * Math.PI / 2 / size, sea = shape.OceanLevel ?? double.NegativeInfinity;
        Parallel.For(0, size * 6, line =>
        {
            for (int x = 0; x < size; x++)
            {
                var ground = shape.Ground!.Sample(CubeDirection(line / size, (x + .5) / size * 2 - 1, (line % size + .5) / size * 2 - 1), smallest); int at = (line * size + x) * 2;
                map[at] = ground.Height >= sea ? (byte)255 : (byte)0; map[at + 1] = (byte)Math.Round(255 * Math.Clamp(ground.Moisture, 0, 1));
            }
        });
        return map;
    }

    /// <summary>Direction to a point of a cube map's face, both coordinates from -1 to 1, as OpenGL lays the faces out.</summary>
    internal static Vec3d CubeDirection(int face, double x, double y) => (face switch
    {
        0 => new Vec3d(1, -y, -x), 1 => new(-1, -y, x), 2 => new(x, 1, y), 3 => new(x, -1, -y), 4 => new(x, -y, 1), _ => new(-x, -y, -1),
    }).Normalized();
}
