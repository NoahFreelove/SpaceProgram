using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

/// <summary>
/// Pins for the anti-aliased line instance packer (Phase 6 round 3): segment
/// counts, loop closure, Invariant-2 routing, and zero-length skipping. The
/// screen-space quad expansion itself lives in the vertex shader and is
/// covered by the capture-based UAT evidence, not unit tests.
/// </summary>
public class LineSegmentPackerTests
{
    private static Vec3d[] SquareCorners(double magnitude) =>
    [
        new(magnitude, 0.0, 0.0),
        new(magnitude + 10.0, 0.0, 0.0),
        new(magnitude + 10.0, 10.0, 0.0),
        new(magnitude, 10.0, 0.0),
    ];

    [Fact]
    public void OpenPolyline_PacksPointCountMinusOneSegments()
    {
        float[] scratch = new float[6];
        int segments = LineSegmentPacker.Pack(
            SquareCorners(0.0), Vec3d.Zero, closeLoop: false, ref scratch);
        Assert.Equal(3, segments);
    }

    [Fact]
    public void ClosedLoop_AppendsTheWrapSegment_LastToFirst()
    {
        Vec3d[] points = SquareCorners(0.0);
        float[] scratch = [];
        int segments = LineSegmentPacker.Pack(
            points, Vec3d.Zero, closeLoop: true, ref scratch);

        Assert.Equal(4, segments);
        int o = 3 * LineSegmentPacker.FloatsPerSegment;
        Assert.Equal(CameraRelative.ToRenderPosition(points[^1], Vec3d.Zero),
            new Vector3(scratch[o + 0], scratch[o + 1], scratch[o + 2]));
        Assert.Equal(CameraRelative.ToRenderPosition(points[0], Vec3d.Zero),
            new Vector3(scratch[o + 3], scratch[o + 4], scratch[o + 5]));
    }

    [Fact]
    public void EndpointsRouteThroughTheCameraRelativeChokepoint_At1e9()
    {
        // Same construction as THE architecture test: points at magnitude
        // 1e9 with the camera alongside them must pack to the exact floats
        // the Invariant-2 chokepoint yields, not to a float cast of the
        // world position.
        Vec3d camera = new(1.0e9, -3.0, 2.0);
        Vec3d[] points = SquareCorners(1.0e9);
        float[] scratch = [];
        int segments = LineSegmentPacker.Pack(points, camera, closeLoop: false, ref scratch);

        Assert.Equal(3, segments);
        for (int s = 0; s < segments; s++)
        {
            int o = s * LineSegmentPacker.FloatsPerSegment;
            Assert.Equal(CameraRelative.ToRenderPosition(points[s], camera),
                new Vector3(scratch[o + 0], scratch[o + 1], scratch[o + 2]));
            Assert.Equal(CameraRelative.ToRenderPosition(points[s + 1], camera),
                new Vector3(scratch[o + 3], scratch[o + 4], scratch[o + 5]));
        }
    }

    [Fact]
    public void ZeroLengthSegments_AreSkipped_IncludingTheLoopWrap()
    {
        // Middle duplicate (a spliced sample coinciding with a base sample)
        // and a first == last duplicate under closeLoop: neither may emit a
        // quad the vertex shader cannot orient.
        Vec3d[] points =
        [
            new(0.0, 0.0, 0.0),
            new(10.0, 0.0, 0.0),
            new(10.0, 0.0, 0.0),
            new(10.0, 10.0, 0.0),
            new(0.0, 0.0, 0.0),
        ];
        float[] scratch = [];
        int segments = LineSegmentPacker.Pack(points, Vec3d.Zero, closeLoop: true, ref scratch);

        // 5 points closed = 5 candidate segments, minus the duplicate pair
        // and the zero-length wrap.
        Assert.Equal(3, segments);
    }

    [Fact]
    public void FewerThanTwoPoints_PackNothing()
    {
        float[] scratch = [];
        Assert.Equal(0, LineSegmentPacker.Pack([], Vec3d.Zero, false, ref scratch));
        Assert.Equal(0, LineSegmentPacker.Pack([new Vec3d(1.0, 2.0, 3.0)], Vec3d.Zero, true, ref scratch));
    }

    [Fact]
    public void ScratchBuffer_GrowsToFit_AndIsReusedWhenLargeEnough()
    {
        float[] scratch = [];
        LineSegmentPacker.Pack(SquareCorners(0.0), Vec3d.Zero, closeLoop: true, ref scratch);
        Assert.True(scratch.Length >= 4 * LineSegmentPacker.FloatsPerSegment);

        float[] before = scratch;
        LineSegmentPacker.Pack(SquareCorners(0.0), Vec3d.Zero, closeLoop: false, ref scratch);
        Assert.Same(before, scratch);
    }
}
