using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Four independent gradient-noise fields evaluated together: usually four
/// octaves of one sum, or four unrelated masks.</summary>
/// <remarks>
/// Only cross-platform <see cref="Vector256"/> operations with IEEE-exact results are
/// used (add, subtract, multiply, floor, bitwise): no fused multiply-add, no estimates
/// and no library transcendentals. Hardware without 256-bit registers runs the same
/// arithmetic in software and gives the same bits (PRECISION.md §64).
/// </remarks>
internal readonly struct NoiseBatch
{
    /// <summary>Adding this to a floored double leaves its integer value, modulo 2^32, in the low word.</summary>
    private const double IntegerBias = 6755399441055744.0;      // 1.5 * 2^52
    private const ulong UnitExponent = 0x4330000000000000UL;    // the bits of 2^52
    /// <summary>Removes the exponent bias and centres a 10-bit field: 2^52 + 511.5.</summary>
    private const double FieldCentre = 4503599627370496.0 + 511.5;
    /// <summary>Brings the noise to a standard deviation of about 0.36 with peaks near ±1.</summary>
    private const double Normalization = 2.0 / 511.5;

    internal readonly Vector256<double> InverseScale;
    private readonly Vector256<double> _offsetX, _offsetY, _offsetZ;
    private readonly Vector256<uint> _seed;

    /// <param name="scales">Lattice spacing of each lane, metres.</param>
    internal NoiseBatch(ReadOnlySpan<double> scales, int seed)
    {
        InverseScale = Vector256.Create(1 / scales[0], 1 / scales[1], 1 / scales[2], 1 / scales[3]);
        // Each lane gets its own origin so lattice planes of different octaves never line up.
        ulong state = unchecked((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL);
        double Offset() { state = Mix(state); return (state >> 44) * (1.0 / 4096); }   // 0..256 in 1/4096 steps
        _offsetX = Vector256.Create(Offset(), Offset(), Offset(), Offset());
        _offsetY = Vector256.Create(Offset(), Offset(), Offset(), Offset());
        _offsetZ = Vector256.Create(Offset(), Offset(), Offset(), Offset());
        var seeds = new ulong[4];
        for (int i = 0; i < 4; i++) { state = Mix(state); seeds[i] = (uint)(state >> 32); }
        _seed = Vector256.Create(seeds).AsUInt32();
    }

    internal static ulong Mix(ulong h)
    {
        h ^= h >> 33; h = unchecked(h * 0xFF51AFD7ED558CCDUL); h ^= h >> 33;
        h = unchecked(h * 0xC4CEB9FE1A85EC53UL); return h ^ h >> 33;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> Word(Vector256<double> floored) => (floored + Vector256.Create(IntegerBias)).AsUInt32();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Field(Vector256<uint> hash, int shift) =>
        ((hash >>> shift).AsUInt64() & Vector256.Create(0x3FFUL) | Vector256.Create(UnitExponent)).AsDouble() - Vector256.Create(FieldCentre);

    /// <summary>One lattice corner: a hashed gradient and its dot product with the offset from the corner.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Corner(Vector256<uint> hash, Vector256<double> x, Vector256<double> y, Vector256<double> z,
        out Vector256<double> gx, out Vector256<double> gy, out Vector256<double> gz)
    {
        hash ^= hash >>> 15; hash *= Vector256.Create(0x2C1B3C6DU); hash ^= hash >>> 12;
        gx = Field(hash, 0); gy = Field(hash, 10); gz = Field(hash, 20);
        return gx * x + gy * y + gz * z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Mix(Vector256<double> a, Vector256<double> b, Vector256<double> t) => a + (b - a) * t;

    /// <summary>Noise values at <paramref name="p"/> (metres), roughly in [-1, 1].</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal readonly Vector256<double> Evaluate(in Vec3d p) => Evaluate(p, out _, out _, out _, false);

    /// <summary>Noise values and their gradients per metre.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly Vector256<double> Evaluate(in Vec3d p, out Vector256<double> dx, out Vector256<double> dy, out Vector256<double> dz) =>
        Evaluate(p, out dx, out dy, out dz, true);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly Vector256<double> Evaluate(in Vec3d p, out Vector256<double> dx, out Vector256<double> dy, out Vector256<double> dz, bool gradient)
    {
        Vector256<double> one = Vector256.Create(1.0);
        Vector256<double> px = Vector256.Create(p.X) * InverseScale + _offsetX;
        Vector256<double> py = Vector256.Create(p.Y) * InverseScale + _offsetY;
        Vector256<double> pz = Vector256.Create(p.Z) * InverseScale + _offsetZ;
        Vector256<double> ix = Vector256.Floor(px), iy = Vector256.Floor(py), iz = Vector256.Floor(pz);
        Vector256<double> x0 = px - ix, y0 = py - iy, z0 = pz - iz, x1 = x0 - one, y1 = y0 - one, z1 = z0 - one;

        Vector256<uint> kx = Vector256.Create(0x8DA6B343U), ky = Vector256.Create(0xD8163841U), kz = Vector256.Create(0xCB1AB31FU);
        Vector256<uint> hx0 = Word(ix) * kx, hy0 = Word(iy) * ky, hz0 = Word(iz) * kz ^ _seed;
        Vector256<uint> hx1 = hx0 + kx, hy1 = hy0 + ky, hz1 = Word(iz) * kz + kz ^ _seed;
        Vector256<uint> h00 = hy0 ^ hz0, h10 = hy1 ^ hz0, h01 = hy0 ^ hz1, h11 = hy1 ^ hz1;

        var n000 = Corner(hx0 ^ h00, x0, y0, z0, out var ax, out var ay, out var az);
        var n100 = Corner(hx1 ^ h00, x1, y0, z0, out var bx, out var by, out var bz);
        var n010 = Corner(hx0 ^ h10, x0, y1, z0, out var cx, out var cy, out var cz);
        var n110 = Corner(hx1 ^ h10, x1, y1, z0, out var ex, out var ey, out var ez);
        var n001 = Corner(hx0 ^ h01, x0, y0, z1, out var fx, out var fy, out var fz);
        var n101 = Corner(hx1 ^ h01, x1, y0, z1, out var gx, out var gy, out var gz);
        var n011 = Corner(hx0 ^ h11, x0, y1, z1, out var hx, out var hy, out var hz);
        var n111 = Corner(hx1 ^ h11, x1, y1, z1, out var jx, out var jy, out var jz);

        Vector256<double> six = Vector256.Create(6.0), fifteen = Vector256.Create(15.0), ten = Vector256.Create(10.0);
        var u = x0 * x0 * x0 * (x0 * (x0 * six - fifteen) + ten);
        var v = y0 * y0 * y0 * (y0 * (y0 * six - fifteen) + ten);
        var w = z0 * z0 * z0 * (z0 * (z0 * six - fifteen) + ten);
        var x00 = Mix(n000, n100, u); var x10 = Mix(n010, n110, u); var x01 = Mix(n001, n101, u); var x11 = Mix(n011, n111, u);
        var xy0 = Mix(x00, x10, v); var xy1 = Mix(x01, x11, v);
        var scale = Vector256.Create(Normalization);
        if (gradient)
        {
            var thirty = Vector256.Create(30.0);
            var du = x0 * x1; du = thirty * du * du;
            var dv = y0 * y1; dv = thirty * dv * dv;
            var dw = z0 * z1; dw = thirty * dw * dw;
            var perMetre = scale * InverseScale;
            var sx = Mix(Mix(n100 - n000, n110 - n010, v), Mix(n101 - n001, n111 - n011, v), w);
            dx = (Mix(Mix(Mix(ax, bx, u), Mix(cx, ex, u), v), Mix(Mix(fx, gx, u), Mix(hx, jx, u), v), w) + du * sx) * perMetre;
            dy = (Mix(Mix(Mix(ay, by, u), Mix(cy, ey, u), v), Mix(Mix(fy, gy, u), Mix(hy, jy, u), v), w) + dv * Mix(x10 - x00, x11 - x01, w)) * perMetre;
            dz = (Mix(Mix(Mix(az, bz, u), Mix(cz, ez, u), v), Mix(Mix(fz, gz, u), Mix(hz, jz, u), v), w) + dw * (xy1 - xy0)) * perMetre;
        }
        else dx = dy = dz = default;
        return Mix(xy0, xy1, w) * scale;
    }
}
