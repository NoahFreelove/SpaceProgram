using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>The mouse cannot be captured in a picture, so what a click or a drag means is checked here.</summary>
public class MapInterfaceTests
{
    private const double Mu = 3.5316e12;
    private static readonly Vector2 Screen = new(1600, 900);
    private static readonly Vec3d Anchor = new(1.4e11, -3e9, 2.2e10);
    private static readonly OrbitalElements Eccentric = new(8e6, .92, .4, 1.1, 2.2, .7, 100, Mu), Flyby = new(-3e6, 1.4, .9, 2.1, .3, -2, 50, Mu);

    private static MapProjection Look(double distance, double yaw = .4, double pitch = .8, Vec3d? at = null) => new(new FlightCamera { Focus = at ?? Anchor, Distance = distance, Yaw = yaw, Pitch = pitch }.State, Screen);

    [Fact]
    public void ProjectionPutsTheFocusInTheMiddleAndUpIsUp()
    {
        var view = Look(1e7, 0, 0); Assert.True(view.TryProject(Anchor, out var middle)); Assert.True((middle - Screen / 2).Length() < .01f);
        view.TryProject(Anchor + Vec3d.UnitY * 1e6, out var above); Assert.True(above.Y < middle.Y); Assert.Equal(middle.X, above.X, 2);
        Assert.Equal(middle.Y - above.Y, view.Extent(1e6, 1e7), 2); Assert.False(view.TryProject(view.Eye + (view.Eye - Anchor), out _));
    }

    [Theory, InlineData(3e7, false), InlineData(4e6, false), InlineData(4e5, false), InlineData(4e7, true)]
    public void TracedLinesStayOnTheOrbit(double distance, bool open)
    {
        var path = new ConicPath(open ? Flyby : Eccentric); double span = open ? 1.8 : Math.PI; var line = new List<LinePoint>();
        // Close views look at a point on the orbit itself, where segmentation would show.
        var view = Look(distance, at: distance < 1e7 ? Anchor + path.At(.3) : Anchor); OrbitLines.Trace(path, Anchor, -span, span, view, line); Assert.InRange(line.Count, 10, 4000);
        int visible = 0;
        for (double x = -span; x <= span; x += .00171)
        {
            if (!view.TryProject(Anchor + path.At(x), out var truth) || !view.OnScreen(truth)) continue;
            visible++; var (anomaly, off, _) = OrbitLines.Pick(line, truth); Assert.True(off < .6f, $"{off} units off at {x}"); Assert.True(view.TryProject(Anchor + path.At(anomaly), out var back)); Assert.True((back - truth).Length() < 1.5f);
        }
        Assert.True(visible > 5);
    }

    [Fact]
    public void LinesBehindTheCameraAreCutNotMirrored()
    {
        var path = new ConicPath(Eccentric); var camera = new FlightCamera { Focus = Anchor + path.At(0), Distance = 5e4, Yaw = 1, Pitch = .1 }; var view = new MapProjection(camera.State, Screen); var line = new List<LinePoint>(); OrbitLines.Trace(path, Anchor, -Math.PI, Math.PI, view, line);
        Assert.NotEmpty(line); Assert.True(line[0].Starts); Assert.All(line, p => Assert.True(p.InCamera.Z > 0));
    }

    [Fact]
    public void PlanetsHideWhatIsBehindThem()
    {
        Vec3d planet = new(0, 0, 100); Assert.True(OrbitLines.Hidden(new(0, 0, 200), planet, 10)); Assert.False(OrbitLines.Hidden(new(0, 0, 60), planet, 10)); Assert.False(OrbitLines.Hidden(new(50, 0, 200), planet, 10));
    }

    [Fact]
    public void HandlesAreAlwaysApartAndCanBeHit()
    {
        var random = new Random(5); Vec3d Any() => new Vec3d(random.NextDouble() - .5, random.NextDouble() - .5, random.NextDouble() - .5).Normalized();
        for (int n = 0; n < 500; n++)
        {
            Vec3d prograde = Any(), normal = Vec3d.Cross(prograde, Any()).Normalized(), radial = Vec3d.Cross(normal, prograde); var view = Look(1e7, random.NextDouble() * 6, random.NextDouble() * 3 - 1.5);
            var handles = ManeuverGizmo.Handles(view, prograde, normal, radial); var node = new Vector2(400, 300); var all = Enumerable.Range(0, 6).Select(i => node + handles[i / 2] * (i % 2 == 0 ? 1 : -1)).ToArray();
            for (int i = 0; i < 6; i++) { Assert.Equal(i, ManeuverGizmo.Hit(all[i], node, handles)); for (int j = 0; j < i; j++) Assert.True((all[i] - all[j]).Length() > 2 * ManeuverGizmo.HandleRadius, $"{(all[i] - all[j]).Length()}"); }
            Assert.Equal(-1, ManeuverGizmo.Hit(node + new Vector2(200, 0), node, handles));
        }
    }

    [Fact]
    public void HandlesPointAlongTheirAxes()
    {
        // Looking down on the orbit plane: prograde and radial lie flat, normal points at the viewer.
        var view = Look(1e7, 0, 1.55); var handles = ManeuverGizmo.Handles(view, Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ);
        Assert.True(handles[0].X > 40); Assert.True(handles[2].Y > 30);
    }

    [Fact]
    public void PullingAHandleAddsAndPushingRemoves()
    {
        Vector2 node = new(100, 100), handle = new(56, 0); Assert.Equal(0, ManeuverGizmo.Pull(node + handle, node, handle), 3); Assert.Equal(40, ManeuverGizmo.Pull(node + new Vector2(96, 25), node, handle), 3); Assert.Equal(-30, ManeuverGizmo.Pull(node + new Vector2(26, 0), node, handle), 3);
        Assert.Equal(0, ManeuverGizmo.Rate(2)); Assert.Equal(-ManeuverGizmo.Rate(50), ManeuverGizmo.Rate(-50)); double last = 0; for (float p = 5; p < 250; p += 5) { double rate = ManeuverGizmo.Rate(p); Assert.True(rate > last); last = rate; }
        Assert.InRange(ManeuverGizmo.Rate(10), .1, .5); Assert.InRange(ManeuverGizmo.Rate(150), 100, 400);
        Assert.Equal(new Vec3d(-3, 0, 0), ManeuverGizmo.Adjust(Vec3d.Zero, 1, 3)); Assert.Equal(new Vec3d(1, 5, 1), ManeuverGizmo.Adjust(new(1, 2, 1), 2, 3)); Assert.Equal(new Vec3d(1, 2, -2), ManeuverGizmo.Adjust(new(1, 2, 1), 5, 3));
    }

    [Fact]
    public void DraggingANodeKeepsItsOrbitCountAndNeverGoesIntoThePast()
    {
        var path = new ConicPath(Eccentric); var clock = new SimClock(.02, 0); clock.Advance(50000); double period = Eccentric.Period; long Tick(double s) => (long)Math.Round(s / .02);
        double third = 2.4 * period + 5000; long before = Tick(third), after = ManeuverGizmo.TickAt(path, path.AnomalyAt(third) - 4 * Math.PI + .1, before, clock.TickCount + 1, null, clock); Assert.InRange((after - before) * .02, 1, period / 2);
        long early = ManeuverGizmo.TickAt(path, path.AnomalyAt(clock.CurrentSeconds) - .2, clock.TickCount + 50, clock.TickCount + 1, null, clock); Assert.InRange(early * .02, clock.CurrentSeconds, clock.CurrentSeconds + period);
        var open = new ConicPath(Flyby); Assert.Equal(900, ManeuverGizmo.TickAt(open, 5, 500, 100, 900, clock)); Assert.Equal(100, ManeuverGizmo.TickAt(open, -5, 500, 100, 900, clock));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void OrbitNormalMatchesTheMotion(bool open)
    {
        var orbit = open ? Flyby : Eccentric; var state = OrbitalMechanics.ToStateVectors(orbit, 400); Assert.True((MapView.Normal(orbit) - Vec3d.Cross(state.Position, state.Velocity).Normalized()).Length < 1e-9);
    }
}
