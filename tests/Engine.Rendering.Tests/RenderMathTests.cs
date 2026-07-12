using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Xunit;

namespace Engine.Rendering.Tests;

public class RenderMathTests
{
    private const double Fov = Math.PI / 3.0;   // 60°
    private const double Near = 0.05;

    private static float Depth(Matrix4x4 proj, float viewZ)
    {
        // Row-vector convention: clip = v · P; NDC depth = z/w ([0,1] clip).
        Vector4 clip = Vector4.Transform(new Vector4(0f, 0f, viewZ, 1f), proj);
        return clip.Z / clip.W;
    }

    [Fact]
    public void ReversedZ_DepthAtNearPlane_IsExactlyOne()
    {
        Matrix4x4 proj = RenderMath.BuildInfiniteReversedZProjection(Fov, 16.0 / 9.0, Near);
        Assert.Equal(1f, Depth(proj, -(float)Near));
    }

    [Fact]
    public void ReversedZ_DepthDecreasesMonotonically_TowardZeroAtInfinity()
    {
        Matrix4x4 proj = RenderMath.BuildInfiniteReversedZProjection(Fov, 16.0 / 9.0, Near);

        float previous = 1f;
        for (double distance = Near * 2.0; distance <= 1e12; distance *= 10.0)
        {
            float depth = Depth(proj, -(float)distance);
            Assert.True(depth < previous, $"Depth not decreasing at {distance} m");
            Assert.True(depth > 0f, $"Depth hit zero prematurely at {distance} m");
            previous = depth;
        }
        Assert.True(previous < 1e-9f);   // ~near/1e12 — the infinite far plane at work
    }

    [Fact]
    public void ReversedZ_MatrixLayout_M33Zero_M43Near()
    {
        Matrix4x4 proj = RenderMath.BuildInfiniteReversedZProjection(Fov, 2.0, Near);
        Assert.Equal(0f, proj.M33);
        Assert.Equal(-1f, proj.M34);
        Assert.Equal((float)Near, proj.M43);
        Assert.Equal(0f, proj.M44);
    }

    [Fact]
    public void Projection_EdgeOfFov_HitsNdcOne()
    {
        Matrix4x4 proj = RenderMath.BuildInfiniteReversedZProjection(Fov, 1.0, Near);
        float d = 10f;
        float halfHeight = d * (float)Math.Tan(Fov / 2.0);
        Vector4 clip = Vector4.Transform(new Vector4(0f, halfHeight, -d, 1f), proj);
        Assert.Equal(1f, clip.Y / clip.W, 5);
    }

    [Fact]
    public void ViewMatrix_IsRotationOnly_NoTranslation()
    {
        Matrix4x4 view = RenderMath.BuildViewMatrix(QuatD.FromYawPitchRoll(0.7, -0.3, 0.0));
        Assert.Equal(0f, view.M41);
        Assert.Equal(0f, view.M42);
        Assert.Equal(0f, view.M43);
        Assert.Equal(1f, view.M44);
    }

    [Fact]
    public void ViewMatrix_Yaw90_MapsWorldMinusXToViewForward()
    {
        // Camera yawed +90°: its forward (−Z local) points at world −X, so
        // world −X must land on view-space −Z.
        Matrix4x4 view = RenderMath.BuildViewMatrix(QuatD.FromAxisAngle(Vec3d.UnitY, Math.PI / 2.0));
        Vector3 v = Vector3.Transform(new Vector3(-1f, 0f, 0f), view);
        Assert.True(Math.Abs(v.X) < 1e-6f && Math.Abs(v.Y) < 1e-6f && Math.Abs(v.Z + 1f) < 1e-6f,
            $"Got {v}");
    }

    /// <summary>THE architecture test, automated proxy (integer grid — must
    /// be bit-exact): a 1 m cube vertex near a camera at 1e8 and 1e11 m.</summary>
    [Theory]
    [InlineData(1e8)]
    [InlineData(1e11)]
    public void ModelMatrix_IntegerGrid_BitExact(double magnitude)
    {
        var cameraPos = new Vec3d(magnitude, 0.0, 0.0);
        var transform = new WorldTransform(new Vec3d(magnitude + 3.0, 4.0, 0.0), QuatD.Identity, 1.0);
        Matrix4x4 model = RenderMath.BuildModelMatrix(transform, cameraPos);

        Vector3 vertex = Vector3.Transform(new Vector3(0.5f, 0.5f, 0.5f), model);
        Assert.Equal(new Vector3(3.5f, 4.5f, 0.5f), vertex);
    }

    /// <summary>THE architecture test, automated proxy (orbit sweep): camera
    /// circling the far acceptance cube at 5 m. Every render-space vertex
    /// must match the double-precision truth to ~1 float ULP — visible
    /// jitter would require errors thousands of times larger.</summary>
    [Fact]
    public void ModelMatrix_OrbitSweepAt1e11_MatchesDoubleTruthWithinTwoUlps()
    {
        var cubePos = new Vec3d(1e11, 0.0, 0.0);
        var transform = new WorldTransform(cubePos, QuatD.Identity, 1.0);
        var corner = new Vector3(0.5f, 0.5f, 0.5f);

        for (int i = 0; i < 256; i++)
        {
            double angle = 2.0 * Math.PI * i / 256.0;
            Vec3d cameraPos = cubePos + new Vec3d(5.0 * Math.Cos(angle), 1.3, 5.0 * Math.Sin(angle));

            Matrix4x4 model = RenderMath.BuildModelMatrix(transform, cameraPos);
            Vector3 actual = Vector3.Transform(corner, model);

            // Truth computed entirely in doubles, narrowed at the end.
            Vec3d truth = new Vec3d(cubePos.X + 0.5, cubePos.Y + 0.5, cubePos.Z + 0.5) - cameraPos;
            Assert.True(
                Math.Abs(actual.X - truth.X) < 2e-6 &&
                Math.Abs(actual.Y - truth.Y) < 2e-6 &&
                Math.Abs(actual.Z - truth.Z) < 2e-6,
                $"angle {angle:0.000}: render ({actual.X:R}, {actual.Y:R}, {actual.Z:R}) vs truth {truth}");
        }
    }

    [Fact]
    public void ModelMatrix_AppliesScaleThenRotationThenTranslation()
    {
        var transform = new WorldTransform(
            new Vec3d(10.0, 0.0, 0.0),
            QuatD.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2.0),
            2.0);
        Matrix4x4 model = RenderMath.BuildModelMatrix(transform, Vec3d.Zero);

        // (1,0,0) → scale (2,0,0) → rotZ90 (0,2,0) → translate (10,2,0)
        Vector3 v = Vector3.Transform(new Vector3(1f, 0f, 0f), model);
        Assert.True((v - new Vector3(10f, 2f, 0f)).Length() < 1e-5f, $"Got {v}");
    }

    [Fact]
    public void ProjectToNdc_CenterEdgesAndBehind()
    {
        Matrix4x4 view = Matrix4x4.Identity;
        Matrix4x4 proj = RenderMath.BuildInfiniteReversedZProjection(Fov, 1.0, Near);

        // Straight ahead → NDC origin.
        Assert.True(RenderMath.TryProjectToNdc(new Vector3(0f, 0f, -10f), view, proj, out Vector2 center));
        Assert.Equal(0f, center.X, 6);
        Assert.Equal(0f, center.Y, 6);

        // Top of the FOV → NDC y = +1.
        float halfHeight = 10f * (float)Math.Tan(Fov / 2.0);
        Assert.True(RenderMath.TryProjectToNdc(new Vector3(0f, halfHeight, -10f), view, proj, out Vector2 top));
        Assert.Equal(1f, top.Y, 5);

        // Behind the camera → rejected.
        Assert.False(RenderMath.TryProjectToNdc(new Vector3(0f, 0f, 10f), view, proj, out _));
        // On the camera plane → rejected (w = 0).
        Assert.False(RenderMath.TryProjectToNdc(new Vector3(5f, 0f, 0f), view, proj, out _));
    }

    [Theory]
    [InlineData(0.0, 1.0, 0.05)]
    [InlineData(Math.PI, 1.0, 0.05)]
    [InlineData(1.0, 0.0, 0.05)]
    [InlineData(1.0, 1.0, 0.0)]
    [InlineData(double.NaN, 1.0, 0.05)]
    public void Projection_RejectsBadArguments(double fov, double aspect, double near)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RenderMath.BuildInfiniteReversedZProjection(fov, aspect, near));
    }
}
