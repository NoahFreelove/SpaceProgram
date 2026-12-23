using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>What the cockpit tells the pilot, checked against what the craft then does.</summary>
public class CockpitTests
{
    private static CraftLoadout Craft(string id) => CraftDesignTests.Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", id));
    private static (FlightSession Flight, Autopilot Pilot, List<FlightEvent> Log) Fly(string id, LaunchKind launch = LaunchKind.Pad)
    {
        var f = new FlightSession(TestWorld.Content, TestWorld.World, Craft(id), launch); var log = new List<FlightEvent>();
        f.EventRaised += log.Add; return (f, new(f), log);
    }
    private static List<Advisory> Warnings(FlightSession f) { var found = new List<Advisory>(); FlightAdvisor.Examine(f, found); return found; }
    private static bool Warns(FlightSession f, AdvisoryKind kind) => Warnings(f).Any(a => a.Kind == kind);

    // ---- staging ---------------------------------------------------------

    public static TheoryData<string> StockIds { get
    {
        var d = new TheoryData<string>(); foreach (var c in PartCatalog.StockCrafts(TestWorld.Content)) d.Add(c.Id); return d;
    } }

    [Theory, MemberData(nameof(StockIds))]
    public void StagesCountDownAndAgreeWithTheTelemetry(string id)
    {
        var (f, _, _) = Fly(id); var stages = f.Stages; int presses = f.Active.Loadout.RemainingStages.Count;
        Assert.Equal(presses + 1, stages.Count); Assert.Equal(Enumerable.Range(0, stages.Count).Reverse(), stages.Select(s => s.Index));
        Assert.Empty(stages[0].Steps); Assert.All(stages.Skip(1), s => Assert.NotEmpty(s.Steps));
        Assert.All(stages.Skip(1), s => Assert.NotEqual(StageCommand.None, s.Command));
        Assert.Equal(f.Telemetry.TotalDeltaV, stages.Sum(s => s.DeltaV), 6);
        // Everything is left behind once, or is what comes home.
        Assert.Equal(f.Active.Loadout.Parts.Count, stages.SelectMany(s => s.Parts).Select(p => p.Id).Distinct().Count());
        Assert.Equal(f.Active.Loadout.Parts.Count, stages.Sum(s => s.Parts.Count));
        foreach (var s in stages.Where(s => s.DeltaV > 0)) Assert.Equal(s.BurnSeconds, StageAnalysis.BurnSeconds([s], s.DeltaV), 6);
    }

    /// <summary>With the throttle shut nothing is seen of a lit engine, so a beginner presses again. That opened the parachute on the pad, or dropped the first stage there.</summary>
    [Theory, MemberData(nameof(StockIds))]
    public void ASecondPressOnThePadWaitsForTheThrottle(string id)
    {
        var (f, _, log) = Fly(id); Assert.True(f.Stage()); f.Tick(); if (f.Telemetry.ThrustNewtons > 0) return; int parts = f.Active.Loadout.Parts.Count, left = f.Active.Loadout.RemainingStages.Count; log.Clear();
        Assert.False(f.Stage()); Assert.Contains(log, e => e.Message.Contains("throttle")); Assert.Equal((parts, left), (f.Active.Loadout.Parts.Count, f.Active.Loadout.RemainingStages.Count)); Assert.True(f.Parachutes is not { Open: > 0 });
        f.Controls.Throttle = 1; f.Tick(); Assert.True(f.Stage());
    }

    [Theory, MemberData(nameof(StockIds))]
    public void ThePressDoesWhatTheStackSaid(string id)
    {
        var (f, _, log) = Fly(id, LaunchKind.Orbit); f.Controls.Throttle = 0;
        while (f.Active.Loadout.HasNextStage)
        {
            var before = f.Active.Loadout; var steps = f.Stages[1].Steps; log.Clear(); f.Stage(); f.Tick();
            bool Raised(FlightEventKind kind) => log.Any(e => e.Kind == kind);
            if (steps.Any(s => s.Act is StageAct.Separate or StageAct.ReleaseSide))
            {
                Assert.True(Raised(FlightEventKind.StageSeparated)); Assert.True(f.Active.Loadout.Parts.Count < before.Parts.Count);
            }
            if (steps.FirstOrDefault(s => s.Act == StageAct.Ignite) is { } lit)
                Assert.All(lit.Parts, p => Assert.Contains(f.Stages[0].Engines, e => e.Id == p.Id));
            if (steps.FirstOrDefault(s => s.Act == StageAct.OpenParachute) is { } silk)
                Assert.All(silk.Parts, p => Assert.NotEqual(PartPhase.Stowed, f.Active.Loadout.Status[f.Active.Loadout[p.Id].Index].Phase));
            if (f.Active.Condition == HullCondition.Destroyed) break;
        }
    }

    [Fact]
    public void FirstLightReadsLikeAFlightPlan()
    {
        var (f, _, _) = Fly("first-light"); var commands = f.Stages.Skip(1).Select(s => s.Command).ToArray();
        Assert.Equal(StageCommand.Ignition, commands[0]); Assert.Contains(StageCommand.Separate, commands);
        Assert.Equal(StageCommand.DeployParachutes, commands[^1]);
        Assert.Equal(0, f.Stages[0].DeltaV); Assert.True(f.Stages[1].DeltaV > 1000);
        f.Controls.Throttle = 1; f.Stage(); f.Tick(); Assert.True(f.Stages[0].DeltaV > 1000);
        Assert.Contains(f.Stages[0].Engines, e => e.Definition.Kind == PartKind.Engine);
    }

    [Fact]
    public void ACutBackEngineBurnsLongerForTheSameDeltaV()
    {
        var (f, _, _) = Fly("first-light"); f.Controls.Throttle = 1; f.Stage(); f.Tick();
        var engine = f.Stages[0].Engines.First(e => !e.Definition.IsSolid); double thrust = f.Telemetry.MaxThrustNewtons; var stage = f.Stages[0];
        Assert.True(f.SetThrustLimit(engine.Id, .5)); f.Tick(); 
        Assert.True(f.Telemetry.MaxThrustNewtons < thrust * .99 && f.Stages[0].BurnSeconds > stage.BurnSeconds * 1.1,
            $"{thrust} {f.Telemetry.MaxThrustNewtons} {stage.BurnSeconds} {f.Stages[0].BurnSeconds} {engine.Definition.Name}");
        string saved = f.Save(); var loaded = FlightSession.Load(TestWorld.Content, saved); Assert.Equal(saved, loaded.Save());
        Assert.True(f.SetThrustLimit(engine.Id, 0)); Assert.True(f.SetThrustLimit(engine.Id, 1)); f.Tick();
        Assert.Equal(thrust, f.Telemetry.MaxThrustNewtons, thrust * .01);
        Assert.False(f.SetThrustLimit(engine.Id, double.NaN));
    }

    // ---- warnings --------------------------------------------------------

    [Fact]
    public void AQuietPadHasNothingToComplainAbout()
    {
        foreach (var design in PartCatalog.StockCrafts(TestWorld.Content))
        {
            var (f, _, _) = Fly(design.Id); f.Tick(); Assert.True(Warnings(f).Count == 0, $"{design.Name}: {string.Join(", ", Warnings(f))}");
        }
    }

    [Fact]
    public void GoodAscentsRaiseNoAlarm()
    {
        foreach (string id in new[] { "first-light", "postcard", "switchboard" })
        {
            var (f, pilot, _) = Fly(id); var alarms = new HashSet<string>();
            pilot.Watch = _ => { foreach (var a in Warnings(f)) if (a.Level == AdvisoryLevel.Alert) alarms.Add($"{a.Title}: {a.Detail}"); };
            Assert.True(pilot.Ascend()); Assert.True(alarms.Count == 0, $"{id}: {string.Join("; ", alarms.Take(3))}");
        }
    }

    [Fact]
    public void TurningSidewaysAtSpeedIsWarnedAboutBeforeItBreaksAndExplainedAfter()
    {
        var (f, _, _) = Fly("lunar-ferry"); f.Controls.Throttle = 1; f.Stage(); bool warned = false; while (f.Telemetry.DynamicPressure < 14000) f.Tick();
        f.Controls.Sas = SasMode.Off; f.Controls.Yaw = 1;
        for (int i = 0; i < 1500 && f.Active.Condition == HullCondition.Intact; i++) { warned |= Warns(f, AdvisoryKind.Overstressed); f.Tick(); }
        Assert.NotEqual(HullCondition.Intact, f.Active.Condition); Assert.True(warned);
        var summary = FlightSummary.Of(f);
        Assert.True(summary.Cause?.Contains("airflow"), $"{summary.Cause} | {string.Join("; ", f.History.Troubles)}");
        Assert.NotNull(summary.Advice); Assert.NotEmpty(summary.Log);
    }

    [Fact]
    public void AdvicesSettleAndLingerInsteadOfFlickering()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); var advisor = new FlightAdvisor(); f.Controls.Throttle = 1;
        for (int i = 0; i < 50 * 2000 && f.Telemetry.StageFuelKg > 1e-3; i++) f.Tick();
        f.Tick();
        Assert.True(Warns(f, AdvisoryKind.Flameout) || Warns(f, AdvisoryKind.StageEmpty),
            $"{f.Telemetry.StageFuelKg} {string.Join(";", f.Stages.Select(x => (x.DeltaV, x.Engines.Count, x.Command)))}");
        advisor.Update(f, .1); Assert.Empty(advisor.Current);
        for (int i = 0; i < 5; i++) advisor.Update(f, .1);
        Assert.NotEmpty(advisor.Current); f.Stage(); f.Tick(); advisor.Update(f, .1); Assert.NotEmpty(advisor.Current);
        for (int i = 0; i < 20; i++) advisor.Update(f, .1); Assert.Empty(advisor.Current);
    }

    // ---- landing ---------------------------------------------------------

    /// <summary>Hanging over Luna, nose up, falling and sliding sideways over the ground.</summary>
    internal static FlightSession AboveLuna(double altitude, double down, double across = 0)
    {
        var world = TestWorld.World with { LaunchSites = [.. TestWorld.World.LaunchSites, new LaunchSite("sea", "Sea", "Luna", 5, 20)] };
        var f = new FlightSession(TestWorld.Content, world, TestWorld.Launcher(), LaunchKind.Orbit, siteId: "sea"); var body = f.Vessel.Parent;
        Vec3d up = f.Telemetry.Up, position = up * (body.SurfaceRadiusAt((body.Rotation?.ToBodyFixed(up, 0) ?? up).Normalized()) + altitude);
        Vec3d velocity = (body.Rotation?.SurfaceVelocityAt(position) ?? Vec3d.Zero) - up * down + f.Telemetry.East * across;
        f.Controller.SetRailsOrbit(f.Vessel, OrbitalMechanics.FromStateVectors(position, velocity, body.GravitationalParameter,
            f.Clock.CurrentSeconds));
        f.Tick(); return f;
    }

    [Theory]
    [InlineData("Luna", 300, 0, 5)] [InlineData("Luna", -200, 200, -60)] [InlineData("Anvil", 150, 0, 40)] [InlineData("Hush", 0, -300, -20)]
    public void TheGroundTurningUnderAFallIsCountedIn(string world, double east, double north, double latitude)
    {
        var sites = TestWorld.World with { LaunchSites = [new LaunchSite("sea", "Sea", world, latitude, 20)] };
        var f = new FlightSession(TestWorld.Content, sites, TestWorld.Launcher(), LaunchKind.Orbit, siteId: "sea"); var body = f.Vessel.Parent; var spin = body.Rotation!.Value;
        Vec3d up = f.Telemetry.Up, position = up * (body.SurfaceRadiusAt(spin.ToBodyFixed(up, f.Clock.CurrentSeconds).Normalized()) + 15000);
        Vec3d velocity = spin.SurfaceVelocityAt(position) + f.Telemetry.East * east + f.Telemetry.North * north - up * 20;
        f.Controller.SetRailsOrbit(f.Vessel, OrbitalMechanics.FromStateVectors(position, velocity, body.GravitationalParameter, f.Clock.CurrentSeconds)); f.Tick();
        var guess = f.Landing!; double due = f.Clock.CurrentSeconds + guess.SecondsToGround; Assert.True(guess.SecondsToGround > 100); Vec3d site = default;
        while (f.Vessel.Mode != VesselMode.Landed && f.Active.Condition != HullCondition.Destroyed) { site = spin.ToBodyFixed(f.Telemetry.Position, f.Clock.CurrentSeconds).Normalized(); f.Tick(); }
        Assert.InRange((site - guess.SiteDirection).Length * body.Radius, 0, 60); Assert.InRange(f.Clock.CurrentSeconds, due - .5, due + .5);
    }

    [Fact]
    public void ThePredictedImpactIsWhereTheCraftHits()
    {
        var f = AboveLuna(3000, 20, 40); Assert.NotNull(f.Landing); var guess = f.Landing!;
        double due = f.Clock.CurrentSeconds + guess.SecondsToGround, speed = 0;
        for (int i = 0; i < 50 * 200 && f.Active.Condition != HullCondition.Destroyed && f.Vessel.Mode != VesselMode.Landed; i++)
        {
            speed = f.Telemetry.SurfaceSpeed; f.Tick();
        }
        Assert.Equal(due, f.Clock.CurrentSeconds, .5); Assert.InRange(speed / guess.ImpactSpeed, .97, 1.03);
    }

    [Fact]
    public void BurningAtTheMarkStopsJustAboveTheGround()
    {
        var f = AboveLuna(6000, 60, 5); double lowest = double.MaxValue; bool lit = false;
        f.Controls.Frame = SpeedFrame.Surface; f.Controls.Sas = SasMode.Retrograde;
        for (int i = 0; i < 50 * 300 && f.Telemetry.VerticalSpeed < -2 && f.Active.Condition == HullCondition.Intact; i++)
        {
            if (!lit && f.Landing!.Burn is { SecondsToIgnition: <= .05 }) { lit = true; f.Controls.Throttle = 1; }
            f.Tick(); lowest = Math.Min(lowest, f.Telemetry.AltitudeTerrain);
        }
        Assert.True(lit); Assert.Equal(HullCondition.Intact, f.Active.Condition); Assert.InRange(lowest, 0, 120);
    }

    [Fact]
    public void NothingIsPredictedOnTheWayUpOrInOrbit()
    { var f = TestWorld.Flight(LaunchKind.Orbit); f.Tick(); Assert.Null(f.Landing); var (pad, _, _) = Fly("first-light"); Assert.Null(pad.Landing); }

    // ---- devices ---------------------------------------------------------

    [Fact]
    public void ParachutesCanBePackedAgainAndCutLoose()
    {
        var (f, pilot, _) = Fly("firefly");
        string chute = f.Active.Loadout.Parts.First(p => p.Definition.Parachute is not null).Id;
        PartPhase Phase() => f.Active.Loadout.Status[f.Active.Loadout[chute].Index].Phase;
        Assert.False(f.CutParachute(chute)); Assert.Equal(1, f.DeployParachutes()); Assert.Equal(PartPhase.Armed, Phase());
        Assert.Equal(0, f.DeployParachutes());
        Assert.True(f.CutParachute(chute)); Assert.Equal(PartPhase.Stowed, Phase());
        pilot.Loft(); while (f.Telemetry.Chutes != ChuteSafety.Safe || f.Telemetry.AltitudeTerrain > 2400) pilot.Tick();
        Assert.NotNull(f.Parachutes); Assert.True(f.Telemetry.SurfaceSpeed < f.Parachutes!.SafeSpeed);
        Assert.True(Warns(f, AdvisoryKind.ParachutesPacked),
            $"{f.Parachutes} {f.Telemetry.AltitudeTerrain} {f.Telemetry.VerticalSpeed} {string.Join(";", Warnings(f))}");
        f.DeployParachutes(); for (int i = 0; i < 100; i++) f.Tick();
        Assert.Equal(PartPhase.Reefed, Phase()); Assert.False(Warns(f, AdvisoryKind.ParachutesPacked));
        Assert.True(f.CutParachute(chute)); Assert.Equal(PartPhase.Spent, Phase()); f.Tick();
        Assert.Equal(ChuteSafety.None, f.Telemetry.Chutes);
    }

    [Fact]
    public void OnlyWhatTheCraftHasCanBeSwitched()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); f.Controls.Rcs = false; f.ToggleThrusters();
        Assert.False(f.Controls.Rcs); f.ToggleLights(); Assert.False(f.Controls.Lights);
        Assert.False(f.TogglePanel("nonsense"));
        var (letter, _, _) = Fly("long-letter", LaunchKind.Orbit);
        var panel = letter.Active.Loadout.Parts.FirstOrDefault(p => p.Definition.Solar is { Deployable: true });
        if (panel is not null)
        {
            Assert.True(letter.TogglePanel(panel.Id));
            Assert.Equal(PartPhase.Deployed, letter.Active.Loadout.Status[panel.Index].Phase);
            Assert.True(letter.TogglePanel(panel.Id));
        }
    }

    // ---- history ---------------------------------------------------------

    [Fact]
    public void TheHistorySurvivesASaveAndTellsTheStory()
    {
        var (f, pilot, _) = Fly("firefly"); pilot.Loft(); string saved = f.Save();
        var copy = FlightSession.Load(TestWorld.Content, saved); Assert.Equal(saved, copy.Save());
        Assert.Equal(f.History.Stats.MaxAltitude, copy.History.Stats.MaxAltitude); Assert.Equal(f.History.Log, copy.History.Log);
        Assert.True(pilot.Descend()); for (int i = 0; i < 100; i++) f.Tick(); var s = FlightSummary.Of(f);
        Assert.Contains(s.Ending, new[] { FlightEnding.Landed, FlightEnding.Splashed }); Assert.Null(s.Cause);
        Assert.Equal(pilot.MaxAltitude, s.Stats.MaxAltitude, 1.0); Assert.Contains(f.Home.Name, s.Title);
        Assert.Null(f.RecoveryProblem(f.Active));
        var records = new FlightRecords(); Assert.Empty(records.Enter(s)); Assert.Empty(records.Enter(s));
        Assert.Equal(s.Stats.MaxAltitude, records.Best[FlightRecordKind.Altitude]);
    }

    [Fact]
    public void AFlightSavedBeforeTheHistoryExistedStillLoads()
    {
        var f = TestWorld.Flight(); var old = System.Text.Json.Nodes.JsonNode.Parse(f.Save())!.AsObject(); old["version"] = 2; old.Remove("history");
        var loaded = FlightSession.Load(TestWorld.Content, old.ToJsonString()); loaded.Tick(); Assert.Empty(loaded.History.Troubles);
    }

    [Fact]
    public void APackedParachuteIsNamedAsTheCause()
    {
        var (f, pilot, _) = Fly("firefly"); pilot.Loft(); f.Controls.Frame = SpeedFrame.Surface; f.Controls.Sas = SasMode.Retrograde;
        while (f.Active.Condition != HullCondition.Destroyed && f.Vessel.Mode != VesselMode.Landed) pilot.Tick();
        var s = FlightSummary.Of(f); Assert.Equal(FlightEnding.Lost, s.Ending); Assert.True(s.Cause?.Contains("still packed"), $"{s.Cause}");
    }

    [Fact]
    public void ControlPassesBetweenCraft()
    {
        var f = TestWorld.Flight(LaunchKind.Orbit); Assert.False(f.SwitchCraft(1)); Assert.NotNull(f.RecoveryProblem(f.Active)); Assert.Single(f.Flyable);
    }

    // ---- lessons ---------------------------------------------------------

    private static string? Lesson(FlightCoach coach, FlightSession f) { coach.Update(f, false); return coach.Current?.Id; }

    [Fact]
    public void TheCoachWalksAStockRocketThroughIgnitionAndHome()
    {
        var (f, pilot, _) = Fly("first-light"); var learned = new List<string>();
        var coach = new FlightCoach(TestWorld.Content, learned); f.EventRaised += coach.On;
        Assert.Equal("throttle", Lesson(coach, f)); f.Controls.Throttle = 1; f.Tick();
        Assert.Equal("ignition", Lesson(coach, f)); f.Stage(); f.Tick(); Lesson(coach, f);
        Assert.Contains("ignition", learned);
        Assert.True(pilot.Ascend()); var shown = new HashSet<string>(); int tick = 0;
        pilot.Watch = _ => { if (tick++ % 5 == 0 && Lesson(coach, f) is { } id) shown.Add(id); };
        Assert.True(pilot.Burn(SasMode.Retrograde, () => f.Telemetry.Orbit is { PeriapsisAltitude: < 28000 }));
        for (int i = 0; i < 50 * 60 && !shown.Contains("drop-stages"); i++) pilot.Tick();
        Assert.Contains("drop-stages", shown);
        while (StageAnalysis.CommandOf(StageAnalysis.NextSteps(f.Active.Loadout)) != StageCommand.DeployParachutes) { f.Stage(); pilot.Tick(); }
        f.Controls.Sas = SasMode.Retrograde; f.Controls.Frame = SpeedFrame.Surface;
        while (f.Active.Condition != HullCondition.Destroyed && !shown.Contains("parachute"))
        {
            f.RequestedWarp = f.Telemetry.AltitudeDatum > 75000 ? 50 : 1; pilot.Tick();
        }
        Assert.Contains("parachute", shown); Assert.True(pilot.Descend()); Lesson(coach, f); Assert.Contains("parachute", learned); Assert.Null(coach.Current);
    }

    [Fact]
    public void LightingTheEnginesBeforeOpeningTheThrottleIsFine()
    {
        var (f, _, _) = Fly("first-light"); var learned = new List<string>(); var coach = new FlightCoach(TestWorld.Content, learned); Lesson(coach, f);
        f.Stage(); f.Tick(); Assert.Equal("throttle", Lesson(coach, f)); f.Controls.Throttle = 1; f.Tick(); Lesson(coach, f);
        Assert.Superset(new HashSet<string> { "throttle", "ignition" }, learned.ToHashSet());
    }

    /// <summary>Somebody who has never flown anything does what the coach says and nothing else.</summary>
    [Theory, InlineData("shuttlecock", "throttle ignition parachute"), InlineData("firefly", "ignition stage parachute-wait parachute")]
    public void WhoeverDoesOnlyWhatTheCoachSaysGetsTheFirstRocketsHome(string craft, string lessons)
    {
        var (f, _, _) = Fly(craft); var coach = new FlightCoach(TestWorld.Content, []); f.EventRaised += coach.On; var heard = new List<string>();
        for (int i = 0; i < 50 * 900 && !(f.Vessel.Mode == VesselMode.Landed && heard.Contains("parachute")); i++)
        {
            string? now = Lesson(coach, f); if (now is not null && !heard.Contains(now)) heard.Add(now);
            // Two seconds to read it, then the key it names. A lesson that names none here is not one for this rocket.
            if (now is not null && i % 100 == 99)
                switch (now)
                {
                    case "throttle": f.Controls.Throttle = 1; break;
                    case "ignition" or "stage": f.Stage(); break;
                    case "parachute": f.DeployParachutes(); break;
                    default: Assert.Equal("parachute-wait", now); break;
                }
            f.Tick();
        }
        Assert.Equal(lessons.Split(' '), heard); Assert.Equal(HullCondition.Intact, f.Active.Condition); Assert.Equal(VesselMode.Landed, f.Vessel.Mode);
        Assert.InRange(f.History.Stats.LastTouchdownSpeed, .5, 8);
    }

    /// <summary>With the throttle still open, a rocket that had done exactly what it was built for was warned about it all the way to the ground.</summary>
    [Fact]
    public void ComingDownUnderAParachuteWithDryTanksIsNoCauseForAlarm()
    {
        var (f, _, _) = Fly("shuttlecock"); f.Controls.Throttle = 1; f.Stage(); while (f.Telemetry.StageFuelKg > 0) f.Tick(); f.Tick(); Assert.True(Warns(f, AdvisoryKind.OutOfPropellant));
        while (f.Vessel.Mode != VesselMode.Landed)
        {
            f.Tick(); if (f.Telemetry is { VerticalSpeed: < -20, AltitudeTerrain: < 2000 }) f.DeployParachutes();
            if (f.Telemetry.VerticalSpeed < -1) Assert.False(Warns(f, AdvisoryKind.OutOfPropellant));
        }
        for (int i = 0; i < 50; i++) f.Tick(); Assert.Empty(Warnings(f));
    }

    [Fact]
    public void TheCoachPointsAtAnInstrumentOnceThereIsTimeToUseIt()
    {
        var (f, _, _) = Fly("firefly"); var learned = new List<string>(); var coach = new FlightCoach(TestWorld.Content, learned) { Measurable = true }; f.EventRaised += coach.On;
        Assert.Equal("ignition", Lesson(coach, f)); f.Stage(); for (int i = 0; i < 100; i++) f.Tick(); Assert.Null(Lesson(coach, f));
        while (f.Telemetry.ThrustNewtons > 0) f.Tick(); f.Stage(); f.Tick(); while (f.Telemetry.ThrustNewtons > 0) f.Tick();
        Assert.Equal("measure", Lesson(coach, f)); Assert.True(f.CollectScience("thermometer")); f.Tick(); Lesson(coach, f); Assert.Contains("measure", learned);
    }

    // ---- light pieces under a canopy ------------------------------------

    /// <summary>Opening Firefly's parachute at 1,100 m/s tears it apart; the shreds used to end up faster than light.</summary>
    [Fact]
    public void ScrapsWithAnOpenParachuteDoNotRunAway()
    {
        var (f, _, log) = Fly("firefly"); f.Stage(); f.Controls.Throttle = 1; double fastest = 0; bool rising = true;
        for (int i = 0; i < 26000 && f.Active.Condition != HullCondition.Destroyed; i++)
        {
            // A shallow climb brings it back into thick air fast and flat.
            var t = f.Telemetry; rising &= i < 100 || t.VerticalSpeed > 0;
            double rad = Math.Max(2, 90 - 88 * Math.Pow(Math.Max(0, t.AltitudeDatum - 800) / 45000, .55)) * Math.PI / 180;
            Vec3d nose = t.Orientation.Conjugate().Rotate(t.Up * Math.Sin(rad) + t.East * Math.Cos(rad)), w = t.AngularVelocityBody;
            if (rising && t.AltitudeTerrain > 60)
            {
                f.Controls.Pitch = Math.Clamp(nose.Z * 4 - w.X * 6, -1, 1); f.Controls.Yaw = Math.Clamp(-nose.X * 4 - w.Z * 6, -1, 1);
            }
            if (rising && t.StageFuelKg < 1e-6 && f.Active.Loadout.HasNextStage) f.Stage();
            f.Tick();
            foreach (var craft in f.Crafts)
                if (f.VesselOf(craft) is { Mode: VesselMode.Physics } v)
                    fastest = Math.Max(fastest, v.ParentRelativeState(f.Clock.CurrentSeconds).Velocity.Length);
        }
        Assert.InRange(fastest, 100, 3000); Assert.Contains(log, e => e.Kind == FlightEventKind.StructuralFailure);
        Assert.All(log.Where(e => e.Kind == FlightEventKind.ChuteTorn), e => Assert.InRange(e.Magnitude, 0, 3000));
    }

    [Fact]
    public void UsedUpStagesAreSkipped()
    {
        var (f, _, log) = Fly("first-light", LaunchKind.Orbit);
        while (StageAnalysis.CommandOf(StageAnalysis.NextSteps(f.Active.Loadout)) != StageCommand.DeployParachutes) { f.Stage(); f.Tick(); }
        Assert.Equal(2, f.Stages.Count); f.DeployParachutes(); f.Tick();
        Assert.Single(f.Stages); log.Clear(); Assert.False(f.Stage()); Assert.DoesNotContain(log, e => e.Kind == FlightEventKind.StageActivated);
    }

    // ---- picking parts with the pointer ----------------------------------

    [Theory, MemberData(nameof(StockIds))]
    public void APartIsFoundWhereItIs(string id)
    {
        var craft = Craft(id); int found = 0;
        foreach (var part in craft.Parts)
        {
            // From far outside, straight at the middle: only something in front may be found instead.
            Vec3d middle = CraftPicker.Middle(craft, part), side = new Vec3d(middle.X, 0, middle.Z).Length > .2
                ? new Vec3d(middle.X, 0, middle.Z).Normalized() : Vec3d.UnitZ;
            var hit = CraftPicker.Pick(craft, middle + side * 50, -side); Assert.NotNull(hit); if (hit.Id == part.Id) found++;
        }
        Assert.True(found >= craft.Parts.Count * .6, $"{found} of {craft.Parts.Count}");
        Assert.Null(CraftPicker.Pick(craft, new(0, 0, 50), Vec3d.UnitX)); Assert.Null(CraftPicker.Pick(craft, new(0, 0, 50), Vec3d.UnitZ));
    }

    [Fact]
    public void OutlinesEncloseThePart()
    {
        var craft = Craft("first-light"); var rim = new List<Vec3d>();
        foreach (var part in craft.Parts)
        {
            CraftPicker.Rim(craft, part, rim);
            var flat = rim.Select(p => new System.Numerics.Vector2((float)p.X, (float)p.Y)).ToList();
            var hull = CraftPicker.Hull(flat); Assert.True(hull.Length >= 4);
            var m = CraftPicker.Middle(craft, part); double area = 0; bool inside = true;
            for (int i = 0; i < hull.Length; i++)
            {
                var a = hull[i]; var b = hull[(i + 1) % hull.Length]; area += a.X * b.Y - b.X * a.Y;
                inside &= (b.X - a.X) * (m.Y - a.Y) - (b.Y - a.Y) * (m.X - a.X) >= 0;
            }
            Assert.True(area > 0); Assert.True(inside);
        }
    }

    // ---- spinning, landing gear and news ---------------------------------

    [Fact]
    public void TheFerryStandsOnItsLegsAndNotOnItsEngine()
    {
        var (f, _, _) = Fly("lunar-ferry", LaunchKind.Orbit); while (f.Active.Loadout.RemainingStages.Count > 2) { f.Stage(); f.Tick(); }
        var craft = f.Active.Loadout;
        double feet = craft.ContactPoints(true).Min(p => p.Y), bell = craft.Parts.First(p => p.Definition.HasEngine).Pose.Position.Y;
        Assert.True(feet < bell - .1, $"feet at {feet:0.00}, bell at {bell:0.00}");
    }

    [Fact]
    public void ASpinIsAnnouncedBeforeItTearsTheCraftApartAndExplainedAfterwards()
    {
        // Loads act only on integrated craft, and a coasting one starts on rails, so burn for a tick first.
        var (f, _, log) = Fly("lunar-ferry", LaunchKind.Orbit); f.Stage(); f.Controls.Sas = SasMode.Off;
        f.Controls.Throttle = 1; f.Tick(); f.Controls.Throttle = 0;
        Assert.Equal(VesselMode.Physics, f.Vessel.Mode); bool warned = false;
        for (int i = 0; i < 400; i++)
        {
            // Pushed by hand: the controls alone let go long before this.
            f.Controller.SetAttitude(f.Vessel, f.Telemetry.Orientation, Vec3d.UnitX * (.02 * i)); f.Tick();
            if (log.Any(e => e.Kind == FlightEventKind.StructuralFailure)) break;
            warned |= Warns(f, AdvisoryKind.Spinning);
        }
        Assert.Contains(log, e => e.Kind == FlightEventKind.StructuralFailure && e.Message.StartsWith("Spun apart")); Assert.True(warned);
        var (cause, advice) = FlightSummary.Explain(f.History); Assert.Contains("turning once every", cause); Assert.Contains("SAS", advice);
    }

    /// <summary>With SAS merely holding, a sounding rocket falls tail first until the air flips it over.
    /// It says so in time to act, and a craft this small lives through it.</summary>
    [Theory] [InlineData(SasMode.Hold, true)] [InlineData(SasMode.Prograde, false)] [InlineData(SasMode.Retrograde, false)]
    public void FallingTheWrongWayRoundWarnsInTime(SasMode sas, bool flips)
    {
        var (f, pilot, _) = Fly("firefly"); pilot.Loft(); f.Controls.Frame = SpeedFrame.Surface; f.Controls.Sas = sas;
        double warned = double.NaN, flipped = double.NaN;
        while (f.Telemetry.AltitudeDatum > 8000)
        {
            f.Tick(); var t = f.Telemetry;
            if (double.IsNaN(warned) && Warns(f, AdvisoryKind.Unstable)) warned = f.MissionSeconds;
            if (double.IsNaN(flipped) && t.AngularVelocityBody.Length > 2) flipped = f.MissionSeconds;
        }
        Assert.Empty(f.History.Troubles); Assert.Equal(flips, !double.IsNaN(flipped)); Assert.Equal(flips, !double.IsNaN(warned));
        if (flips) Assert.True(flipped - warned > 8, $"{flipped - warned:0.0} s");
    }

    [Fact]
    public void HeadlinesAreLoggedWithoutTheirEventId()
    {
        var f = TestWorld.Flight();
        f.Raise(FlightEventKind.WorldEvent, "stray-1-strike", "Observers report a flash on Luna.");
        Assert.Equal("Observers report a flash on Luna.", f.History.Log[^1].Text);
    }

    [Fact]
    public void AParachuteArmedTooEarlyWarnsBeforeItOpens()
    {
        var (f, _, _) = Fly("first-light", LaunchKind.Orbit); while (f.Active.Loadout.RemainingStages.Count > 1) { f.Stage(); f.Tick(); }
        var body = f.Vessel.Parent; double top = body.Radius + 74000, low = body.Radius - 300000, a = (top + low) / 2;
        f.RequestedWarp = 5; for (int i = 0; i < 500 && f.Vessel.Mode != VesselMode.Rails; i++) f.Tick();
        f.Controller.SetRailsOrbit(f.Vessel, new(a, (top - low) / (top + low), 0, 0, 0, Math.PI, f.Clock.CurrentSeconds,
            body.GravitationalParameter));
        f.RequestedWarp = 1; f.DeployParachutes(); bool warned = false;
        while (f.Telemetry.AltitudeDatum > 1000 && f.Parachutes is { Open: 0, Packed: > 0 })
        {
            f.Tick(); warned |= f.Telemetry.Chutes == ChuteSafety.Waiting && Warns(f, AdvisoryKind.ParachuteUnsafe);
        }
        Assert.True(warned);
    }

    [Fact]
    public void LitterIsNotAnnouncedAndOtherCraftAreNamed()
    {
        var (f, _, log) = Fly("lunar-ferry", LaunchKind.Orbit); f.Stage(); f.Stage(); f.Tick(); var debris = f.Crafts.First(c => c.IsDebris);
        FlightEvent About(string subject) => new(FlightEventKind.Touchdown, 0, subject, "Touchdown at 3.0 m/s", 3);
        Assert.Null(f.Announcement(About(debris.VesselName))); Assert.Equal("Touchdown at 3.0 m/s", f.Announcement(About(f.Active.VesselName)));
        debris.IsDebris = false; Assert.Equal($"{debris.VesselName}: Touchdown at 3.0 m/s", f.Announcement(About(debris.VesselName)));
        Assert.Equal("A flash on Luna.", f.Announcement(new(FlightEventKind.WorldEvent, 0, "stray-1", "A flash on Luna.")));
    }
}
