using System;
using System.Numerics;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>
/// Instanced particle draw for debris (Phase 13b B5). <see cref="ParticlePacker"/>
/// is pure and fully headless-testable — it mirrors <see cref="LineSegmentPacker"/>
/// exactly except it has nothing to convert: <c>DrawParticles</c> takes
/// ALREADY camera-relative <see cref="Vector3"/> positions (Invariant 2 — the
/// caller, the demo in Task 14, is the one that routes world-space debris
/// positions through the one <c>CameraRelative</c> chokepoint; this layer
/// never touches a world-space double). <c>ForwardRenderer.DrawParticles</c>
/// itself needs a live GL context (a new VAO/VBO/shader program, exactly like
/// <c>DrawPolyline</c>) that does not exist in this suite — no test project
/// in this repo constructs <see cref="ForwardRenderer"/>, and none of the
/// other 122 pre-existing Engine.Rendering.Tests do either (see
/// LodCraterInvalidationTests' header for the same GL/headless split) — so
/// the GL-bound half (buffer upload, the instanced draw call, the shader)
/// closes at demo/UAT; the buffer-layout pack step below is the headless
/// evidence for it.
/// </summary>
public class DebrisRenderingTests
{
    private static Vector3[] SamplePositions(int count)
    {
        var positions = new Vector3[count];
        for (int i = 0; i < count; i++)
            positions[i] = new Vector3(i * 10f, -i * 2.5f, 100f + i);
        return positions;
    }

    [Fact]
    public void Pack_CopiesEachPosition_InOrder_AsThreeFloats()
    {
        Vector3[] positions = SamplePositions(4);
        float[] scratch = new float[64];

        int count = ParticlePacker.Pack(positions, ref scratch);

        Assert.Equal(4, count);
        for (int i = 0; i < 4; i++)
        {
            int o = i * ParticlePacker.FloatsPerParticle;
            Assert.Equal(positions[i].X, scratch[o + 0]);
            Assert.Equal(positions[i].Y, scratch[o + 1]);
            Assert.Equal(positions[i].Z, scratch[o + 2]);
        }
    }

    [Fact]
    public void FloatsPerParticle_IsThree_OnePositionOnly()
    {
        // Pins the buffer layout: size/color are per-DRAW uniforms (the
        // brief's signature), not per-instance — only the center position
        // is instanced data.
        Assert.Equal(3, ParticlePacker.FloatsPerParticle);
    }

    [Fact]
    public void Pack_EmptySpan_ReturnsZero_AndDoesNotThrow()
    {
        float[] scratch = new float[8];
        int count = ParticlePacker.Pack(ReadOnlySpan<Vector3>.Empty, ref scratch);
        Assert.Equal(0, count);
    }

    [Fact]
    public void Pack_GrowsTheScratchBuffer_AndReusesItWhenLargeEnough()
    {
        float[] scratch = [];
        ParticlePacker.Pack(SamplePositions(5), ref scratch);
        Assert.True(scratch.Length >= 5 * ParticlePacker.FloatsPerParticle);

        float[] before = scratch;
        ParticlePacker.Pack(SamplePositions(2), ref scratch);
        Assert.Same(before, scratch);   // large enough already: not reallocated
    }

    [Fact]
    public void Pack_NeverReallocatesSmaller_EvenIfTheNewSpanIsShorter()
    {
        float[] scratch = new float[3 * ParticlePacker.FloatsPerParticle];
        float[] before = scratch;
        int count = ParticlePacker.Pack(SamplePositions(1), ref scratch);
        Assert.Equal(1, count);
        Assert.Same(before, scratch);
    }

    [Fact]
    public void Pack_HandlesALargeDebrisFieldCount_WithoutLoss()
    {
        // Ledgered: planner-emitted debris fields can be large; this is a
        // plain capacity/order check, not a physical-size claim (physical
        // sizing is explicitly out of scope — sizePixels is screen-space).
        Vector3[] positions = SamplePositions(2048);
        float[] scratch = [];
        int count = ParticlePacker.Pack(positions, ref scratch);

        Assert.Equal(2048, count);
        int lastOffset = 2047 * ParticlePacker.FloatsPerParticle;
        Assert.Equal(positions[2047].X, scratch[lastOffset + 0]);
        Assert.Equal(positions[2047].Z, scratch[lastOffset + 2]);
    }
}
