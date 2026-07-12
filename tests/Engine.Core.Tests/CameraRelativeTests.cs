using System;
using System.Numerics;
using Engine.Core;
using Xunit;

namespace Engine.Core.Tests;

public class CameraRelativeTests
{
    /// <summary>
    /// PHASE 0 ACCEPTANCE: camera and point both at magnitude 1e9 m, 5 m
    /// apart. On the integer grid every value is exactly representable, so the
    /// conversion must be BIT-exact, not merely close.
    /// </summary>
    [Fact]
    public void Acceptance_At1e9_IntegerGrid_BitExact()
    {
        var camera = new Vec3d(1e9, 0.0, 0.0);
        var point = new Vec3d(1e9 + 3.0, 4.0, 0.0);   // 5 m from camera

        Vector3 render = CameraRelative.ToRenderPosition(point, camera);

        Assert.Equal(new Vector3(3f, 4f, 0f), render);
    }

    /// <summary>
    /// PHASE 0 ACCEPTANCE, general case: non-representable camera coordinates
    /// at magnitude 1e9, irrational 5 m-scale offsets. The recovered offset
    /// must be within 1 FP32 ULP of the true offset per component
    /// (PRECISION.md §1 for the error budget).
    /// </summary>
    [Fact]
    public void Acceptance_At1e9_NonAxisAligned_WithinOneUlp()
    {
        Vec3d camera = new Vec3d(1.0, 1.0, 1.0).Normalized() * 1e9;   // |camera| = 1e9, ugly bits
        var offset = new Vec3d(Math.Sqrt(2.0), -Math.Sqrt(3.0), 1.234567890123456); // ~2.5 m
        Vec3d point = camera + offset;

        Vector3 render = CameraRelative.ToRenderPosition(point, camera);

        AssertMore.WithinUlps((float)offset.X, render.X, 1);
        AssertMore.WithinUlps((float)offset.Y, render.Y, 1);
        AssertMore.WithinUlps((float)offset.Z, render.Z, 1);
    }

    /// <summary>Same integer-grid exactness two decades further out, where
    /// Phase 1's jitter acceptance test will live (1e11 m).</summary>
    [Fact]
    public void At1e11_IntegerGrid_StillBitExact()
    {
        var camera = new Vec3d(1e11, 0.0, 0.0);
        var point = new Vec3d(1e11 + 3.0, 4.0, 0.0);

        Assert.Equal(new Vector3(3f, 4f, 0f), CameraRelative.ToRenderPosition(point, camera));
    }

    /// <summary>
    /// Documents WHY the chokepoint exists: narrowing absolute positions to
    /// float BEFORE subtracting destroys the offset entirely (float spacing at
    /// 1e9 m is 64 m). This is the bug class Invariant 2 forbids.
    /// </summary>
    [Fact]
    public void NarrowingBeforeSubtracting_DestroysTheOffset()
    {
        var camera = new Vec3d(1e9, 0.0, 0.0);
        var point = new Vec3d(1e9 + 3.0, 4.0, 0.0);

        var cameraF = new Vector3((float)camera.X, (float)camera.Y, (float)camera.Z);
        var pointF = new Vector3((float)point.X, (float)point.Y, (float)point.Z);
        Vector3 naive = pointF - cameraF;

        Assert.True(Math.Abs(naive.X - 3f) >= 1f,
            $"Expected the naive float path to lose the 3 m offset, got {naive.X}");
    }

    [Fact]
    public void ToRenderDirection_NarrowsSmallVectors()
    {
        var d = new Vec3d(0.5, -0.25, 0.125); // exactly representable in both widths
        Assert.Equal(new Vector3(0.5f, -0.25f, 0.125f), CameraRelative.ToRenderDirection(d));
    }

    [Fact]
    public void ToRenderRotation_PreservesComponents_AndRotationAction()
    {
        var q = QuatD.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2.0);
        Quaternion qf = CameraRelative.ToRenderRotation(q);

        Assert.Equal((float)q.X, qf.X);
        Assert.Equal((float)q.Y, qf.Y);
        Assert.Equal((float)q.Z, qf.Z);
        Assert.Equal((float)q.W, qf.W);

        // The float quaternion performs the same single rotation: X → Y.
        Vector3 rotated = Vector3.Transform(new Vector3(1f, 0f, 0f), qf);
        Assert.True(MathF.Abs(rotated.X) < 1e-6f && MathF.Abs(rotated.Y - 1f) < 1e-6f);
    }
}
