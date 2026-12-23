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

/// <summary>The last burn before the ground, flown exactly as the instruments say, on worlds with much air, little air and none.</summary>
public sealed class BrakingTests(ITestOutputHelper output)
{
    private static CraftLoadout Lander(string engine)
    {
        var made = DesignCompiler.Compile(new("lander", "Lander", [new("pod", "command-S"), new("tank", "tank-S", "pod"), new("engine", engine, "tank"), new("legs", "leg-S", "tank", DesignSocket.Side, 0, .4, 4)]), CraftDesignTests.Catalog);
        Assert.True(made.CanFly, string.Join(" ", made.Issues.Select(i => i.Message))); return new(made.Blueprint!);
    }

    /// <summary>Falling straight down, tail first, with so much fuel left.</summary>
    private static FlightSession Falling(string world, string engine, double height, double speed, double fuel)
    {
        var place = TestWorld.World with { LaunchSites = [.. TestWorld.World.LaunchSites, new LaunchSite("field", "Field", world, 5, 20)] };
        var f = new FlightSession(TestWorld.Content, place, Lander(engine), LaunchKind.Orbit, siteId: "field"); if (f.Active.Engines.Count == 0) f.Stage(); var body = f.Vessel.Parent;
        Vec3d up = f.Telemetry.Up, position = up * (body.SurfaceRadiusAt((body.Rotation?.ToBodyFixed(up, 0) ?? up).Normalized()) + height);
        var l = f.Active.Loadout; double full = l.FuelKg; for (int t = 0; t < l.Fuel.Length; t++) l.Fuel[t] *= fuel;
        f.Controller.SetRailsOrbit(f.Vessel, OrbitalMechanics.FromStateVectors(position, (body.Rotation?.SurfaceVelocityAt(position) ?? Vec3d.Zero) - up * speed, body.GravitationalParameter, f.Clock.CurrentSeconds));
        f.Tick(); f.Controller.SetAttitude(f.Vessel, QuatD.FromToRotation(Vec3d.UnitY, up), Vec3d.Zero); f.Controls.Frame = SpeedFrame.Surface; f.Controls.Sas = SasMode.Retrograde; f.Tick(); return f;
    }

    /// <summary>In thick air an engine for empty space has a third of its thrust and burns as much fuel as ever for it. The
    /// instruments used to know only the first half, and said there was enough when the tank ran dry on the way down.</summary>
    [Theory]
    [InlineData("Terra", "starter-S", 200)] [InlineData("Veil", "starter-S", 60)] [InlineData("Murk", "vacuum-S", 60)] [InlineData("Rust", "vacuum-S", 250)] [InlineData("Luna", "vacuum-S", 150)]
    public void ABurnThatIsSaidToBeEnoughStopsTheCraftJustAboveTheGround(string world, string engine, double speed)
    {
        int enough = 0;
        foreach (double fuel in new[] { .03, .06, .1, .15, .2, .3, .5 })
        {
            var f = Falling(world, engine, 3000, speed, fuel); BrakingBurn? lit = null; double at = 0;
            for (int i = 0; i < 50 * 300 && f.Telemetry.VerticalSpeed < -1.5 && f.Active.Condition == HullCondition.Intact && f.Vessel.Mode != VesselMode.Landed; i++)
            {
                if (lit is null && f.Landing?.Burn is { SecondsToIgnition: <= .05 } b) { lit = b; f.Controls.Throttle = 1; at = f.Clock.CurrentSeconds; }
                f.Tick();
            }
            double took = f.Clock.CurrentSeconds - at, left = f.Telemetry.AltitudeTerrain;
            string what = $"{world}, {engine}, fuel {fuel:0.00}: lit at {lit?.IgnitionHeight:0} m, enough {lit?.Enough}, said {lit?.BurnSeconds:0.0} s, took {took:0.0} s; ended {f.Active.Condition} at {left:0} m, fuel left {f.Active.Loadout.FuelKg:0} kg";
            output.WriteLine(what); Assert.True(lit is not null, what); if (!lit!.Enough) continue;
            enough++; Assert.True(f.Active.Condition == HullCondition.Intact && f.Vessel.Mode == VesselMode.Physics, what);
            Assert.True(left < 130 + .1 * lit.IgnitionHeight && Math.Abs(took - lit.BurnSeconds) < .5 + .1 * took, what);
        }
        Assert.InRange(enough, 4, 7);
    }
}
