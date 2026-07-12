using System;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

/// <summary>Tolerance/ULP assertion helpers. Tolerances live in tests, never
/// in Engine.Core itself.</summary>
internal static class AssertMore
{
    /// <summary>Componentwise absolute-tolerance vector comparison.</summary>
    public static void Equal(in Vec3d expected, in Vec3d actual, double tolerance)
    {
        Assert.True(
            Math.Abs(expected.X - actual.X) <= tolerance &&
            Math.Abs(expected.Y - actual.Y) <= tolerance &&
            Math.Abs(expected.Z - actual.Z) <= tolerance,
            $"Expected {expected} but got {actual} (tolerance {tolerance})");
    }

    /// <summary>Componentwise absolute-tolerance quaternion comparison
    /// (representation compare — q and −q are NOT treated as equal).</summary>
    public static void Equal(in QuatD expected, in QuatD actual, double tolerance)
    {
        Assert.True(
            Math.Abs(expected.X - actual.X) <= tolerance &&
            Math.Abs(expected.Y - actual.Y) <= tolerance &&
            Math.Abs(expected.Z - actual.Z) <= tolerance &&
            Math.Abs(expected.W - actual.W) <= tolerance,
            $"Expected {expected} but got {actual} (tolerance {tolerance})");
    }

    /// <summary>Asserts two floats are within <paramref name="maxUlps"/> FP32
    /// ULPs of each other, using the lexicographic bit-pattern ordering.</summary>
    public static void WithinUlps(float expected, float actual, int maxUlps)
    {
        long distance = UlpDistance(expected, actual);
        Assert.True(distance <= maxUlps,
            $"Expected {expected:R} but got {actual:R} — {distance} ULPs apart (max {maxUlps})");
    }

    private static long UlpDistance(float a, float b)
    {
        long ia = OrderedBits(a);
        long ib = OrderedBits(b);
        return Math.Abs(ia - ib);
    }

    private static long OrderedBits(float f)
    {
        int bits = BitConverter.SingleToInt32Bits(f);
        // Map the sign-magnitude float encoding onto a monotone integer line.
        return bits >= 0 ? bits : int.MinValue - (long)bits;
    }
}
