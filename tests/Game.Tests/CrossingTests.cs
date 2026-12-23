using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Craft whose orbits cross: at a million times real time one goes round eleven times in a tick, and still nobody is run over without a word.</summary>
public sealed class CrossingTests(ITestOutputHelper output)
{
    private const double Reach = 40;

    /// <summary>Two orbits that meet at one point at one moment, or miss it by a time, seconds.</summary>
    private static (OrbitalElements A, OrbitalElements B) Meeting(CelestialBody body, Random rng, double at, double late)
    {
        double mu = body.GravitationalParameter, r = body.ClearRadius + 20000 + 400000 * rng.NextDouble();
        Vec3d Some() => new Vec3d(rng.NextDouble() - .5, rng.NextDouble() - .5, rng.NextDouble() - .5).Normalized();
        Vec3d up = Some(); OrbitalElements Through(double time)
        {
            for (; ; )
            {
                Vec3d level = Vec3d.Cross(up, Some()).Normalized();
                Vec3d v = (level + up * (.3 * (rng.NextDouble() - .5))) * Math.Sqrt(mu / r) * (.95 + .4 * rng.NextDouble());
                var orbit = OrbitalMechanics.FromStateVectors(up * r, v, mu, time); if (orbit.PeriapsisRadius > body.ClearRadius) return orbit;
            }
        }
        return (Through(at), Through(at + late));
    }

    [Fact]
    public void AMeetingIsFoundHoweverFarAhead()
    {
        var terra = TestWorld.World.Build()["Terra"]; var rng = new Random(11); double mu = terra.GravitationalParameter;
        for (int i = 0; i < 300; i++)
        {
            double at = 100 + 20000 * rng.NextDouble(); var (a, b) = Meeting(terra, rng, at, 0);
            var found = Crossing.Next(new(a), new(b), mu, Reach, 0, 20100); Assert.NotNull(found);
            // It may find an earlier one, but none that is not there, and never comes too late.
            double apart = (OrbitalMechanics.ToStateVectors(a, found.Value.At).Position - OrbitalMechanics.ToStateVectors(b, found.Value.At).Position).Length;
            Assert.True(apart < Reach + 1 && found.Value.At <= at, $"{i}: {found.Value.At} for {at}, {apart} m");
        }
    }

    [Fact]
    public void NothingIsFoundWhereThereIsNothing()
    {
        var terra = TestWorld.World.Build()["Terra"]; var rng = new Random(12); double mu = terra.GravitationalParameter; int misses = 0, near = 0;
        for (int i = 0; i < 24; i++)
        {
            double at = 100 + 3000 * rng.NextDouble(); var (a, b) = Meeting(terra, rng, at, .05 + .5 * rng.NextDouble());
            double closest = double.PositiveInfinity, first = double.PositiveInfinity;
            for (double t = 0; t <= 3600; t += .01)
            {
                double d = (OrbitalMechanics.ToStateVectors(a, t).Position - OrbitalMechanics.ToStateVectors(b, t).Position).Length;
                closest = Math.Min(closest, d); if (d <= Reach) { first = t; break; }
            }
            var found = Crossing.Next(new(a), new(b), mu, Reach, 0, 3600);
            if (found is null) { misses++; if (closest < 1000) near++; Assert.True(closest > Reach - .5, $"{i}: missed one at {closest} m"); }
            else Assert.Equal(first, found.Value.At, .02);
        }
        output.WriteLine($"{misses} misses, {near} of them under a kilometre"); Assert.True(near > 8);
    }

    private static (FlightSession Session, List<FlightEvent> Heard) Crossers(double inSeconds, double late, double angle = .8)
    {
        var s = DockingFlightTests.Meet("top", 100);
        double now = s.Clock.CurrentSeconds, mu = s.Vessel.Parent.GravitationalParameter, r = s.Vessel.Parent.Radius + 300000;
        foreach (var craft in s.Crafts)
        {
            // One is a little faster, so that they meet at the crossing only once.
            bool own = craft == s.Active; double v = Math.Sqrt(mu / r) * (own ? 1 : 1.013), tilt = own ? 0 : angle;
            if (craft.Vessel.Mode == VesselMode.Physics) s.Controller.SwitchToRails(craft.Vessel);
            Vec3d velocity = new Vec3d(0, Math.Sin(tilt), Math.Cos(tilt)) * v;
            s.Controller.SetRailsOrbit(craft.Vessel, OrbitalMechanics.FromStateVectors(new(r, 0, 0), velocity, mu, now + inSeconds + (own ? 0 : late)));
        }
        var heard = new List<FlightEvent>(); s.EventRaised += heard.Add; return (s, heard);
    }
    private static void Run(FlightSession s, int ticks, Func<bool>? until = null) { for (int i = 0; i < ticks && until?.Invoke() != true; i++) s.Tick(); }

    /// <summary>Both go round several times first. The clock stops a minute before, once, and says who, when and how fast.</summary>
    [Theory, InlineData(1_000_000), InlineData(10_000), InlineData(100)]
    public void TheClockStopsAMinuteBeforeACollision(long warp)
    {
        double due = warp == 100 ? 900 : 20000; var (s, heard) = Crossers(due, 0); double start = s.Clock.CurrentSeconds; s.RequestedWarp = warp;
        Run(s, 20000, () => heard.Any(e => e.Data == "Store")); double left = start + due - s.Clock.CurrentSeconds;
        output.WriteLine(string.Join(" | ", heard.Select(e => e.Message)) + $" ({left:0.0} s left)");
        Assert.InRange(left, 55, 66); Assert.Equal(1, s.RequestedWarp);
        Assert.Contains("Store crosses your path in 6", Assert.Single(heard, e => e.Kind == FlightEventKind.Message).Message);
        // Whoever does nothing is hit, at any warp from here, and is not told twice.
        s.RequestedWarp = 1000; Run(s, 6000, () => s.Active.Condition == HullCondition.Destroyed);
        Assert.Equal(start + due, s.Clock.CurrentSeconds, 1.0); Assert.Contains(heard, e => e.Kind == FlightEventKind.Collision);
        Assert.Single(heard, e => e.Kind == FlightEventKind.Message && e.Message.Contains("crosses"));
    }

    [Fact]
    public void ALittlePushIsEnoughToGetOutOfTheWay()
    {
        var (s, heard) = Crossers(5000, 0); s.RequestedWarp = 100_000; Run(s, 2000, () => heard.Any(e => e.Data == "Store")); Assert.Contains(heard, e => e.Data == "Store");
        s.Controls.Sas = SasMode.Prograde; Run(s, 1500, () => Vec3d.Dot(s.Telemetry.Orientation.Rotate(Vec3d.UnitY), s.Telemetry.Velocity.Normalized()) > .999);
        double v = s.Telemetry.OrbitalSpeed; s.Controls.Throttle = 1; Run(s, 1500, () => s.Telemetry.OrbitalSpeed > v + 8);
        s.Controls.Throttle = 0; s.RequestedWarp = 1000; Run(s, 2000);
        Assert.DoesNotContain(heard, e => e.Kind == FlightEventKind.Collision); Assert.NotEqual(HullCondition.Destroyed, s.Active.Condition);
        Assert.Equal(1000, s.RequestedWarp);
    }

    /// <summary>One that goes by a third of a kilometre away is nobody's business.</summary>
    [Fact]
    public void ANearMissHoldsNobodyUp()
    {
        var (s, heard) = Crossers(20000, .2); double start = s.Clock.CurrentSeconds; s.RequestedWarp = 100_000; Run(s, 40);
        Assert.Equal(80000, s.Clock.CurrentSeconds - start, 1.0); Assert.Empty(heard);
    }

    /// <summary>It takes about 20 us; the bound only catches a search that crawls.</summary>
    [Fact]
    public void LookingAheadCostsLittle()
    {
        var terra = TestWorld.World.Build()["Terra"]; var rng = new Random(13); double mu = terra.GravitationalParameter, best = double.PositiveInfinity;
        var pairs = Enumerable.Range(0, 200).Select(_ => Meeting(terra, rng, 30000, 5)).ToArray();
        for (int k = 0; k < 6; k++)
        {
            var clock = Stopwatch.StartNew(); foreach (var (a, b) in pairs) Crossing.Next(new(a), new(b), mu, Reach, 0, 20000);
            best = Math.Min(best, clock.Elapsed.TotalMilliseconds / pairs.Length);
        }
        output.WriteLine($"{best * 1000:0} us for a tick of 20,000 s"); Assert.True(best < 5);
    }
}
