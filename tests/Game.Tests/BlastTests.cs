using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>What an impact does to craft on the same world: destroyed near it, damaged further out, shaken far away.</summary>
public sealed class BlastTests(ITestOutputHelper output)
{
    private static (FlightSession Flight, List<FlightEvent> Log) Stand(string world, StartWay way = StartWay.Ground, double? altitude = null)
    {
        var f = FlightSession.Begin(TestWorld.Content, TestWorld.World, way == StartWay.Pad ? TestWorld.Launcher() : FlightStartTests.Lander(way == StartWay.Descent), new FlightStart("sol", world, way) { Altitude = altitude }).Session;
        var log = new List<FlightEvent>(); f.EventRaised += log.Add; return (f, log);
    }
    /// <summary>Where a craft is, fixed to the ground, turned a way along the surface.</summary>
    private static Vec3d Beside(FlightSession f, double metres)
    {
        double time = f.Clock.CurrentSeconds; var body = f.Vessel.Parent; Vec3d here = f.Vessel.ParentRelativeState(time).Position; here = (body.Rotation?.ToBodyFixed(here, time) ?? here).Normalized();
        Vec3d east = Vec3d.Cross(Vec3d.UnitY, here).Normalized(); double angle = metres / body.Radius; return here * Math.Cos(angle) + east * Math.Sin(angle);
    }
    private static void Strike(FlightSession f, double metres, double radius = 800) => f.Bodies.AddCrater(f.Vessel.Parent, new Crater(Beside(f, metres), radius, radius / 5, radius / 20));
    private static void Run(FlightSession f, double seconds) { for (int i = 0; i < seconds * 50; i++) f.Tick(); }
    private static double Energy(FlightSession f, double radius) => BlastPhysics.ImpactEnergy(radius, f.Vessel.Parent.GravitationalParameter / (f.Vessel.Parent.Radius * f.Vessel.Parent.Radius));
    private static int Broken(FlightSession f) => f.Active.Loadout.Status.Count(s => s.Broken);

    [Theory] [InlineData("Terra", 3, 9.2, 13)] [InlineData("Rust", 2, 9.5, 32)]
    public void NearItEverythingGoesFurtherOutPartsAndFarAwayNothing(string world, double lost, double hurt, double shaken)
    {
        // The crater of First Light, 800 m across the radius.
        foreach (double km in new[] { lost, shaken })
        {
            var (f, log) = Stand(world); Strike(f, km * 1000); Run(f, km * 1000 / 300 + 60); output.WriteLine($"{world} {km} km: {f.Telemetry.Condition}, {Broken(f)} broken: {string.Join(" | ", log.Select(e => e.Message))}");
            Assert.Equal(km == lost ? HullCondition.Destroyed : HullCondition.Intact, f.Telemetry.Condition);
            var said = log.Where(e => e.Kind == FlightEventKind.Blast).ToArray(); Assert.NotEmpty(said); Assert.True(said.Length <= 2);
            Assert.Equal(km != shaken, said.Any(e => e.Magnitude > 0)); if (km == lost) Assert.Contains("he blast", FlightSummary.Of(f).Cause);
        }
        // In between something always breaks, but which part a flying stone hits is drawn anew for every tick. One in six or so hits something vital, so a single strike proves nothing.
        var all = new List<HullCondition>();
        for (int wait = 0; wait < 12; wait++)
        {
            var (f, log) = Stand(world); for (int i = 0; i < wait; i++) f.Tick(); Strike(f, hurt * 1000); Run(f, hurt * 1000 / 300 + 60); all.Add(f.Telemetry.Condition);
            var said = log.Where(e => e.Kind == FlightEventKind.Blast).ToArray(); Assert.InRange(said.Length, 1, 2); Assert.Contains(said, e => e.Magnitude > 0);
        }
        output.WriteLine($"{world} {hurt} km, twelve times: {string.Join(", ", all)}"); Assert.DoesNotContain(HullCondition.Intact, all); Assert.True(all.Count(c => c == HullCondition.Damaged) > 6);
    }

    [Fact]
    public void TheBlowComesWhenTheThunderDoes()
    {
        var (f, log) = Stand("Terra"); Strike(f, 8000); double struck = f.Clock.CurrentSeconds, distance = (f.Vessel.ParentRelativeState(struck).Position - Site(f, 0)).Length;
        double due = BlastPhysics.ShockArrival(Energy(f, 800), f.Vessel.Parent.Atmosphere!.Value.SeaLevelDensity, distance); Assert.InRange(due, 5, distance / 340);
        while (f.Clock.CurrentSeconds + .02 < struck + due) f.Tick(); Assert.Equal(0, Broken(f)); Assert.DoesNotContain(log, e => e.Kind == FlightEventKind.Blast);
        for (int i = 0; i < 3; i++) f.Tick(); Assert.True(Broken(f) > 0); Assert.Contains(log, e => e.Kind == FlightEventKind.Blast);
    }
    private static Vec3d Site(FlightSession f, int crater)
    {
        var body = f.Vessel.Parent; Vec3d way = body.Craters[crater].BodyFixedDirection, at = way * body.SurfaceRadiusAt(way); return body.Rotation?.ToParentRelative(at, f.Clock.CurrentSeconds) ?? at;
    }

    [Fact]
    public void WhereThereIsNoAirOnlyLightAndRockArrive()
    {
        var (near, log) = Stand("Luna"); Strike(near, 6000); Run(near, 2); Assert.Equal(HullCondition.Intact, near.Telemetry.Condition);
        Run(near, 200); Assert.Equal(HullCondition.Destroyed, near.Telemetry.Condition); Assert.StartsWith("Buried by rock", log.Single(e => e.Kind == FlightEventKind.Blast).Message);
        var (far, quiet) = Stand("Luna"); Strike(far, 40000); Run(far, 400); Assert.Equal(HullCondition.Intact, far.Telemetry.Condition); Assert.DoesNotContain(quiet, e => e.Kind == FlightEventKind.Blast);
    }

    [Fact]
    public void AHillOrTheCurveOfTheWorldIsShelterFromTheFlash()
    {
        // A strike big enough to scorch at sixty kilometres: on a world this small that is over the horizon unless one is well up.
        var (low, _) = Stand("Luna"); Strike(low, 90000, 9000); var (high, _) = Stand("Luna", StartWay.Orbit, 60000); Strike(high, 90000, 9000); Run(low, 8); Run(high, 8);
        double Hottest(FlightSession f) => f.Active.Loadout.Status.Max(s => s.TemperatureK);
        output.WriteLine($"low {Hottest(low):N0} K, high {Hottest(high):N0} K"); Assert.InRange(Hottest(low), 0, 300); Assert.True(Hottest(high) > 400);
    }

    [Fact]
    public void AnOpenParachuteIsTornOffAndARocketOnThePadStandsInItsClamps()
    {
        var (f, log) = Stand("Terra", StartWay.Descent); foreach (int i in f.Active.Loadout.ChuteParts) f.Deploy(f.Active.Loadout.Parts[i].Id);
        for (int i = 0; i < 6000 && !f.Active.Loadout.Status.Any(s => s.Phase == PartPhase.Deployed && s.Opening >= 1); i++) f.Tick();
        Assert.Contains(f.Active.Loadout.Status, s => s.Phase == PartPhase.Deployed); Strike(f, 8300); double spin = f.Vessel.AngularVelocityBody.Length;
        for (int i = 0; i < 2000 && !log.Any(e => e.Kind == FlightEventKind.Blast); i++) { spin = f.Vessel.AngularVelocityBody.Length; f.Tick(); }
        output.WriteLine($"{f.Telemetry.AltitudeTerrain:N0} m up: {string.Join(" | ", log.Select(e => e.Message))}");
        Assert.Contains(log, e => e.Kind == FlightEventKind.ChuteTorn && e.Message.Contains("blast", StringComparison.Ordinal)); Assert.True(f.Vessel.AngularVelocityBody.Length > spin);
        var (pad, _) = Stand("Terra", StartWay.Pad); Strike(pad, 14000); Run(pad, 80); Assert.True(pad.Active.Clamped); Assert.Equal(HullCondition.Intact, pad.Telemetry.Condition); Assert.Equal(FlightSituation.Prelaunch, pad.Telemetry.Situation);
    }

    [Theory] [InlineData("Terra", 9200, 10)] [InlineData("Terra", 9200, 40)] [InlineData("Luna", 10000, 20)]
    public void ASaveInTheMiddleChangesNothing(string world, double metres, double after)
    {
        var (straight, _) = Stand(world); Strike(straight, metres); var broken = FlightSession.Load(TestWorld.Content, straight.Save());
        Run(straight, after); Run(broken, after); broken = FlightSession.Load(TestWorld.Content, broken.Save()); Assert.Equal(straight.Save(), broken.Save());
        Run(straight, 160 - after); Run(broken, 160 - after); Assert.Equal(straight.Save(), broken.Save()); Assert.True(Broken(straight) > 0);
        // Once it is over nothing of it is left in the save.
        Run(straight, 700); Assert.DoesNotContain("blasts", straight.Save());
    }

    [Fact]
    public void TheCapeIsOutsideEveryHazardOfFirstLight()
    {
        var f = TestWorld.Flight(); var log = new List<FlightEvent>(); f.EventRaised += log.Add; f.AddEvents("first-light"); var terra = f.Vessel.Parent; int before = terra.Craters.Count;
        for (int i = 0; i < 400000 && terra.Craters.Count == before; i++) { f.RequestedWarp = 1000; f.Tick(); }
        Assert.True(terra.Craters.Count > before); Run(f, 400); output.WriteLine(string.Join(" | ", log.Select(e => $"{e.Kind}: {e.Message}")));
        Assert.Equal(HullCondition.Intact, f.Telemetry.Condition); Assert.Equal(0, Broken(f)); Assert.True(f.Active.Clamped); Assert.Contains(log, e => e.Kind == FlightEventKind.Blast && e.Magnitude == 0);
    }
}
