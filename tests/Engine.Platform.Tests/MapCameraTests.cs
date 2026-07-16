using System;
using Engine.Core;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>Phase 9 UAT round 2: MapCamera's UpVector-aligned orbit frame.
/// The default (world +Y) must reproduce the ratified Phase 3 orientation
/// BIT-EXACTLY — composing with the identity alignment costs nothing —
/// and a tilted up must actually tilt the camera frame.</summary>
public class MapCameraTests
{
    [Fact]
    public void DefaultUpVector_ReproducesPhase3Orientation_BitExact()
    {
        var camera = new MapCamera(initialDistance: 100.0)
        {
            YawRadians = 0.73,
            PitchRadians = -0.41,
            FocusPoint = new Vec3d(1e8, 2e7, -3e9),
        };
        QuatD legacy = QuatD.FromYawPitchRoll(0.73, -0.41, 0.0);
        Assert.Equal(legacy, camera.Orientation);
        Assert.Equal(
            camera.FocusPoint + legacy.Rotate(Vec3d.UnitZ) * 100.0,
            camera.Position);
    }

    [Fact]
    public void TiltedUpVector_AlignsTheCameraFrame()
    {
        var camera = new MapCamera(initialDistance: 10.0)
        {
            UpVector = Vec3d.UnitX,    // radial "up" pointing along world +X
            YawRadians = 0.0,
            PitchRadians = 0.0,
        };
        // Camera-frame up (local +Y) must now point along the up vector.
        Vec3d cameraUp = camera.Orientation.Rotate(Vec3d.UnitY);
        Assert.True((cameraUp - Vec3d.UnitX).Length < 1e-12, $"up = {cameraUp}");
        // And the view axis stays perpendicular to it.
        Vec3d viewBack = camera.Orientation.Rotate(Vec3d.UnitZ);
        Assert.True(Math.Abs(Vec3d.Dot(cameraUp, viewBack)) < 1e-12);
    }

    [Fact]
    public void UpVectorBlend_IsContinuous_NearTheDefault()
    {
        // A slightly tilted up must produce a slightly tilted frame — no
        // branch flip near identity (the antiparallel fallback is far away).
        var camera = new MapCamera(initialDistance: 10.0)
        {
            YawRadians = 1.1,
            PitchRadians = -0.6,
        };
        QuatD before = camera.Orientation;
        camera.UpVector = new Vec3d(1e-9, 1.0, 0.0).Normalized();
        QuatD after = camera.Orientation;
        Assert.True(Math.Abs(QuatD.Dot(before, after)) > 1.0 - 1e-9);
    }
}
