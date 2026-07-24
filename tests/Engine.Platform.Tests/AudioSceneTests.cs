using System;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>
/// Phase 6 round 6 acceptance (a) and (d): the device-free half of 3D audio
/// placement. OpenAL is float-only, so these conversions are the audio
/// subsystem's version of Invariant 2 (PRECISION.md §37) — and they are
/// testable without opening a device, which is the whole reason
/// <see cref="AudioScene"/> exists as a separate public surface.
/// </summary>
public sealed class AudioSceneTests
{
    /// <summary>
    /// The architecture test, audio edition: a source 5 m from the listener
    /// with both 1e9 m from the origin lands at exactly 5 m — bit for bit.
    /// </summary>
    [Fact]
    public void SourceFiveMetresAway_AtOneBillion_IsBitwiseExact()
    {
        var listener = new Vec3d(1e9, -1e9, 1e9);
        var source = listener + new Vec3d(5.0, 0.0, 0.0);

        Vector3 relative = AudioScene.ListenerRelativePosition(source, listener);

        Assert.Equal(BitConverter.SingleToInt32Bits(5f), BitConverter.SingleToInt32Bits(relative.X));
        Assert.Equal(0f, relative.Y);
        Assert.Equal(0f, relative.Z);
    }

    /// <summary>
    /// The same at 1e11 m, where a double ULP (1.5e-5 m) is already coarser
    /// than a float ULP at 5 m: the offset is no longer bit-exact, but it is
    /// good to ~15 µm, which is four orders of magnitude below anything a
    /// listener could localize. The contrast assertion is the point — the
    /// naive float conversion loses the source entirely.
    /// </summary>
    [Fact]
    public void SourceFiveMetresAway_AtOneHundredBillion_IsAccurateToMicrometres()
    {
        var listener = new Vec3d(1e11, 0.0, 0.0);
        var source = listener + new Vec3d(5.3, -2.7, 0.9);

        Vector3 relative = AudioScene.ListenerRelativePosition(source, listener);

        Assert.InRange(Math.Abs(relative.X - 5.3f), 0f, 1.6e-5f);
        Assert.InRange(Math.Abs(relative.Y - -2.7f), 0f, 1.6e-5f);
        Assert.InRange(Math.Abs(relative.Z - 0.9f), 0f, 1.6e-5f);

        // What the engine refuses to do: narrow first, subtract second. At
        // 1e11 the float ULP is ~8 km, so the source collapses onto the ear.
        float naive = (float)(1e11 + 5.3) - (float)1e11;
        Assert.Equal(0f, naive);
    }

    /// <summary>
    /// Acceptance (d): relative velocity is differenced in double before
    /// narrowing. Two vessels sharing a 3e4 m/s heliocentric velocity and
    /// separating at 5 m/s must read 5 m/s, not float noise.
    /// </summary>
    [Fact]
    public void RelativeVelocity_DifferencesInDouble_BeforeNarrowing()
    {
        var listenerVelocity = new Vec3d(29_784.7, -1_234.5, 0.0);
        var sourceVelocity = listenerVelocity + new Vec3d(5.0, 0.0, -0.25);

        Vector3 relative = AudioScene.RelativeVelocity(sourceVelocity, listenerVelocity);

        Assert.Equal(BitConverter.SingleToInt32Bits(5f), BitConverter.SingleToInt32Bits(relative.X));
        Assert.Equal(0f, relative.Y);
        Assert.Equal(BitConverter.SingleToInt32Bits(-0.25f), BitConverter.SingleToInt32Bits(relative.Z));
    }

    /// <summary>
    /// The previous version of this test used a 5 m/s delta, which survives
    /// narrow-then-subtract intact — it could not fail (review wf_185bdc54).
    /// This one uses a delta BELOW the float ULP at 29784.7 m/s (1.95e-3), so
    /// only a double subtraction can produce it.
    /// </summary>
    [Fact]
    public void RelativeVelocity_ResolvesDeltasBelowTheFloatUlp()
    {
        var listenerVelocity = new Vec3d(29_784.7, 0.0, 0.0);
        var sourceVelocity = new Vec3d(29_784.7 + 1e-3, 0.0, 0.0);

        Vector3 relative = AudioScene.RelativeVelocity(sourceVelocity, listenerVelocity);

        Assert.Equal(BitConverter.SingleToInt32Bits(1e-3f), BitConverter.SingleToInt32Bits(relative.X));

        // Narrow first, subtract second: the delta is smaller than one float
        // ULP at this speed, so it vanishes or snaps to the ULP.
        float naive = (float)sourceVelocity.X - (float)listenerVelocity.X;
        Assert.NotEqual(BitConverter.SingleToInt32Bits(1e-3f), BitConverter.SingleToInt32Bits(naive));
    }

    /// <summary>A NaN up vector must not reach the device as a NaN basis: the
    /// same deterministic perpendicular the parallel case uses stands in.</summary>
    [Fact]
    public void ListenerOrientation_NonFiniteUp_SubstitutesRatherThanEmittingNaN()
    {
        Span<float> atUp = stackalloc float[6];

        AudioScene.ListenerOrientation(-Vec3d.UnitZ, new Vec3d(double.NaN, 1.0, 0.0), atUp);

        for (int i = 0; i < 6; i++) Assert.True(float.IsFinite(atUp[i]), $"component {i} is not finite");
        float dot = atUp[0] * atUp[3] + atUp[1] * atUp[4] + atUp[2] * atUp[5];
        Assert.InRange(Math.Abs(dot), 0f, 1e-6f);
    }

    /// <summary>
    /// A tiny but perfectly valid up vector is not a degenerate one. The
    /// original absolute 1e-12 floor discarded anything shorter than a
    /// picometre and substituted an unrelated axis (review wf_185bdc54).
    /// </summary>
    [Fact]
    public void ListenerOrientation_TinyButValidUp_IsUsedNotDiscarded()
    {
        Span<float> tiny = stackalloc float[6];
        Span<float> unit = stackalloc float[6];

        AudioScene.ListenerOrientation(-Vec3d.UnitZ, new Vec3d(0.0, 1e-13, 0.0), tiny);
        AudioScene.ListenerOrientation(-Vec3d.UnitZ, Vec3d.UnitY, unit);

        for (int i = 0; i < 6; i++) Assert.Equal(unit[i], tiny[i]);
    }

    [Fact]
    public void ListenerOrientation_NormalizesAndOrthogonalizes()
    {
        Span<float> atUp = stackalloc float[6];

        // Forward is unnormalized; up leans into forward and must be
        // Gram-Schmidt'd back out of it.
        AudioScene.ListenerOrientation(new Vec3d(0.0, 0.0, -7.0), new Vec3d(0.0, 3.0, -3.0), atUp);

        Assert.Equal(0f, atUp[0]);
        Assert.Equal(0f, atUp[1]);
        Assert.Equal(-1f, atUp[2]);
        Assert.Equal(0f, atUp[3]);
        Assert.Equal(1f, atUp[4]);
        Assert.InRange(Math.Abs(atUp[5]), 0f, 1e-6f);

        float dot = atUp[0] * atUp[3] + atUp[1] * atUp[4] + atUp[2] * atUp[5];
        Assert.InRange(Math.Abs(dot), 0f, 1e-6f);
    }

    /// <summary>
    /// A camera looking straight along its own up axis has no orthogonal
    /// component to recover. The substitute must be perpendicular, unit, and
    /// the SAME every time — a random flip would swing the stereo image as
    /// the camera passes through the pose.
    /// </summary>
    [Fact]
    public void ListenerOrientation_ParallelUp_SubstitutesADeterministicPerpendicular()
    {
        Span<float> first = stackalloc float[6];
        Span<float> second = stackalloc float[6];

        AudioScene.ListenerOrientation(Vec3d.UnitY, Vec3d.UnitY, first);
        AudioScene.ListenerOrientation(Vec3d.UnitY, new Vec3d(0.0, 42.0, 0.0), second);

        float dot = first[0] * first[3] + first[1] * first[4] + first[2] * first[5];
        Assert.InRange(Math.Abs(dot), 0f, 1e-6f);

        float length = MathF.Sqrt(first[3] * first[3] + first[4] * first[4] + first[5] * first[5]);
        Assert.InRange(length, 1f - 1e-6f, 1f + 1e-6f);

        for (int i = 0; i < 6; i++) Assert.Equal(first[i], second[i]);
    }

    [Fact]
    public void ListenerOrientation_ZeroOrNonFiniteForward_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            Span<float> atUp = stackalloc float[6];
            AudioScene.ListenerOrientation(Vec3d.Zero, Vec3d.UnitY, atUp);
        });

        Assert.Throws<ArgumentException>(() =>
        {
            Span<float> atUp = stackalloc float[6];
            AudioScene.ListenerOrientation(new Vec3d(double.NaN, 0.0, 0.0), Vec3d.UnitY, atUp);
        });
    }

    [Fact]
    public void ListenerOrientation_ShortSpan_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            Span<float> tooShort = stackalloc float[5];
            AudioScene.ListenerOrientation(-Vec3d.UnitZ, Vec3d.UnitY, tooShort);
        });
    }
}
