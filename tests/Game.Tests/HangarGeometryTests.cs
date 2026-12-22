using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Client.Screens.Hangar;
using Game.Craft;
using Xunit;

namespace Game.Tests;

public class HangarGeometryTests
{
    private static PartDefinition Part(string id) => CraftDesignTests.Catalog[id];

    [Fact]
    public void RaysMeetConesWhereTheirSkinIs()
    {
        // A cone 2 m tall narrowing from 1 m to half a metre.
        Assert.True(PartPicking.Frustum(new(new(5, 1, 0), -Vec3d.UnitX), 2, 1, .5, out double t)); Assert.Equal(5 - .75, t, 9);
        Assert.True(PartPicking.Frustum(new(new(0, 9, 0), -Vec3d.UnitY), 2, 1, .5, out t)); Assert.Equal(7, t, 9);
        Assert.True(PartPicking.Frustum(new(new(.9, -3, 0), Vec3d.UnitY), 2, 1, .5, out t)); Assert.Equal(3, t, 9);
        Assert.False(PartPicking.Frustum(new(new(5, 2.01, 0), -Vec3d.UnitX), 2, 1, .5, out _));
        Assert.False(PartPicking.Frustum(new(new(5, 1, 0), Vec3d.UnitX), 2, 1, .5, out _));
        Assert.True(PartPicking.Frustum(new(new(5, 1, .4), -Vec3d.UnitX), 2, .7, .7, out t)); Assert.Equal(5 - Math.Sqrt(.49 - .16), t, 9);
        // Nothing is hit in the mirror image above the tip.
        Assert.False(PartPicking.Frustum(new(new(5, 3.5, 0), -Vec3d.UnitX), 2, 1, .01, out _));
    }

    [Fact]
    public void TheNearestPartWinsAndSmallThingsAreEasierToHit()
    {
        PlacedPart[] parts = [new("a", "a", Part("tank-S"), Vec3d.Zero, QuatD.Identity), new("b", "b", Part("tank-S"), new(0, 0, -5), QuatD.Identity),
            new("t", "t", Part("thermometer"), new(0, .5, .625), QuatD.FromAxisAngle(Vec3d.UnitY, -Math.PI / 2))];
        Assert.Equal("a", PartPicking.Nearest(parts, new(new(.4, 1, 9), -Vec3d.UnitZ))!.Value.Part.Node);
        Assert.Equal("t", PartPicking.Nearest(parts, new(new(0, .6, 9), -Vec3d.UnitZ))!.Value.Part.Node);
        var beside = new Ray(new(.16, .6, 9), -Vec3d.UnitZ); Assert.Equal("a", PartPicking.Nearest(parts, beside)!.Value.Part.Node);
        Assert.Equal("t", PartPicking.Nearest(parts, beside, _ => .1)!.Value.Part.Node);
        Assert.Null(PartPicking.Nearest(parts, new(new(0, 50, 9), -Vec3d.UnitZ)));
    }

    [Fact]
    public void LensAgreesWithTheRendererAndWithItself()
    {
        var camera = new HangarCamera { Yaw = 1.1, Pitch = .3, Distance = 17, Height = 6 }; var screen = new Vector2(1720, 720);
        camera.Settle(screen); var lens = camera.Lens(screen);
        var view = RenderMath.BuildViewMatrix(lens.Orientation);
        var projection = RenderMath.BuildInfiniteReversedZProjection(lens.FieldOfView, screen.X / screen.Y, .05);
        foreach (var point in new Vec3d[] { new(0, 6, 0), new(2, 9, -1), new(-3, 1, 4) })
        {
            Assert.True(lens.TryProject(point, out var at));
            Assert.True(RenderMath.TryProjectToNdc(CameraRelative.ToRenderPosition(point, lens.Position), view, projection, out var ndc));
            Assert.Equal((ndc.X + 1) * .5f * screen.X, at.X, 1f); Assert.Equal((1 - ndc.Y) * .5f * screen.Y, at.Y, 1f);
            var ray = lens.Through(at); Assert.True(Vec3d.Cross(ray.Direction, (point - lens.Position).Normalized()).Length < 1e-5);
        }
        Assert.False(lens.TryProject(lens.Position - lens.Forward, out _));
    }

    [Fact]
    public void TheCameraNeverGoesThroughTheFloorAndFramesTheWholeCraft()
    {
        var camera = new HangarCamera(); var screen = new Vector2(1600, 900);
        for (double pitch = -.6; pitch < 1.4; pitch += .1) for (double distance = 3; distance < 100; distance *= 2)
        {
            camera.Pitch = pitch; camera.Distance = distance; camera.Height = 0; camera.Settle(screen);
            Assert.True(camera.Lens(screen).Position.Y >= HangarCamera.Clearance - 1e-9);
        }
        camera.Margins = (330, 300, 60, 40); camera.Pitch = .1;
        foreach (var (height, radius) in new[] { (2.0, .7), (18, 2.5), (70, 8) })
        {
            camera.Frame(0, height, radius, screen); camera.Settle(screen); var lens = camera.Lens(screen);
            foreach (double y in new[] { 0, height })
            {
                Assert.True(lens.TryProject(new(0, y, 0), out var at)); Assert.InRange(at.X, 330, 1300); Assert.InRange(at.Y, 60, 860);
                Assert.InRange(at.X, 800, 830);
            }
        }
        // Zooming keeps the height under the pointer where it is on the screen.
        camera.Frame(0, 20, 2, screen); camera.Settle(screen); camera.Pitch = 0; camera.Settle(screen);
        Assert.True(camera.Lens(screen).TryProject(new(0, 16, 0), out var before)); camera.Zoom(3, 16, 30); camera.Settle(screen);
        Assert.True(camera.Lens(screen).TryProject(new(0, 16, 0), out var after)); Assert.InRange(after.Y - before.Y, -3f, 3f);
    }

    [Theory, InlineData(7.4, true, 0), InlineData(8, true, 15), InlineData(-20, true, 345), InlineData(359, true, 0), InlineData(12.3, false, 12.5),
        InlineData(-.1, false, 0)]
    public void AnglesSnapToStepsAndStayOnTheDial(double wanted, bool snap, double expected) => Assert.Equal(expected, PartSnapping.Angle(wanted, snap), 9);

    [Fact]
    public void HeightsClickIntoTheUsefulPlaces()
    {
        double At(double wanted, bool snap = true) => PartSnapping.Height(wanted, 1.1, 4, snap, .12);
        Assert.Equal(.55, At(.6)); Assert.Equal(2, At(1.93)); Assert.Equal(3.45, At(3.5)); Assert.Equal(1.2, At(1.23), 9);
        Assert.Equal(1.234, At(1.234, false)); Assert.Equal(0, At(-3)); Assert.Equal(4, At(9));
        // A part longer than what carries it has no flush position, only the middle.
        Assert.Equal(1, PartSnapping.Height(1.05, 6, 2, true, .12));
    }

    [Fact]
    public void WallsCatchPointersJustOffTheSilhouette()
    {
        PlacedPart[] craft = [new("t", "t", Part("tank-M"), Vec3d.Zero, QuatD.Identity), new("e", "e", Part("starter-M"), new(0, -2.25, 0), QuatD.Identity)];
        Ray Along(double x, double y) => new(new(x, y, 20), -Vec3d.UnitZ);
        Assert.Equal("t", PartSnapping.Wall(craft, Along(.3, 2), .5)!.Value.Body.Node);
        var beside = PartSnapping.Wall(craft, Along(1.6, 2), .5)!.Value; Assert.Equal(1.6, beside.Point.X, 6); Assert.Equal(0, beside.Point.Z, 6);
        Assert.Null(PartSnapping.Wall(craft, Along(1.9, 2), .5)); Assert.Null(PartSnapping.Wall(craft, Along(.3, -1), .5));
        var where = PartSnapping.OnWall(craft[0], beside.Point, Part("fin-M"), 3, true, .1);
        Assert.Equal(new Placement("t", DesignSocket.Side, 0, 2, 3), where);
    }

    [Fact]
    public void ALoadSlidesAlongItsSeparatorButNeverOffIt()
    {
        var separator = new PlacedPart("r", "r", Part("radial-M"), new(1.25, 6, 0), QuatD.Identity); var load = Part("solid-M");
        double own = PartDimensions.Height(separator.Part);
        double At(double y) => PartSnapping.OnSeparator(separator, new(3, y, 0), load, 0, true, .15).Height;
        Assert.Equal(own / 2, At(6 + own / 2 + .05), 9); Assert.Equal(-.5, At(5.45), 4); Assert.True(At(50) < own / 2 + 5.5 && At(50) > 4);
        Assert.True(At(-50) > own / 2 - 5.5);
    }

    [Fact]
    public void EveryPartHasAShapeThatCanBeHitThroughItsMiddle()
    {
        foreach (var part in CraftDesignTests.Catalog.Parts)
        {
            var placed = new PlacedPart("x", "x", part, new(3, 2, 1), QuatD.FromAxisAngle(Vec3d.UnitY, .7)); var eye = placed.Middle + new Vec3d(9, 6, 30);
            Assert.True(PartPicking.Hit(placed, new(eye, (placed.Middle - eye).Normalized())) is { } hit
                && Math.Abs(hit.Distance - (placed.Middle - eye).Length) <= PartBounds.Reach(part) + 1e-6, part.Id);
        }
        Assert.Equal(CraftDesignTests.Catalog.Parts.Count, CraftDesignTests.Catalog.Parts.Select(p => p.Id).Distinct().Count());
    }
}
