using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>A lump of rock of any size, from ring grains to pieces of a moon.</summary>
/// <param name="Seed">0..1; decides its shape and markings.</param>
/// <param name="Kelvin">Temperature; it glows through its cracks from about 700.</param>
/// <param name="Brightness">Multiplies reflected light: below 1 for charred, above for a facet catching the sun.</param>
/// <param name="Elongation">0 for a lump, 1 for a splinter.</param>
/// <param name="Tint">Share of the light it gives back, linear; the grey of all the others unless given.</param>
public readonly record struct Rock(Vec3d Position, QuatD Orientation, double Radius, float Seed, float Kelvin = 0, float Brightness = 1, float Elongation = 1, Vector3? Tint = null);

// Instanced rocks. They are solid: drawn with the terrain, they hide and are hidden like anything else.
public sealed partial class SceneRenderer
{
    private const int MaxRocks = 4096, MaxFineRocks = 64, FineRockPixels = 14, TinyRockPixels = 3;
    [StructLayout(LayoutKind.Sequential)] private struct RockInstance { internal Vector4 Place, Turn, Look, Tint; }
    private readonly RockInstance[] _rocks = new RockInstance[MaxRocks], _fineRocks = new RockInstance[MaxFineRocks];
    private int _rockCount, _tinyCount, _fineCount, _tinyIndices, _coarseIndices, _fineIndices;
    private static readonly Vector3 RockTint = new(.36f, .345f, .33f);
    private ShaderProgram? _rock;
    private uint _rockVao, _rockShape, _rockIndex, _rockBuffer;

    /// <summary>Adds a rock for this frame. Beyond a few thousand the rest are dropped.</summary>
    public void DrawRock(in Rock rock)
    {
        Vec3d to = rock.Position - _view.Camera.WorldPosition; double distance = to.Length; if (distance < rock.Radius * .2) return;
        double pixels = rock.Radius / Math.Max(distance, 1e-3) * Height / (2 * Math.Tan(_view.Camera.VerticalFovRadians / 2)); if (pixels < _budget.RockPixels) return;
        var q = CameraRelative.ToRenderRotation(rock.Orientation);
        var made = new RockInstance { Place = new(CameraRelative.ToRenderDirection(to / 1000), (float)(rock.Radius / 1000)),
            Turn = new(q.X, q.Y, q.Z, q.W), Look = new(rock.Kelvin, rock.Seed, rock.Brightness, rock.Elongation), Tint = new(rock.Tint ?? RockTint, 1) };
        if (pixels > FineRockPixels && _fineCount < _budget.FineRocks) _fineRocks[_fineCount++] = made; else if (_rockCount + _tinyCount >= _budget.Rocks) return;
        else if (pixels > TinyRockPixels) _rocks[_rockCount++] = made; else _rocks[MaxRocks - ++_tinyCount] = made;   // from the far end
    }

    private unsafe void CreateRocks()
    {
        if (_rock is not null) return;
        _rock = ShaderProgram.Graphics(_gl, "rock.vert", "rock.frag", _limits);
        var points = new List<Vector3>(); var indices = new List<uint>(); Subdivide(1, points, indices); _tinyIndices = indices.Count;
        Subdivide(2, points, indices); _coarseIndices = indices.Count - _tinyIndices;
        Subdivide(_budget.FineSplits, points, indices); _fineIndices = indices.Count - _tinyIndices - _coarseIndices;
        _gl.CreateBuffers(1, out _rockShape); _gl.CreateBuffers(1, out _rockIndex); _gl.CreateBuffers(1, out _rockBuffer); _gl.CreateVertexArrays(1, out _rockVao);
        fixed (Vector3* p = CollectionsMarshal.AsSpan(points)) _gl.NamedBufferStorage(_rockShape, (nuint)(points.Count * sizeof(Vector3)), p,
            BufferStorageMask.None);
        fixed (uint* p = CollectionsMarshal.AsSpan(indices)) _gl.NamedBufferStorage(_rockIndex, (nuint)(indices.Count * sizeof(uint)), p, BufferStorageMask.None);
        _gl.NamedBufferStorage(_rockBuffer, (nuint)((MaxRocks + _fineRocks.Length) * sizeof(RockInstance)), null, BufferStorageMask.DynamicStorageBit);
        _gl.VertexArrayElementBuffer(_rockVao, _rockIndex); _gl.VertexArrayVertexBuffer(_rockVao, 0, _rockShape, 0, (uint)sizeof(Vector3));
        _gl.VertexArrayVertexBuffer(_rockVao, 1, _rockBuffer, 0, (uint)sizeof(RockInstance)); _gl.VertexArrayBindingDivisor(_rockVao, 1, 1);
        for (uint a = 0; a < 5; a++) { _gl.EnableVertexArrayAttrib(_rockVao, a);
            _gl.VertexArrayAttribFormat(_rockVao, a, a == 0 ? 3 : 4, VertexAttribType.Float, false, a == 0 ? 0 : (a - 1) * 16);
            _gl.VertexArrayAttribBinding(_rockVao, a, a == 0 ? 0u : 1u); }
    }

    /// <summary>Appends an icosahedron split <paramref name="times"/> times and pushed out to the unit sphere.</summary>
    internal static void Subdivide(int times, List<Vector3> points, List<uint> indices)
    {
        uint first = (uint)points.Count; float g = (1 + MathF.Sqrt(5)) / 2;
        foreach (var (x, y, z) in new[] { (-1f, g, 0f), (1, g, 0), (-1, -g, 0), (1, -g, 0), (0, -1, g), (0, 1, g), (0, -1, -g), (0, 1, -g), (g, 0, -1),
            (g, 0, 1), (-g, 0, -1), (-g, 0, 1) }) points.Add(Vector3.Normalize(new(x, y, z)));
        var faces = new List<uint>();
        foreach (uint i in new uint[] { 0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8, 3, 9, 4, 3,
            4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1 }) faces.Add(first + i);
        for (; times > 0; times--)
        {
            var middles = new Dictionary<(uint, uint), uint>(); var next = new List<uint>(faces.Count * 4);
            uint Middle(uint a, uint b) { var key = a < b ? (a, b) : (b, a); if (!middles.TryGetValue(key, out uint m)) {
                middles[key] = m = (uint)points.Count; points.Add(Vector3.Normalize(points[(int)a] + points[(int)b])); } return m; }
            for (int i = 0; i < faces.Count; i += 3) {
                uint a = faces[i], b = faces[i + 1], c = faces[i + 2], ab = Middle(a, b), bc = Middle(b, c), ca = Middle(c, a);
                next.AddRange([a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca]); }
            faces = next;
        }
        indices.AddRange(faces);
    }

    private unsafe void RenderRocks()
    {
        if (_rockCount + _tinyCount + _fineCount == 0) return;
        CreateRocks(); _timers.Begin("rocks"); ResetState(); _gl.Disable(EnableCap.Blend); BindBody(_host); _groundNoise.Bind(2);
        _craterNoise.Bind(3); For(_rock!, _host).Use(); _gl.BindVertexArray(_rockVao);
        fixed (RockInstance* p = _rocks) if (_rockCount > 0) _gl.NamedBufferSubData(_rockBuffer, 0, (nuint)(_rockCount * sizeof(RockInstance)), p);
        fixed (RockInstance* p = _fineRocks) if (_fineCount > 0) _gl.NamedBufferSubData(_rockBuffer, MaxRocks * sizeof(RockInstance),
            (nuint)(_fineCount * sizeof(RockInstance)), p);
        fixed (RockInstance* p = _rocks) if (_tinyCount > 0) _gl.NamedBufferSubData(_rockBuffer, (MaxRocks - _tinyCount) * sizeof(RockInstance),
            (nuint)(_tinyCount * sizeof(RockInstance)), p + MaxRocks - _tinyCount);
        DrawRocks(0, _tinyIndices, MaxRocks - _tinyCount, _tinyCount); DrawRocks(_tinyIndices, _coarseIndices, 0, _rockCount);
        DrawRocks(_tinyIndices + _coarseIndices, _fineIndices, MaxRocks, _fineCount); ResetState();
    }
    private unsafe void DrawRocks(int firstIndex, int indices, int first, int count)
    {
        int most = Math.Max(1, MostTrianglesAtOnce * (Careful ? 1 : 8) * 3 / indices);
        for (int done = 0; done < count; done += most)
        {
            NextPiece(); _gl.DrawElementsInstancedBaseInstance(PrimitiveType.Triangles, (uint)indices, DrawElementsType.UnsignedInt,
                (void*)(firstIndex * sizeof(uint)), (uint)Math.Min(most, count - done), (uint)(first + done)); _drawCalls++;
        }
    }
    private void DisposeRocks() { if (_rock is null) return; _rock.Dispose(); _rock = null; _gl.DeleteBuffer(_rockShape); _gl.DeleteBuffer(_rockIndex); _gl.DeleteBuffer(_rockBuffer);
        _gl.DeleteVertexArray(_rockVao); }
}
