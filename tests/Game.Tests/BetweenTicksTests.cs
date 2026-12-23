using System;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Visuals;
using Game.Core.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>A screen shows more pictures than there are ticks. What it shows in between has to be one moment, for everything in it.</summary>
public class BetweenTicksTests
{
    private static FlightSession Climbing()
    { var s = TestWorld.Flight(LaunchKind.Pad); s.Controls.Throttle = 1; s.Stage(); for (int i = 0; i < 900; i++) { s.Controls.Yaw = .2; s.Tick(); } return s; }
    private static FlightSession Turning()
    { var s = TestWorld.Flight(LaunchKind.Orbit); s.Controls.Sas = SasMode.Off; for (int i = 0; i < 60; i++) { s.Controls.Yaw = 1; s.Tick(); } return s; }

    public static TheoryData<string, long> Moments => new() { { "pad", 1 }, { "climb", 1 }, { "climb", 3 }, { "orbit", 1 }, { "turning", 1 }, { "turning", 4 }, { "descent", 1 } };

    /// <summary>The picture right after a tick is the one right before it.</summary>
    [Theory, MemberData(nameof(Moments))]
    public void APictureRightAfterATickIsWhereTheLastOneEnded(string flight, long warp)
    {
        var s = flight switch { "pad" => TestWorld.Flight(LaunchKind.Pad), "climb" => Climbing(), "turning" => Turning(), "descent" => TestWorld.Flight(LaunchKind.Descent), _ => TestWorld.Flight(LaunchKind.Orbit) };
        s.RequestedWarp = warp; for (int i = 0; i < 5; i++) s.Tick(); var body = s.Vessel.Parent;
        (Vec3d Own, Vec3d Below, QuatD Attitude, double Time) Seen(double alpha)
        {
            double time = FlightView.TimeAt(s, alpha); Vec3d own = FlightView.RenderPosition(s, s.Vessel, alpha) - body.AbsolutePosition(time);
            return (own, body.Rotation?.ToBodyFixed(own, time) ?? own, FlightView.RenderAttitude(s, s.Vessel, alpha), time);
        }
        for (int i = 0; i < 20; i++)
        {
            var before = Seen(1); s.Tick(); var after = Seen(0); double most = warp * warp * .02;
            Assert.Equal(before.Time, after.Time, 9); Assert.InRange((before.Own - after.Own).Length, 0, most); Assert.InRange((before.Below - after.Below).Length, 0, most);
            Assert.InRange(2 * Math.Acos(Math.Min(1, Math.Abs(QuatD.Dot(before.Attitude, after.Attitude)))), 0, warp * warp * .002);
            // And it gets from there to the tick without going back.
            double way = (Seen(1).Own - after.Own).Length, last = 0; foreach (double a in new[] { .25, .5, .75, 1 }) { double now = (Seen(a).Own - after.Own).Length; Assert.True(now >= last && now <= way + 1e-6); last = now; }
        }
    }

    /// <summary>What a stage throws off when it lets go flies along with the craft, and does not jump about beside it.</summary>
    [Fact]
    public void SparksStayBesideTheCraftTheyCameFrom()
    {
        var s = TestWorld.Flight(LaunchKind.Orbit); using var visuals = new FlightVisuals(null!); visuals.Update(s); for (int i = 0; i < 5; i++) { s.Tick(); visuals.Update(s); }
        s.Stage(); for (int i = 0; i < 3; i++) { s.Tick(); visuals.Update(s); }
        double Furthest(double alpha)
        {
            var body = s.Vessel.Parent; double time = FlightView.TimeAt(s, alpha), most = 0; Vec3d craft = FlightView.RenderPosition(s, s.Vessel, alpha); var turn = body.Rotation?.OrientationAt(time) ?? QuatD.Identity;
            Assert.True(visuals.ParticleCount > 5);
            foreach (ref readonly var p in visuals.Particles) most = Math.Max(most, (ParticlePool.PlaceOf(p, body.AbsolutePosition(time), turn.Rotate(Vec3d.UnitX), turn.Rotate(Vec3d.UnitY), turn.Rotate(Vec3d.UnitZ), FlightView.Lead(s, alpha)) - craft).Length);
            return most;
        }
        double there = Furthest(1); foreach (double alpha in new[] { 0, .2, .5, .9 }) Assert.InRange(Furthest(alpha), 0, there + 1);
    }

    /// <summary>Nothing moves while the game is paused, however often it is drawn.</summary>
    [Fact]
    public void APausedFlightStandsStill()
    {
        var s = Climbing(); s.Paused = true; Vec3d at = FlightView.RenderPosition(s, s.Vessel, 0);
        foreach (double alpha in new[] { .3, .9, 1 }) Assert.Equal(at, FlightView.RenderPosition(s, s.Vessel, alpha));
        Assert.Equal(s.Clock.CurrentSeconds, FlightView.TimeAt(s, .4));
    }
}
