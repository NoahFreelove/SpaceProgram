using System;
using System.Collections.Generic;
using Engine.Sim;
using Game.Core.Flight;
using Game.Craft;
using Xunit;

namespace Game.Tests;

public class SpinTests
{
    private static FlightSession InOrbit(string id, List<FlightEvent> log)
    {
        var design = TestWorld.Content.Get<CraftDesign>("crafts", id);
        var f = new FlightSession(TestWorld.Content, TestWorld.World, CraftDesignTests.Catalog.Build(design), LaunchKind.Orbit);
        f.EventRaised += log.Add; f.Controls.Sas = SasMode.Off; f.Controls.Throttle = 1; f.Stage(); return f;
    }

    private static FlightSession Spinning(double pitch, double roll, List<FlightEvent> log)
    {
        // Loads act only on integrated craft, and a coasting one starts on rails, so burn for a tick first.
        var f = InOrbit("first-light", log); f.Tick(); f.Controls.Throttle = 0; Assert.Equal(VesselMode.Physics, f.Vessel.Mode);
        f.Controller.SetAttitude(f.Vessel, f.Vessel.Orientation, new(pitch, roll, 0)); return f;
    }

    // Held keys used to add spin for ever. Near 110 rad/s the attitude went to infinity and then NaN;
    // these craft and sticks got there within 900 to 2,300 ticks.
    [Theory]
    [InlineData("firefly", 0, 0)] [InlineData("firefly", 1, 1)] [InlineData("switchboard", 1, -1)]
    [InlineData("switchboard", 0, 0)] [InlineData("postcard", 1, 1)] [InlineData("postcard", 0, 0)]
    public void Holding_the_stick_over_cannot_spin_a_craft_up_without_limit(string id, int pitch, int yaw)
    {
        var f = InOrbit(id, []); f.Controls.Pitch = pitch; f.Controls.Yaw = yaw; f.Controls.Roll = 1;
        for (int i = 0; i < 4000; i++)
        {
            f.Tick(); double spin = f.Telemetry.AngularVelocityBody.Length;
            Assert.True(spin < 25, $"{spin:G4} rad/s at tick {i}");
        }
    }

    [Fact]
    public void A_long_craft_thrown_end_over_end_comes_apart()
    {
        var log = new List<FlightEvent>(); var f = Spinning(12, 0, log); f.Tick();
        Assert.Contains(log, e => e.Kind == FlightEventKind.StructuralFailure && e.Message.StartsWith("Spun apart", StringComparison.Ordinal));
        for (int i = 0; i < 500; i++) f.Tick();
        Assert.True(double.IsFinite(f.Telemetry.AngularVelocityBody.Length));
    }

    [Fact]
    public void A_brisk_roll_is_harmless()
    {
        var f = Spinning(0, 5, []);
        for (int i = 0; i < 200; i++) f.Tick();
        Assert.Equal(HullCondition.Intact, f.Active.Condition); Assert.InRange(f.Telemetry.AngularVelocityBody.Length, 4, 6);
    }
}
