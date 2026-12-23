using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>GPU storage shared by the terrain of every body: numbered slots, each holding one tile's mesh, maps and constants.</summary>
/// <remarks>Maps are packed several to a texture layer because drivers only promise 2048 layers. Texel centres
/// lie on the tile's edge, so filtering never reaches a neighbour in the sheet.</remarks>
internal sealed class TilePool : IDisposable
{
    internal const int Columns = 4;
    [StructLayout(LayoutKind.Sequential)]
    private struct TileConstants { internal Vector4 East, North, Up, Body, Near, Far; internal Details Detail; }
    [System.Runtime.CompilerServices.InlineArray(TerrainTile.DetailOctaves)] private struct Details { private Vector4 _first; }

    private readonly GL _gl; private readonly uint _vertices, _constants, _vao; private readonly GpuTexture _slopes, _cover, _rock, _shore;
    private readonly Stack<int> _free = new();
    internal int Slots { get; }
    /// <summary>Texels along one side of a tile's maps.</summary>
    internal int Side { get; }
    internal int Free => _free.Count;

    internal unsafe TilePool(GL gl, uint indices, int slots, int side)
    {
        _gl = gl; Slots = slots; Side = side; for (int i = slots - 1; i >= 0; i--) _free.Push(i);
        gl.CreateBuffers(1, out _vertices); gl.NamedBufferStorage(_vertices, (nuint)slots * TerrainTile.VertexCount * TerrainTile.FloatsPerVertex * sizeof(float), null, BufferStorageMask.DynamicStorageBit);
        gl.CreateBuffers(1, out _constants); gl.NamedBufferStorage(_constants, (nuint)(slots * sizeof(TileConstants)), null, BufferStorageMask.DynamicStorageBit);
        gl.CreateVertexArrays(1, out _vao); gl.VertexArrayVertexBuffer(_vao, 0, _vertices, 0, TerrainTile.FloatsPerVertex * sizeof(float)); gl.VertexArrayElementBuffer(_vao, indices);
        for (uint a = 0; a < 2; a++) { gl.EnableVertexArrayAttrib(_vao, a); gl.VertexArrayAttribFormat(_vao, a, 3, VertexAttribType.Float, false, a * 3 * sizeof(float)); gl.VertexArrayAttribBinding(_vao, a, 0); }
        int layers = (slots + Columns * Columns - 1) / (Columns * Columns); GpuTexture Sheet(SizedInternalFormat format) => new(gl, TextureTarget.Texture2DArray, format, side * Columns, side * Columns, layers);
        _slopes = Sheet((SizedInternalFormat)GLEnum.RG16SNorm); _cover = Sheet(SizedInternalFormat.Rgba8); _rock = Sheet(SizedInternalFormat.Rgba8); _shore = Sheet((SizedInternalFormat)GLEnum.R16SNorm);
    }

    internal bool TryRent(out int slot) => _free.TryPop(out slot);
    internal void Release(int slot) => _free.Push(slot);

    internal unsafe void Upload(int slot, TileData tile)
    {
        fixed (float* p = tile.Vertices) _gl.NamedBufferSubData(_vertices, (nint)((long)slot * TerrainTile.VertexCount * TerrainTile.FloatsPerVertex * sizeof(float)), (nuint)(tile.Vertices.Length * sizeof(float)), p);
        var up = Engine.Core.CameraRelative.ToRenderDirection(tile.Up); var constants = new TileConstants
        {
            East = new(Engine.Core.CameraRelative.ToRenderDirection(tile.East), (float)tile.ShoreScale), North = new(Engine.Core.CameraRelative.ToRenderDirection(tile.North), 0), Up = new(up, 0), Body = new(Engine.Core.CameraRelative.ToRenderDirection(tile.Origin / 1000), (float)tile.Skirt),
            Near = new(TerrainTile.PatternOrigin(tile.Origin, TerrainTile.PatternNear), 0), Far = new(TerrainTile.PatternOrigin(tile.Origin, TerrainTile.PatternFar), 0),
        };
        TerrainTile.DetailOrigins(tile.Origin, constants.Detail); _gl.NamedBufferSubData(_constants, slot * sizeof(TileConstants), (nuint)sizeof(TileConstants), &constants);
        if (tile.Shape.Ground is null) return;
        int x = slot % Columns * Side, y = slot / Columns % Columns * Side, layer = slot / (Columns * Columns); uint s = (uint)Side; _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        fixed (short* p = tile.Slopes) _gl.TextureSubImage3D(_slopes.Handle, 0, x, y, layer, s, s, 1, PixelFormat.RG, PixelType.Short, p);
        fixed (byte* p = tile.Cover) _gl.TextureSubImage3D(_cover.Handle, 0, x, y, layer, s, s, 1, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        fixed (byte* p = tile.Rock) _gl.TextureSubImage3D(_rock.Handle, 0, x, y, layer, s, s, 1, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        if (tile.Shape.OceanLevel is null) return;
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 2); fixed (short* p = tile.Shore) _gl.TextureSubImage3D(_shore.Handle, 0, x, y, layer, s, s, 1, PixelFormat.Red, PixelType.Short, p); _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
    }

    internal void Bind() { _gl.BindVertexArray(_vao); _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, 4, _constants); _slopes.Bind(14); _cover.Bind(15); _rock.Bind(16); _shore.Bind(25); }
    public void Dispose() { _gl.DeleteVertexArray(_vao); _gl.DeleteBuffer(_vertices); _gl.DeleteBuffer(_constants); _slopes.Dispose(); _cover.Dispose(); _rock.Dispose(); _shore.Dispose(); }
}
