using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

public class ClimbSurveyTemp(ITestOutputHelper output)
{
    [Theory, InlineData("Murk", "omnibus", 15769, 120000, 40000), InlineData("Murk", "percheron", 25769, 120000, 24000)]
    public void Traced(string b, string id, double from, double to, double most)
    {
        var content = TestWorld.Content; var world = TestWorld.World; var craft = new PartCatalog(content).Build(PartCatalog.StockCrafts(content).First(d => d.Id == id)); var flight = FlightSession.Begin(content, world, craft, new(world.Id, b, StartWay.Pad)).Session; var pilot = new Autopilot(flight);
        var body = flight.Vessel.Parent; var plan = new Climb(false, 0, new(from, to, most)); output.WriteLine($"no {b} {id} {plan}"); Climb.Trace = l => output.WriteLine("no  P " + l); output.WriteLine("no  P " + Climb.Fly(craft.Assembly, body, body.Atmosphere!.Value, flight.Telemetry.AltitudeDatum, 0, plan.Profile)); Climb.Trace = null;
        flight.EventRaised += e => { if (e.Subject == flight.Active.VesselName) output.WriteLine($"no  R    {flight.MissionSeconds:0} {e.Kind} {e.Message}"); };
        int n = 0; pilot.Watch = t => { if (n++ % 500 == 0) { double slip = Math.Acos(Math.Clamp(Engine.Core.Vec3d.Dot(t.Orientation.Rotate(Engine.Core.Vec3d.UnitY), t.SurfaceVelocity.Normalized()), -1, 1)) * 57.3, nose = Math.Asin(Engine.Core.Vec3d.Dot(t.Orientation.Rotate(Engine.Core.Vec3d.UnitY), t.Up)) * 57.3; output.WriteLine($"no  R {n / 50,5} h {t.AltitudeDatum,7:0} v {t.SurfaceSpeed,5:0} up {t.VerticalSpeed,5:0} apo {t.Orbit?.ApoapsisAltitude ?? 0,7:0} per {t.Orbit?.PeriapsisAltitude ?? 0,8:0} m {t.MassKg,6:0} F {t.ThrustNewtons / 1000,5:0} thr {flight.Controls.Throttle:0.00} q {t.DynamicPressure,6:0} nose {nose,3:0} drag {(t.DynamicPressure > 0 ? flight.Active.Loadout.Aero.ForwardArea * t.DynamicPressure / 1000 : 0),5:0.0} slip {slip:0.00} course {Math.Asin(Math.Clamp(t.VerticalSpeed / Math.Max(1, t.SurfaceSpeed), -1, 1)) * 57.2958:0.00} east {Engine.Core.Vec3d.Dot(t.SurfaceVelocity, t.East):0.00} north {Engine.Core.Vec3d.Dot(t.SurfaceVelocity, t.North):0.00} bal {Real(flight)} st {flight.Active.Loadout.RemainingStages.Count} dv {t.TotalDeltaV:0}"); } };
        output.WriteLine($"no {pilot.Climb(plan.Profile)}");
    }

    private static string Real(FlightSession f)
    {
        var a = f.Active.Loadout.Aero; double y = f.Vessel.CenterOfMass.Y, q = f.Telemetry.DynamicPressure, steer = q * a.ControlArea * Math.Abs(a.ControlHeight - y), mach = f.Telemetry.SurfaceSpeed / 340;
        foreach (var e in f.Active.Engines) if (!e.Part.Definition.IsSolid) steer += e.ThrustNewtons * Math.Abs(y - e.Position.Y) * .06; foreach (var part in f.Active.Loadout.Parts) if (part.Definition.Wheel is { } w) steer += w.TorqueNewtonMeters;
        return $"{steer / 1000:0}/{q * FlightSession.LiftRise(mach) * Math.Max(a.LiftSlopeX, a.LiftSlopeZ) * (a.LiftCenter.Y - y) / 1000:0}/{q * FlightSession.DragRise(mach) * a.CrossflowArea * (a.CrossflowCenter.Y - y) / 1000:0} com {y:0.0} lift {a.LiftCenter.Y:0.0}";
    }

    [Fact]
    public void Survey()
    {
        var content = TestWorld.Content; var world = TestWorld.World; var jobs = from b in new[] { "Terra", "Veil", "Murk", "Rust" } from d in PartCatalog.StockCrafts(content) select (b, d);
        var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 10 }, job =>
        {
            var craft = new PartCatalog(content).Build(job.d); var flight = FlightSession.Begin(content, world, craft, new(world.Id, job.b, StartWay.Pad)).Session; var pilot = new Autopilot(flight); string failed = "";
            flight.EventRaised += e => { if (failed == "" && e.Subject == flight.Active.VesselName && e.Kind is (FlightEventKind.PartFailed or FlightEventKind.StructuralFailure or FlightEventKind.Damaged)) failed = e.Message; };
            var clock = Stopwatch.StartNew(); var plan = Climb.Of(craft.Assembly, flight.Vessel.Parent, flight.Telemetry.AltitudeDatum, flight.Telemetry.LatitudeDegrees)!; double ms = clock.Elapsed.TotalMilliseconds;
            bool there = pilot.Climb(plan.Profile); var t = flight.Telemetry; string bad = there != plan.Reaches ? "WRONG" : there && Math.Abs(t.TotalDeltaV - plan.SpareDeltaV) > 150 ? "off  " : "     ";
            lines.Add($"{job.b,-6} {job.d.Id,-14} {(there ? "ORBIT" : "no   ")} spare {(there ? t.TotalDeltaV : 0),5:0}  paper {(plan.Reaches ? "ORBIT" : "no   ")} {plan.SpareDeltaV,6:0} {bad} start {plan.Profile.TurnStart,6:0} end {plan.Profile.TurnEnd,6:0} q {plan.Profile.MostPressure,6:0}/{pilot.MaxQ,6:0} stress {pilot.MaxStress:0.00} slender {craft.Slenderness,4:0.0} t {flight.MissionSeconds,5:0} plan {ms,4:0} ms {(plan.Lost ? "LOST " : "")}{plan.Burned?.Name} | {failed}");
        });
        foreach (string l in lines.OrderBy(l => l)) output.WriteLine(l);
    }
}
