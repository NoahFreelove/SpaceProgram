using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Visuals;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>
/// Another world comes down on one that has a sea. In the simulation the sea is gone in that moment; for the eye it is there until the fire comes by.
/// Whatever is drawn in it has to believe the eye.
/// </summary>
[Collection(nameof(HudLayoutTests))]
public sealed class SeaAndFireTests(ITestOutputHelper output)
{
    [Fact]
    public void AHullRidesOnTheOldSeaUntilTheFireIsThereAndNeverOnTheMelt()
    {
        var s = SeaTests.Afloat(SeaTests.Capsule, 1); var log = new List<FlightEvent>(); s.EventRaised += log.Add; WorldsMeetTests.SendLuna(s); var ride = SeaRide.Of(s); var terra = s.Vessel.Parent;
        using var probe = new ScreenProbe(); var events = new WorldEventVisuals(probe.Services); double before = double.NaN, most = 0, step = 0;
        StruckWorld? Look()
        {
            double now = s.Clock.CurrentSeconds; Vec3d eye = SeaTests.Above(s, 3); var struck = events.StruckNow(s, terra, eye, now); ride.Update(s, eye, 1, true, SeaTests.Looks, struck);
            double shift = Vec3d.Dot(ride.Moved(s.Vessel).Shift, s.Telemetry.Up); if (!double.IsNaN(before)) step = Math.Max(step, Math.Abs(shift - before)); before = shift; most = Math.Max(most, Math.Abs(shift)); return struck;
        }
        for (int i = 0; i < 60000 && !(s.ComingCollision is { } c && c.TimeSeconds - s.Clock.CurrentSeconds < 3); i++) { s.RequestedWarp = s.ComingCollision is { } near && near.TimeSeconds - s.Clock.CurrentSeconds < 100 ? 1 : 1000; s.Tick(); }
        // Across the moment itself nothing jumps, although the body has lost its sea.
        for (int i = 0; i < 150 && s.Bodies.Collisions.Count == 0 || i < 300; i++) { Look(); s.Tick(); }
        Assert.Single(s.Bodies.Collisions); Assert.Null(terra.SeaLevelAltitude); Assert.True(s.Active.Afloat); Assert.InRange(most, .02, 5); Assert.InRange(step, 0, .06);
        var drawn = Look()!.Value; Assert.True(drawn.Old); Vec3d place = s.Vessel.LandedBodyFixedPosition; Assert.True(drawn.HasWater(drawn.Here(place.Normalized()))); Assert.InRange(ride.Weather.Height, .05, 10);
        // Its water is drawn where the hull lies.
        Assert.InRange(drawn.SurfaceAt(drawn.Here(place.Normalized())) - terra.SurfaceRadiusAt(place.Normalized()), -.01, .01);

        string save = s.Save(); step = 0; double lost = double.NaN, still = double.NaN; var met = Meetings.Of(s)[0]; double angle = drawn.Fire!.Value.Angle(drawn.Here(place.Normalized())); output.WriteLine($"{angle * 180 / Math.PI:N1} degrees round, waves of {ride.Weather.Height:N2} m, moved by up to {most:N2} m"); Assert.InRange(angle, .9, 3.1);
        for (int i = 0; i < 50 * 400 && s.Active.Condition != HullCondition.Destroyed; i++) { double shift = before; Look(); if (before == 0 && double.IsNaN(still)) still = s.Clock.CurrentSeconds - met.Contact; s.Tick(); }
        Assert.Equal(HullCondition.Destroyed, s.Active.Condition); lost = s.Clock.CurrentSeconds - met.Contact; double fire = met.Film.Larger(lost, met.Larger.Turn).Front; output.WriteLine($"still after {still:N2} s, lost after {lost:N2} s, the fire was at {fire * 180 / Math.PI:N2} degrees");
        // It lies still for the last second at most, does not stop with a jerk, and is not seen standing on the melt.
        Assert.InRange(step, 0, .06); Assert.InRange(lost - still, .2, 3); Assert.InRange(fire - angle, 0, .003);
        drawn = Look()!.Value; Assert.False(drawn.HasWater(drawn.Here(place.Normalized()))); Assert.Equal(0, ride.HeightAt(terra, place.Normalized())); Assert.Equal(0, ride.Weather.Height);
        var again = FlightSession.Load(TestWorld.Content, save); for (int i = 0; i < 50 * 400 && again.Active.Condition != HullCondition.Destroyed; i++) again.Tick(); Assert.Equal(s.Clock.TickCount, again.Clock.TickCount);

        // And on the new ground there has never been any.
        while (s.Clock.CurrentSeconds - met.Contact < met.Film.Renewed + 1) s.Tick(); ride.Update(s, SeaTests.Above(s, 3), 1, true, _ => met.LookOf(met.Larger, met.Film.Renewed + 1, _ => true)); Assert.Equal(0, ride.Weather.Height); Assert.Null(ride.Struck(terra)); Assert.Equal(0, ride.HeightAt(terra, place.Normalized()));
    }

    /// <summary>The fire comes over a sea that has lain down, and nobody pays for a sea that is not there.</summary>
    [Fact]
    public void WavesLieDownBeforeTheFireAndMeltHasNone()
    {
        var melt = new Game.Rendering.MoltenWorld("terra", Vec3d.UnitZ, 1, 2300, 4, Vec3d.Zero, 0, 0, 5400, 0, .5, 1, 0, 0, QuatD.Identity); const double radius = 600000; Vec3d At(double angle) => new(Math.Sin(angle), 0, Math.Cos(angle));
        Assert.Equal(1, melt.WavesLeft(At(1.2), 3, radius)); Assert.Equal(0, melt.WavesLeft(At(1.004), 3, radius)); Assert.Equal(0, melt.WavesLeft(At(.5), 3, radius)); Assert.InRange(melt.WavesLeft(At(1.0145), 3, radius), .05, .95);
        // Whoever is higher up sees the fire sooner, and it must not run into standing waves there either.
        Assert.Equal(0, melt.WavesLeft(At(1.06), 2000, radius)); Assert.True(melt.Covers(At(.9), .05)); Assert.False(melt.Covers(At(.9), .08)); Assert.False(melt.Covers(At(1.01), .001));
        // In a basin there is melt, and round it a sea like any other.
        var basin = melt with { Front = 9, Edge = .3 }; Assert.Equal(1, basin.WavesLeft(At(.6), 3, radius)); Assert.Equal(0, basin.WavesLeft(At(.2), 3, radius)); Assert.True(basin.Covers(At(.05), .02)); Assert.False(basin.Covers(At(.29), .02));
    }
}
