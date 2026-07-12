using System;
using System.Globalization;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

public class Vec3dTests
{
    [Fact]
    public void Arithmetic_Componentwise()
    {
        var a = new Vec3d(1.0, 2.0, 3.0);
        var b = new Vec3d(4.0, -5.0, 6.0);

        Assert.Equal(new Vec3d(5.0, -3.0, 9.0), a + b);
        Assert.Equal(new Vec3d(-3.0, 7.0, -3.0), a - b);
        Assert.Equal(new Vec3d(-1.0, -2.0, -3.0), -a);
        Assert.Equal(new Vec3d(2.0, 4.0, 6.0), a * 2.0);
        Assert.Equal(new Vec3d(2.0, 4.0, 6.0), 2.0 * a);
        Assert.Equal(new Vec3d(0.5, 1.0, 1.5), a / 2.0);
    }

    [Fact]
    public void LengthAndDistance()
    {
        var v = new Vec3d(3.0, 4.0, 0.0);
        Assert.Equal(5.0, v.Length);
        Assert.Equal(25.0, v.LengthSquared);
        Assert.Equal(5.0, Vec3d.Distance(new Vec3d(1.0, 1.0, 1.0), new Vec3d(4.0, 5.0, 1.0)));
        Assert.Equal(25.0, Vec3d.DistanceSquared(new Vec3d(1.0, 1.0, 1.0), new Vec3d(4.0, 5.0, 1.0)));
    }

    [Fact]
    public void DotAndCross_RightHanded()
    {
        Assert.Equal(0.0, Vec3d.Dot(Vec3d.UnitX, Vec3d.UnitY));
        Assert.Equal(32.0, Vec3d.Dot(new Vec3d(1.0, 2.0, 3.0), new Vec3d(4.0, 5.0, 6.0)));

        // Right-handed frame: X × Y = Z, Y × Z = X, Z × X = Y.
        Assert.Equal(Vec3d.UnitZ, Vec3d.Cross(Vec3d.UnitX, Vec3d.UnitY));
        Assert.Equal(Vec3d.UnitX, Vec3d.Cross(Vec3d.UnitY, Vec3d.UnitZ));
        Assert.Equal(Vec3d.UnitY, Vec3d.Cross(Vec3d.UnitZ, Vec3d.UnitX));
    }

    [Fact]
    public void Normalized_UnitLength()
    {
        var n = new Vec3d(3.0, 4.0, 0.0).Normalized();
        Assert.Equal(new Vec3d(0.6, 0.8, 0.0), n);
    }

    [Fact]
    public void Normalized_ZeroVector_IsNaN_NotSilentlyFixed()
    {
        var n = Vec3d.Zero.Normalized();
        Assert.True(double.IsNaN(n.X) && double.IsNaN(n.Y) && double.IsNaN(n.Z));
    }

    [Fact]
    public void Lerp_EndpointsAndMidpoint_Unclamped()
    {
        var a = new Vec3d(0.0, 10.0, -4.0);
        var b = new Vec3d(2.0, 20.0, 4.0);
        Assert.Equal(a, Vec3d.Lerp(a, b, 0.0));
        Assert.Equal(b, Vec3d.Lerp(a, b, 1.0));
        Assert.Equal(new Vec3d(1.0, 15.0, 0.0), Vec3d.Lerp(a, b, 0.5));
        Assert.Equal(new Vec3d(4.0, 30.0, 12.0), Vec3d.Lerp(a, b, 2.0));
    }

    [Fact]
    public void Equality_IsExact_AndNaNEqualsNaN()
    {
        Assert.Equal(new Vec3d(1e9 + 0.25, -0.0, 3.0), new Vec3d(1e9 + 0.25, 0.0, 3.0)); // ±0 equal
        Assert.Equal(new Vec3d(double.NaN, 1.0, 2.0), new Vec3d(double.NaN, 1.0, 2.0));  // determinism-friendly
        Assert.NotEqual(new Vec3d(1.0, 2.0, 3.0), new Vec3d(1.0, 2.0, 3.0000000000000004));
    }

    [Fact]
    public void ToString_RoundTripsThroughParse()
    {
        var v = new Vec3d(1e9 + 1.0 / 3.0, -2.0 / 7.0, 4.9e-324); // awkward values incl. min subnormal
        string s = v.ToString();
        string[] parts = s.Trim('(', ')').Split(", ");
        Assert.Equal(v.X, double.Parse(parts[0], CultureInfo.InvariantCulture));
        Assert.Equal(v.Y, double.Parse(parts[1], CultureInfo.InvariantCulture));
        Assert.Equal(v.Z, double.Parse(parts[2], CultureInfo.InvariantCulture));
    }
}
