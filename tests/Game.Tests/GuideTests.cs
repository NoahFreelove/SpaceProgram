using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Somebody who has never flown, and does only what the marks on the instruments say, a moment after they say it.</summary>
public class GuideTests(ITestOutputHelper output)
{
    private const int Late = 20;

    /// <summary>Follows the marks until there are none, or it is over. Nothing else is looked at. Returns the steps in the order they came.</summary>
    private List<GuideStep> Follow(FlightSession flight, Autopilot pilot, double minutes = 30)
    {
        var seen = new Queue<GuideCue?>(); var steps = new List<GuideStep>(); int silent = 0, pressed = 0; var advisor = new FlightAdvisor();
        for (int i = 0; i < minutes * 3000 && flight.Active.Condition != HullCondition.Destroyed && silent < 250; i++)
        {
            seen.Enqueue(flight.Guide); var cue = seen.Count > Late ? seen.Dequeue() : seen.Peek(); silent = cue is null ? silent + 1 : 0;
            if (cue is not null)
            {
                Assert.True(cue.Text.Length < 16, cue.Text); // or it runs out of the dial it is written on
                if (steps.Count == 0 || cue.Step != steps[^1])
                {
                    var t = flight.Telemetry; steps.Add(cue.Step);
                    output.WriteLine($"{flight.MissionSeconds,6:0} s {t.AltitudeTerrain,8:0} m {t.SurfaceSpeed,6:0} m/s, "
                        + $"{t.Orbit?.PeriapsisAltitude ?? 0,8:0} x {t.Orbit?.ApoapsisAltitude ?? 0,6:0} m: {cue.Text}");
                }
                pilot.Steer(cue.Direction); flight.Controls.Throttle = cue.Throttle;
                // One press, and a look at what it did before the next.
                if (cue.Step == GuideStep.Stage && i > pressed + 100) { flight.Stage(); pressed = i; }
            }
            // Two instruments that say different things are worse than none: a good descent is not shouted at.
            advisor.Update(flight, FlightSession.TickSeconds);
            if (cue is { Step: GuideStep.Settle, Throttle: < 1 } && flight.Telemetry is { ThrustNewtons: > 0, SurfaceSpeed: < 12, AltitudeTerrain: < 85 and > 2 } near)
            {
                Assert.DoesNotContain(advisor.Current, a => a.Kind is AdvisoryKind.BrakeNow or AdvisoryKind.GroundAhead);
                // Nor by the panel of somebody who has switched the marks off.
                Assert.True(flight.ComesDownWell || flight.Guide is not { Throttle: < 1 }, $"{near.AltitudeTerrain:0} m, {near.SurfaceSpeed:0.0} m/s: {flight.Landing}");
            }
            pilot.Tick(); if (flight.Vessel.Mode == VesselMode.Landed && flight.MissionSeconds > 60 && flight.Guide is null) break;
        }
        flight.Controls.Throttle = 0; pilot.Release(); return steps;
    }
    /// <summary>Of the craft being flown. What becomes of a dropped stage is its own affair.</summary>
    private static void Unharmed(FlightSession flight, List<FlightEvent> log) => Assert.DoesNotContain(log, e => e.Subject == flight.Active.VesselName
        && e.Kind is (FlightEventKind.PartFailed or FlightEventKind.StructuralFailure or FlightEventKind.Damaged));
    private static (FlightSession, Autopilot, List<FlightEvent>) Launch(string id)
    {
        var content = TestWorld.Content;
        var flight = new FlightSession(content, TestWorld.World, new PartCatalog(content).Build(content.Get<CraftDesign>("crafts", id)));
        var log = new List<FlightEvent>(); flight.EventRaised += log.Add; return (flight, new(flight), log);
    }

    [Theory] [InlineData("postcard")] [InlineData("perch")] [InlineData("mosquito")] [InlineData("first-light")] [InlineData("lunar-ferry")]
    public void TheMarksAloneLeadToOrbit(string id)
    {
        var (flight, pilot, log) = Launch(id); Assert.Null(flight.Guide); flight.Controls.Throttle = 1; flight.Stage(); double start = flight.Telemetry.TotalDeltaV;
        var steps = Follow(flight, pilot); var orbit = flight.Telemetry.Orbit;
        output.WriteLine($"{id}: {orbit?.PeriapsisAltitude:0} x {orbit?.ApoapsisAltitude:0} m, {flight.Telemetry.TotalDeltaV:0} of {start:0} m/s left, {pilot.MaxQ:0} Pa, {pilot.MaxStress:0.00} stress");
        Assert.NotNull(orbit); Assert.InRange(orbit.PeriapsisAltitude, 70000, 90000);
        Assert.InRange(orbit.ApoapsisAltitude, 70000, 130000); Assert.Null(flight.Guide);
        Assert.Equal(GuideStep.Climb, steps[0]); Assert.Equal(GuideStep.Cut, steps[^1]); Assert.InRange(steps.Count, 5, 9);
        Unharmed(flight, log);
    }

    [Theory] [InlineData("mosquito", 4)] [InlineData("lunar-ferry", 4)] [InlineData("omnibus", 4)] [InlineData("percheron", 1)] [InlineData("sandpiper", 1)]
    public void TheMarksAloneLeadSoftlyDownToLuna(string id, int sites)
    {
        var (there, flown, _) = Launch(id); Assert.True(flown.Ascend(97000) && flown.ToMoon("Luna"), string.Join('\n', flown.Journal)); string saved = there.Save();
        foreach (double longitude in new[] { 0.0, 75, 165, 250 }.Take(sites))
        {
            var flight = FlightSession.Load(TestWorld.Content, saved); var pilot = new Autopilot(flight);
            var log = new List<FlightEvent>(); flight.EventRaised += log.Add;
            double Ahead() { double d = Math.IEEERemainder(longitude - flight.Telemetry.LongitudeDegrees, 360); return d < 0 ? d + 360 : d; }
            Assert.True(pilot.Coast(() => Math.Abs(Ahead() - 60) < 2, 10)); Assert.Null(flight.Guide);
            Assert.True(pilot.Burn(SasMode.Retrograde, () => flight.Telemetry.Orbit!.PeriapsisAltitude < -20000)); flight.Controls.Sas = SasMode.Off;
            if (!flight.Active.GearDeployed) flight.ToggleGear(); double start = flight.Telemetry.TotalDeltaV; var steps = Follow(flight, pilot);
            output.WriteLine($"{id} at {longitude}: {flight.Telemetry.Situation}, {flight.Vessel.TouchdownSpeed:0.00} m/s, "
                + $"{start - flight.Telemetry.TotalDeltaV:0} m/s spent of {start:0}");
            Assert.Equal(FlightSituation.Landed, flight.Telemetry.Situation); Assert.InRange(flight.Vessel.TouchdownSpeed, .1, 2.5);
            // Said once, and it stays true: a weak engine used to be told to brake from 18 km up, again and again.
            Assert.Equal(GuideStep.Fall, steps[0]); Assert.Equal(GuideStep.Settle, steps[^1]); Assert.InRange(steps.Count, 3, 7);
            Unharmed(flight, log);
        }
    }
}
