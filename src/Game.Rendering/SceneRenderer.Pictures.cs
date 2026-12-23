using System;
using Silk.NET.OpenGL;

namespace Game.Rendering;

// Small pictures for menus, taken from what has just been drawn.
public sealed partial class SceneRenderer
{
    /// <summary>A square cut out of the last finished frame, made smaller by averaging. RGBA, top row first, alpha 255. Waits for the graphics card.</summary>
    /// <param name="centreX">Middle of the square in framebuffer pixels from the left.</param>
    /// <param name="centreY">The same from the bottom.</param>
    /// <param name="side">Pixels across before, a multiple of <paramref name="size"/>.</param>
    /// <param name="size">Pixels across afterwards.</param>
    public byte[] ReadSquare(int centreX, int centreY, int side, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(side % size, 0); int by = side / size; var all = new byte[side * side * 4]; _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0); _gl.ReadBuffer(ReadBufferMode.Back); _gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        _gl.ReadPixels<byte>(centreX - side / 2, centreY - side / 2, (uint)side, (uint)side, PixelFormat.Rgba, PixelType.UnsignedByte, all.AsSpan());
        var small = new byte[size * size * 4];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) for (int c = 0; c < 4; c++)
        {
            int sum = 0; for (int j = 0; j < by; j++) for (int i = 0; i < by; i++) sum += all[(((size - 1 - y) * by + j) * side + x * by + i) * 4 + c];
            small[(y * size + x) * 4 + c] = c == 3 ? (byte)255 : (byte)(sum / (by * by));
        }
        return small;
    }
}
