using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>A craft that comes down on something other than the ground has landed all the same.</summary>
public sealed class RestingTests(ITestOutputHelper output)
{
    private static CraftLoadout Stock(string id) => new PartCatalog(TestWorld.Content).Build(PartCatalog.StockCrafts(TestWorld.Content).First(d => d.Id == id));

    /// <summary>Straight up and straight down again: the capsule comes to lie on the stage it dropped.</summary>
    private static FlightSession Fly(Action<FlightEvent>? listen = null)
    {
        var s = new FlightSession(TestWorld.Content, TestWorld.World, Stock("calling-card")); if (listen is not null) s.EventRaised += listen;
        s.Controls.Sas = SasMode.Course; s.Controls.CoursePitch = 90; s.Controls.Throttle = 1; s.Stage(); bool falling = false; long next = 0;
        for (int i = 0; i < 50 * 400; i++)
        {
            s.Tick(); if (s.Telemetry.AltitudeDatum > 1000) s.Controls.Throttle = 0;
            falling |= s.Telemetry.VerticalSpeed < -5;
            if (falling && s.Active.Loadout.RemainingStages.Count > 0 && s.Clock.TickCount >= next) { s.Stage(); next = s.Clock.TickCount + 100; }
            if (falling && s.Telemetry.SurfaceSpeed < .05 && s.Telemetry.AltitudeTerrain < 20) break;
        }
        return s;
    }

    [Fact]
    public void ACapsuleOnItsOwnStageHasLanded()
    {
        var heard = new List<FlightEvent>(); var s = Fly(heard.Add);
        for (int i = 0; i < 500; i++) s.Tick();
        foreach (var e in heard) output.WriteLine($"{e.Kind} {e.Subject}: {e.Message}");
        output.WriteLine($"{s.Vessel.Mode} {s.Telemetry.Situation} {s.MissionSeconds:N0} s, {s.Telemetry.AltitudeTerrain:N2} m up, {s.Telemetry.SurfaceSpeed:N4} m/s");
        foreach (var c in s.Crafts) output.WriteLine($"  {c.VesselName} {c.Vessel.Mode} debris {c.IsDebris}");
        Assert.True(s.Telemetry.AltitudeTerrain > 1, "This is about lying on something."); Assert.Equal(FlightSituation.Landed, s.Telemetry.Situation);
    }
}
