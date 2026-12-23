using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

public class FlightRulesTests
{
    private static PartCatalog Catalog => CraftDesignTests.Catalog;
    private static CraftDesign Stock(string id) => TestWorld.Content.Get<CraftDesign>("crafts", id);
    private static CraftLoadout Build(params DesignPart[] parts) => Catalog.Build(new("test", "Test", parts));
    private static (FlightSession Flight, List<FlightEvent> Log) Fly(CraftLoadout craft, LaunchKind launch = LaunchKind.Pad, WorldDefinition? world = null)
    { var f = new FlightSession(TestWorld.Content, world ?? TestWorld.World, craft, launch); var log = new List<FlightEvent>(); f.EventRaised += log.Add; return (f, log); }
    private static bool Has(List<FlightEvent> log, FlightEventKind kind) => log.Any(e => e.Kind == kind);

    // ---- pad -----------------------------------------------------------

    [Fact]
    public void ThrustBelowWeightBurnsFuelOnThePadUntilTheCraftIsLightEnough()
    {
        // 12 kN under about 2.9 t: it cannot lift until most of the fuel has gone.
        var (f, log) = Fly(Build(new("pod", "probe-S"), new("neck", "adapter-S-M", "pod"), new("back", "adapter-M-S", "neck"), new("t", "tank-S", "back"), new("n", "adapter-S-XS", "t"), new("e", "starter-XS", "n")));
        f.Stage(); f.Controls.Throttle = 1; double fuel = f.Telemetry.FuelKg, height = f.Telemetry.AltitudeTerrain;
        for (int i = 0; i < 3000; i++) f.Tick();
        Assert.Equal(FlightSituation.Prelaunch, f.Telemetry.Situation); Assert.True(f.Telemetry.FuelKg < fuel - 200); Assert.InRange(f.Telemetry.AltitudeTerrain, height - .5, height + .5);
        Assert.True(Has(log, FlightEventKind.Ignition)); Assert.False(Has(log, FlightEventKind.Liftoff)); Assert.True(f.Telemetry.ThrustNewtons > 0);
        for (int i = 0; i < 30000 && !Has(log, FlightEventKind.Liftoff); i++) f.Tick();
        Assert.Contains(log, e => e.Kind == FlightEventKind.Liftoff && e.Message.Contains("Clamps"));
        Assert.True(f.Telemetry.ThrustToWeight > 1);
    }

    [Fact]
    public void NothingHappensOnThePadUntilTheFirstStageFires()
    {
        var (f, _) = Fly(Catalog.Build(Stock("first-light"))); f.Controls.Throttle = 1;
        for (int i = 0; i < 100; i++) f.Tick();
        Assert.Equal(0, f.Telemetry.ThrustNewtons); Assert.Equal(f.Telemetry.FuelCapacityKg, f.Telemetry.FuelKg);
        Assert.True(f.Stage()); f.Tick(); Assert.True(f.Telemetry.ThrustNewtons > 0);
    }

    // ---- air -----------------------------------------------------------

    private static double WorstAngle(bool fins)
    {
        var design = Stock("firefly"); if (!fins) design = design with { Parts = design.Parts.Where(p => !p.Part.StartsWith("fin")).ToArray() };
        var (f, _) = Fly(Catalog.Build(design)); f.Controls.Sas = SasMode.Off; f.Stage(); double worst = 0;
        for (int i = 0; i < 1400; i++) { if (i is > 50 and < 60) f.Controls.Yaw = 1; else f.Controls.Yaw = 0; f.Tick(); if (f.Telemetry.SurfaceSpeed > 50) worst = Math.Max(worst, f.Telemetry.AngleOfAttackDegrees); }
        return worst;
    }

    [Fact]
    public void FinsKeepARocketPointyEndFirstAndWithoutThemItSwapsEnds()
    {
        Assert.InRange(WorstAngle(fins: true), 0, 15);
        Assert.True(WorstAngle(fins: false) > 60);
    }

    [Theory]
    [InlineData("first-light")] [InlineData("postcard")] [InlineData("switchboard")] [InlineData("charabanc")] [InlineData("lunar-ferry")] [InlineData("long-letter")] [InlineData("dray-horse")]
    public void TippingOverALittleAndHoldingProgradeAtFullThrottleIsForgiven(string id)
    {
        var (f, log) = Fly(Catalog.Build(Stock(id))); f.Stage(); f.Controls.Throttle = 1; bool tipped = false;
        while (f.Telemetry.AltitudeDatum < 30000 && f.Telemetry.TimeSeconds < 300)
        {
            f.Controls.Yaw = !tipped && f.Telemetry.SurfaceSpeed > 60 ? -.4 : 0; tipped |= f.Telemetry.PitchDegrees < 82;
            if (tipped) f.Controls.Sas = SasMode.Prograde; if (f.Telemetry.StageFuelKg < 1e-6) f.Stage(); f.Tick();
            if (f.Telemetry.DynamicPressure > 8000) Assert.True(f.Telemetry.AngleOfAttackDegrees < 15, $"{f.Telemetry.AngleOfAttackDegrees} degrees at {f.Telemetry.TimeSeconds} s");
        }
        Assert.Equal(HullCondition.Intact, f.Active.Condition); Assert.True(f.Telemetry.AltitudeDatum >= 30000); Assert.False(Has(log, FlightEventKind.Overstressed));
    }

    [Fact]
    public void FlyingSidewaysAtSpeedBreaksALongRocket()
    {
        // As delivered its fins keep it straight whatever the stick says, so they stay at home.
        var ferry = Stock("lunar-ferry"); ferry = ferry with { Parts = ferry.Parts.Where(p => !p.Part.StartsWith("fin-", StringComparison.Ordinal)).ToArray() };
        var (f, log) = Fly(Catalog.Build(ferry)); f.Stage(); f.Controls.Throttle = 1;
        while (f.Telemetry.DynamicPressure < 14000) f.Tick();
        Assert.Equal(HullCondition.Intact, f.Active.Condition); int pieces = f.Crafts.Count;
        f.Controls.Sas = SasMode.Off; for (int i = 0; i < 1500 && !Has(log, FlightEventKind.StructuralFailure); i++) { f.Controls.Yaw = 1; f.Tick(); }
        Assert.True(log.FindIndex(e => e.Kind == FlightEventKind.Overstressed) is >= 0 and var warned && warned < log.FindIndex(e => e.Kind == FlightEventKind.StructuralFailure)); Assert.True(f.Crafts.Count > pieces); Assert.True(f.Active.Loadout.HasCommand);
    }

    [Fact]
    public void AMainCanopyOpenedTooFastTearsAndADrogueDoesNot()
    {
        foreach (var (chute, torn) in new[] { ("chute-S", true), ("drogue-S", false) })
        {
            var (f, log) = Fly(Build(new("pod", "command-S"), new("chute", chute, "pod", DesignSocket.Top), new("t", "tank-S-long", "pod"), new("e", "heavy-S", "t"))); f.Stage(); f.Controls.Throttle = 1;
            while (f.Telemetry.DynamicPressure < 45000) f.Tick();
            Assert.Equal(torn ? ChuteSafety.Unsafe : ChuteSafety.Safe, f.Telemetry.Chutes); Assert.True(f.Deploy("chute"));
            for (int i = 0; i < 100; i++) f.Tick();
            Assert.Equal(torn, Has(log, FlightEventKind.ChuteTorn)); Assert.Equal(torn, f.Active.Loadout.Status[f.Active.Loadout["chute"].Index].Phase == PartPhase.Lost);
        }
    }

    [Fact]
    public void WarpInTheAirIsHeldAndExplained()
    {
        var (f, log) = Fly(Catalog.Build(Stock("firefly"))); f.Stage(); for (int i = 0; i < 200; i++) f.Tick();
        f.RequestedWarp = 1000; f.Tick();
        Assert.Equal(FlightSession.PhysicsWarpLimit, f.RequestedWarp); Assert.InRange(f.AppliedWarp, 1, FlightSession.PhysicsWarpLimit);
        Assert.Contains(log, e => e.Kind == FlightEventKind.WarpLimited && e.Message.Contains("engines"));
    }

    // ---- heat ----------------------------------------------------------

    [Fact]
    public void AShieldBringsACapsuleHomeAndGoingWithoutDoesNot()
    {
        var design = Stock("first-light"); var bare = design with { Parts = design.Parts.Where(p => p.Id != "shield").Select(p => p.Id == "split" ? p with { Parent = "pod" } : p).ToArray() };
        foreach (var (craft, survives) in new[] { (design, true), (bare, false) })
        {
            var (f, log) = Fly(Catalog.Build(craft)); var pilot = new Autopilot(f); Assert.True(pilot.Ascend());
            Assert.Equal(survives, pilot.Return());
            Assert.Equal(survives ? HullCondition.Intact : HullCondition.Destroyed, f.Active.Condition); Assert.Equal(!survives, Has(log, FlightEventKind.Overheating));
            if (!survives) continue;
            Assert.InRange(f.Telemetry.AblatorKg, 1, f.Telemetry.AblatorCapacityKg - 1); Assert.InRange(log.Last(e => e.Kind == FlightEventKind.Touchdown).Magnitude, 3, 9); Assert.True(pilot.MaxG < 15);
        }
    }

    // ---- ground --------------------------------------------------------

    private static FlightSession Tilted(CraftLoadout craft, double degrees, List<FlightEvent> log)
    {
        var (f, events) = Fly(craft); events.Clear(); f.EventRaised += log.Add; f.Active.Clamped = f.Active.Settled = false;
        var up = f.Vessel.ParentRelativeAttitude(f.Clock.CurrentSeconds).Orientation; Vec3d axis = up.Rotate(Vec3d.UnitZ);
        f.Controller.SetAttitude(f.Vessel, QuatD.FromAxisAngle(axis, degrees * Math.PI / 180) * up, Vec3d.Zero);
        for (int i = 0; i < 3500 && !f.Active.Settled; i++) f.Tick();
        return f;
    }

    [Fact]
    public void ALanderRocksBackOntoItsLegsAndATowerFallsOver()
    {
        CraftLoadout Lander() => Build(new("pod", "command-S"), new("t", "tank-S-short", "pod"), new("e", "vacuum-S", "t"), new("legs", "leg-S", "t", DesignSocket.Side, 45, .3, 4));
        var log = new List<FlightEvent>(); var stood = Tilted(Lander(), 10, log);
        Assert.True(stood.Active.Settled); Assert.True(stood.Telemetry.PitchDegrees > 85, $"{stood.Telemetry.PitchDegrees}"); Assert.Equal(HullCondition.Intact, stood.Active.Condition); Assert.False(Has(log, FlightEventKind.TippedOver));
        var tower = Tilted(Build(new("pod", "command-S"), new("t", "tank-S-long", "pod"), new("t2", "tank-S-long", "t"), new("e", "starter-S", "t2")), 15, log);
        Assert.True(tower.Active.Settled); Assert.True(Math.Abs(tower.Telemetry.PitchDegrees) < 20, $"{tower.Telemetry.PitchDegrees}"); Assert.True(Has(log, FlightEventKind.TippedOver)); Assert.NotEqual(HullCondition.Intact, tower.Active.Condition);
        Assert.InRange(tower.Active.SettleTicks, 50, 1500);
    }

    [Fact]
    public void TheRadarAltimeterReadsZeroWhenTheLowestPartTouchesDown()
    {
        var (pad, _) = Fly(Catalog.Build(Stock("lunar-ferry"))); pad.Tick(); Assert.InRange(pad.Telemetry.AltitudeTerrain, -.05, .1); Assert.True(pad.Telemetry.AltitudeDatum > 5);
        var (f, log) = Fly(Catalog.Build(Stock("first-light")), LaunchKind.Descent); double last = 0, speed = 0;
        while (f.Vessel.Mode != VesselMode.Landed) { last = f.Telemetry.AltitudeTerrain; speed = f.Telemetry.SurfaceSpeed; f.Tick(); }
        Assert.InRange(last, 0, speed * .02 + .5);
    }

    [Fact]
    public void ImpactsCrushFromTheGroundUp()
    {
        // Falling from 1.5 km without help leaves nothing; a capsule on a small drop only loses its engine.
        var (hard, log) = Fly(Catalog.Build(Stock("first-light")), LaunchKind.Descent); for (int i = 0; i < 5000 && hard.Vessel.Mode != VesselMode.Landed; i++) hard.Tick();
        Assert.Equal(HullCondition.Destroyed, hard.Active.Condition); Assert.Equal(1, log.Count(e => e.Kind == FlightEventKind.Destroyed));
        Assert.All(hard.Active.Loadout.Status.Where((s, i) => s.Broken), s => Assert.Equal(0, s.ChargeJoules));
    }

    [Fact]
    public void OnRoughGroundALowLanderStandsWithTheSlopeAndATallOneFallsOver()
    {
        var root = JsonNode.Parse(TestWorld.World.Root.ToJsonString())!.AsObject(); var terra = root["children"]!.AsArray().Single(b => (string?)b!["name"] == "Terra")!.AsObject();
        terra.Remove("seaLevel"); terra["terrain"] = JsonNode.Parse("""{ "seed": 3, "amplitude": 4000, "featureScale": 0.02, "octaves": 6 }""");
        int Upright(params DesignPart[] parts)
        {
            int standing = 0;
            for (int site = 0; site < 6; site++)
            {
                var world = TestWorld.World with { Root = root, LaunchSites = [new("a", "A", "Terra", 3 + site * 7, -135 + site * 11)] };
                var (f, log) = Fly(Build(parts), world: world); f.Active.Clamped = f.Active.Settled = false; for (int i = 0; i < 3500 && !f.Active.Settled; i++) f.Tick();
                Assert.True(f.Active.Settled); Assert.InRange(Clearance(f), -.01, .05); if (!Has(log, FlightEventKind.TippedOver)) standing++;
                string saved = f.Save(); Assert.Equal(saved, FlightSession.Load(TestWorld.Content, saved).Save());
            }
            return standing;
        }
        static double Clearance(FlightSession f)
        {
            double t = f.Clock.CurrentSeconds; var v = f.Vessel; Vec3d at = v.ParentRelativeState(t).Position; var r = v.ParentRelativeAttitude(t).Orientation;
            return v.GroundContactPoints.Min(p => { Vec3d x = at + r.Rotate(p - v.CenterOfMass); return x.Length - v.Parent.SurfaceRadiusAt(v.Parent.Rotation?.ToBodyFixed(x, t) ?? x); });
        }
        int low = Upright(new("pod", "command-S"), new("t", "tank-S-short", "pod"), new("e", "vacuum-S", "t"), new("legs", "leg-S", "t", DesignSocket.Side, 45, .3, 4));
        int tall = Upright(new("pod", "command-S"), new("t", "tank-S-long", "pod"), new("t2", "tank-S-long", "t"), new("t3", "tank-S-long", "t2"), new("e", "vacuum-S", "t3"));
        Assert.True(low >= 4 && tall <= 1, $"{low} low landers and {tall} towers of 6 stood");
    }

    [Fact]
    public void WaterIsASplashdown()
    {
        var sea = TestWorld.World with { LaunchSites = [new("sea", "East of the Cape", "Terra", 0, 150)] };
        var (f, log) = Fly(Build(new("pod", "command-S"), new("chute", "chute-S", "pod", DesignSocket.Top)), LaunchKind.Descent, sea);
        var terra = f.Vessel.Parent; Assert.Equal(terra.Radius + terra.SeaLevelAltitude!.Value, terra.SurfaceRadiusAt(terra.Rotation!.Value.ToBodyFixed(f.Telemetry.Position, f.Clock.CurrentSeconds)), 6);
        f.Deploy("chute"); for (int i = 0; i < 20000 && f.Vessel.Mode != VesselMode.Landed; i++) f.Tick();
        Assert.True(Has(log, FlightEventKind.Splashdown)); Assert.False(Has(log, FlightEventKind.Touchdown)); Assert.Equal(FlightSituation.Splashed, f.Telemetry.Situation); Assert.Equal(HullCondition.Intact, f.Active.Condition);
    }

    // ---- power and control ---------------------------------------------

    [Fact]
    public void AProbeWithoutPowerStopsObeyingAndSunlightRevivesIt()
    {
        var (f, log) = Fly(Build(new("core", "probe-S"), new("t", "tank-S", "core"), new("e", "vacuum-S", "t"), new("p", "solar-wing", "t", DesignSocket.Side, 0, 1, 2)), LaunchKind.Orbit);
        f.Stage(); Assert.True(f.ToggleSolarPanels()); while (f.Telemetry.Sunlight > 0) { f.RequestedWarp = 100; f.Tick(); }
        f.RequestedWarp = 1; f.Active.Loadout.SetCharge(10); for (int i = 0; i < 100; i++) f.Tick();
        Assert.False(f.Telemetry.HasControl); Assert.Single(log, e => e.Kind == FlightEventKind.PowerLost);
        f.Controls.Throttle = 1; f.Controls.Yaw = 1; double fuel = f.Telemetry.FuelKg; for (int i = 0; i < 50; i++) f.Tick();
        Assert.Equal(fuel, f.Telemetry.FuelKg); Assert.Equal(0, f.Telemetry.AngularVelocityBody.Length, 9);
        f.Controls.Yaw = 0; while (f.Telemetry.Sunlight == 0) { f.RequestedWarp = 100; f.Tick(); } for (int i = 0; i < 100; i++) f.Tick();
        Assert.True(f.Telemetry.HasControl); Assert.True(Has(log, FlightEventKind.PowerRestored)); Assert.True(f.Telemetry.PowerWatts > 0);
    }

    /// <summary>A craft without a panel was told to turn one to the sun, and to wait for the sunrise that would bring it back.</summary>
    [Theory]
    [InlineData(null, "Switch something off.", "The batteries are flat, and nothing aboard can charge them.")]
    [InlineData("solar-flat", "Turn a panel to the sun, or switch something off.", "The batteries are flat and no panel is catching the sun.")]
    [InlineData("solar-wing", "Open the solar panels with {ToggleSolarPanels}, or switch something off.", "The batteries are flat and the solar panels are folded.")]
    public void AdviceAboutPowerIsAboutWhatIsAboard(string? panel, string low, string flat)
    {
        // Of four sides, one at least looks away from the sun.
        var sides = Enumerable.Range(0, 4).Select(i =>
        {
            var parts = new List<DesignPart> { new("core", "probe-S"), new("t", "tank-S", "core"), new("e", "vacuum-S", "t") }; if (panel is not null) parts.Add(new("p", panel, "t", DesignSocket.Side, i * 90, 1));
            var (f, _) = Fly(Build([.. parts]), LaunchKind.Orbit); while (f.Telemetry.Sunlight == 0) { f.RequestedWarp = 100; f.Tick(); } f.RequestedWarp = 1;
            f.Active.Loadout.SetCharge(.05 * f.Telemetry.ChargeCapacityJoules); for (int k = 0; k < 30; k++) f.Tick(); return f;
        });
        var flight = sides.First(f => f.Telemetry.PowerWatts < 0); string Said(AdvisoryKind kind) { var found = new List<Advisory>(); FlightAdvisor.Examine(flight, found); return Assert.Single(found, a => a.Kind == kind).Detail; }
        Assert.EndsWith(" left. " + low, Said(AdvisoryKind.PowerLow)); flight.Active.Loadout.SetCharge(0); for (int i = 0; i < 30; i++) flight.Tick();
        Assert.False(flight.Telemetry.HasControl); Assert.Equal(flat, Said(AdvisoryKind.NoControl));
    }

    [Theory]
    [InlineData(10)] [InlineData(50)] [InlineData(100)] [InlineData(1000)]
    public void NightFallsUnderEveryWarpWhateverTheTickItBeganOn(long warp)
    {
        var (f, _) = Fly(Catalog.Build(Stock("postcard")), LaunchKind.Orbit); while (f.Clock.TickCount % 25 != 7) f.Tick();
        double end = f.Clock.CurrentSeconds + f.Telemetry.Orbit!.PeriodSeconds; bool day = false, night = false;
        while (f.Clock.CurrentSeconds < end) { f.RequestedWarp = warp; f.Tick(); Assert.Equal(warp, f.AppliedWarp); day |= f.Telemetry.Sunlight > .5; night |= f.Telemetry.Sunlight == 0; }
        Assert.True(day); Assert.True(night);
    }

    [Fact]
    public void OpenPanelsCatchTheAirAtOnceAndNoLongerWhenFoldedOrTornOff()
    {
        var (f, _) = Fly(Build(new("core", "probe-S"), new("t", "tank-S", "core"), new("p", "solar-wing", "t", DesignSocket.Side, 0, 1, 2)), LaunchKind.Descent);
        double Broadside() => f.Active.Loadout.Aero.CrossflowArea; double folded = Broadside();
        Assert.True(f.ToggleSolarPanels()); double open = Broadside(); Assert.True(open > folded + 1);
        Assert.Equal(open, FlightSession.Load(TestWorld.Content, f.Save()).Active.Loadout.Aero.CrossflowArea);
        Assert.True(f.TogglePanel("p#1")); Assert.True(Broadside() < open); Assert.True(f.TogglePanel("p#1")); Assert.Equal(open, Broadside());
        for (int i = 0; i < 20000 && f.Active.Loadout.Status.All(s => s.Phase != PartPhase.Lost); i++) f.Tick();
        Assert.True(Broadside() < open); Assert.Equal(Broadside(), FlightSession.Load(TestWorld.Content, f.Save()).Active.Loadout.Aero.CrossflowArea);
    }

    [Fact]
    public void ACrewStillFliesWithFlatBatteriesButItsWheelsStop()
    {
        var (f, _) = Fly(Build(new("pod", "command-S"), new("t", "tank-S", "pod"), new("e", "vacuum-S", "t")), LaunchKind.Orbit);
        f.Active.Loadout.SetCharge(0); f.Controls.Yaw = 1; for (int i = 0; i < 50; i++) f.Tick();
        Assert.True(f.Telemetry.HasControl); Assert.Equal(0, f.Telemetry.AngularVelocityBody.Length, 9);
        f.Stage(); f.Controls.Throttle = 1; for (int i = 0; i < 50; i++) f.Tick(); Assert.True(f.Telemetry.AngularVelocityBody.Length > .01); // gimbal
    }

    [Fact]
    public void RcsTranslatesWithoutTurningAndSpendsWhatItShould()
    {
        var (f, _) = Fly(Catalog.Build(Stock("charabanc")), LaunchKind.Orbit); while (f.Active.Loadout.RemainingStages.Count > 2) f.Stage();
        for (int i = 0; i < 200; i++) f.Tick(); // settle after staging
        double mono = f.Telemetry.MonopropellantKg, mass = f.Telemetry.MassKg; Vec3d v0 = f.Telemetry.Velocity, x = f.Telemetry.Orientation.Rotate(Vec3d.UnitX); f.Controls.Translate = Vec3d.UnitX;
        for (int i = 0; i < 100; i++) f.Tick(); Assert.Equal(mono, f.Telemetry.MonopropellantKg);
        f.Controls.Rcs = true; v0 = f.Telemetry.Velocity; var ghost = f.Telemetry.Orbit!.Elements; double t0 = f.Clock.CurrentSeconds;
        for (int i = 0; i < 100; i++) f.Tick();
        Vec3d dv = f.Telemetry.Velocity - OrbitalMechanics.ToStateVectors(ghost, f.Clock.CurrentSeconds).Velocity; double expected = 4 * 220 / mass * 2;
        Assert.InRange(Vec3d.Dot(dv, x), expected * .9, expected * 1.1); Assert.Equal(4, f.Active.Jets.Count);
        Assert.InRange(mono - f.Telemetry.MonopropellantKg, 4 * 220 / 2200.0 * 2 * .95, 4 * 220 / 2200.0 * 2 * 1.3); Assert.True(f.Telemetry.AngularVelocityBody.Length < .01);
        Assert.Equal(f.Telemetry.MassKg, f.Active.Loadout.MassKg);
    }

    [Theory]
    [InlineData("tiny", 40)] [InlineData("huge", 260)]
    public void SasSettlesProbesAndFiveHundredTonneStacks(string which, int seconds)
    {
        var craft = which == "tiny" ? Build(new DesignPart("core", "probe-XS"), new DesignPart("cam", "camera", "core", DesignSocket.Side, 0, .1))
            : Build(new("pod", "command-XL"), new("a", "tank-XL-long", "pod"), new("b", "tank-XL-long", "a"), new("c", "tank-XL-long", "b"), new("d", "tank-XL-long", "c"), new("w", "wheel-L", "e2", DesignSocket.Bottom), new("e2", "adapter-XL-L", "d"), new("mono", "tank-L", "w"), new("e", "heavy-L", "mono"));
        if (which == "huge") Assert.InRange(craft.MassKg, 380000, 600000); else Assert.True(craft.MassKg < 60);
        var (f, _) = Fly(craft, LaunchKind.Orbit); f.Controls.Sas = SasMode.Normal; double late = 0;
        for (int i = 0; i < seconds * 50; i++) { f.Tick(); if (i > (seconds - 10) * 50) late = Math.Max(late, f.Telemetry.AngularVelocityBody.Length); }
        Vec3d normal = Vec3d.Cross(f.Telemetry.Position, f.Telemetry.Velocity).Normalized();
        Assert.True(Vec3d.Dot(f.Telemetry.Orientation.Rotate(Vec3d.UnitY), normal) > .999, "not pointed"); Assert.True(late < .01, $"still turning at {late}");
    }

    // ---- staging and other craft ---------------------------------------

    [Fact]
    public void StagingLeavesEveryPartWhereItWasAndConservesMomentum()
    {
        var (f, _) = Fly(Catalog.Build(Stock("lunar-ferry"))); f.Stage(); f.Controls.Throttle = 1; for (int i = 0; i < 1500; i++) { f.Controls.Yaw = i > 1450 ? .3 : 0; f.Tick(); }
        Dictionary<string, Vec3d> Places() => f.Crafts.SelectMany(c => c.Loadout.Parts.Select(p => (p.Id, At: c.Vessel.PhysicsPosition + c.Vessel.Orientation.Rotate(p.Pose.Position - c.Vessel.CenterOfMass)))).ToDictionary(p => p.Id, p => p.At);
        Vec3d Momentum() => f.Crafts.Aggregate(Vec3d.Zero, (sum, c) => sum + c.Vessel.PhysicsVelocity * c.Vessel.MassKg);
        var before = Places(); Vec3d momentum = Momentum(); double mass = f.Vessel.MassKg; Assert.True(f.Stage());
        Assert.Equal(3, f.Crafts.Count); var after = Places(); Assert.Equal(before.Count, after.Count);
        foreach (var (id, at) in before) Assert.True((after[id] - at).Length < 1e-6, $"{id} moved {(after[id] - at).Length} m");
        Assert.InRange((Momentum() - momentum).Length / momentum.Length, 0, 1e-9); Assert.Equal(mass, f.Crafts.Sum(c => c.Vessel.MassKg), 6);
        // They drift apart rather than through each other.
        for (int i = 0; i < 100; i++) f.Tick(); Assert.All(f.Crafts.Skip(1), c => Assert.True((c.Vessel.PhysicsPosition - f.Vessel.PhysicsPosition).Length > 5, $"{(c.Vessel.PhysicsPosition - f.Vessel.PhysicsPosition).Length} m apart"));
    }

    [Fact]
    public void ADroppedProbeCanBeFlownAndTheShipFlownAgain()
    {
        var craft = Build(new("pod", "command-S"), new("t", "tank-S", "pod"), new("e", "vacuum-S", "t"), new("cut", "decoupler-S", "e"), new("core", "probe-S", "cut"), new("t2", "tank-S-short", "core"), new("e2", "vacuum-S", "t2"));
        var (f, log) = Fly(craft, LaunchKind.Orbit); while (f.Crafts.Count == 1) f.Stage();
        var probe = f.Crafts[1]; Assert.False(probe.IsDebris); f.Plan.Add(new(f.Clock.TickCount + 50000, new(10, 0, 0)));
        Assert.True(f.SwitchTo(probe.VesselName)); Assert.Same(probe, f.Active); Assert.Empty(f.Plan.Nodes); Assert.True(Has(log, FlightEventKind.CraftSwitched)); Assert.Equal(0, f.Telemetry.Throttle);
        f.Target = "Pathfinder"; f.Controls.Frame = SpeedFrame.Target; for (int i = 0; i < 1000; i++) f.Tick();
        var t = f.Telemetry.Target!; Assert.True(t.IsCraft); Assert.Equal(t.Distance, t.RelativePosition.Length, 9); Assert.True(t.Distance > 10 && t.ClosingSpeed < 0);
        string saved = f.Save(); Assert.Equal(saved, FlightSession.Load(TestWorld.Content, saved).Save());
        Assert.True(f.SwitchTo("Pathfinder")); Assert.Single(f.Plan.Nodes); Assert.False(f.SwitchTo("nobody"));
        Assert.True(f.RemoveCraft(probe.VesselName)); Assert.Single(f.Crafts); Assert.False(f.RemoveCraft("Pathfinder"));
    }

    [Fact]
    public void DebrisIsCappedAndNeverHoldsUpTimeWarp()
    {
        var parts = new List<DesignPart> { new("pod", "command-S"), new("t", "tank-S-long", "pod") };
        for (int i = 0; i < 4; i++) parts.AddRange([new($"h{i}", "radial-XS", "t", DesignSocket.Side, i * 11, .4 + i * .9, 8), new($"b{i}", "mono-side", $"h{i}", DesignSocket.Side)]);
        var (f, log) = Fly(Catalog.Build(new("m", "Many", parts, parts.Where(p => p.Id[0] == 'h').Select(p => (IReadOnlyList<string>)[p.Id]).ToArray())), LaunchKind.Orbit);
        while (f.Active.Loadout.HasNextStage) f.Stage(); for (int i = 0; i < 60; i++) f.Tick();
        Assert.Equal(FlightSession.MaxDebris, f.Crafts.Count(c => c.IsDebris)); Assert.Equal(8, log.Count(e => e.Kind == FlightEventKind.DebrisRemoved));
        f.RequestedWarp = 100000; f.Tick(); f.Tick(); Assert.Equal(100000, f.AppliedWarp);
    }

    // ---- science, saves ------------------------------------------------

    [Fact]
    public void InstrumentsReportWhichExperimentRanAndSampleKitsRunOnce()
    {
        var (f, log) = Fly(Catalog.Build(Stock("first-light"))); Assert.True(f.CollectScience("sample")); Assert.False(f.CollectScience("sample")); Assert.False(f.CollectScience("pod"));
        var e = Assert.Single(log, e => e.Kind == FlightEventKind.ScienceCollected); Assert.Equal("surface-sample", e.Data);
        f.Tick(); Assert.Equal(FlightSituation.Prelaunch, f.Telemetry.Situation);
    }

    [Fact]
    public void ASaveInTheMiddleOfEverythingIsExact()
    {
        var (f, _) = Fly(Catalog.Build(Stock("switchboard"))); f.Stage(); f.Controls.Throttle = .8; f.Controls.Sas = SasMode.Prograde; f.Controls.Lights = true;
        for (int i = 0; i < 2500; i++) { f.Tick(); if (i is 2100 or 2150) f.Stage(); }
        string saved = f.Save(); var again = FlightSession.Load(TestWorld.Content, saved); Assert.Equal(saved, again.Save());
        for (int i = 0; i < 1500; i++) { f.Tick(); again.Tick(); } Assert.Equal(f.Save(), again.Save());
    }

    [Fact]
    public void OldAndForeignSavesAreTurnedAwayPolitely()
    {
        var (f, _) = Fly(Catalog.Build(Stock("firefly"))); string save = f.Save();
        Assert.Contains("older version", Assert.Throws<InvalidDataException>(() => FlightSession.Load(TestWorld.Content, save.Replace("\"version\":3", "\"version\":1"))).Message);
        Assert.Contains("newer version", Assert.Throws<InvalidDataException>(() => FlightSession.Load(TestWorld.Content, save.Replace("\"version\":3", "\"version\":9"))).Message);
        foreach (string junk in new[] { "", "{}", "[1]", "hello" }) Assert.Contains("not a flight save", Assert.Throws<InvalidDataException>(() => FlightSession.Load(TestWorld.Content, junk)).Message);
    }

    /// <summary>Stages that were dropped one right after the other are inside each other, and so are small craft let go among them. Nobody minds, and loading must not make something of it.</summary>
    [Theory, InlineData("lunar-ferry", LaunchKind.Orbit), InlineData("omnibus", LaunchKind.Orbit), InlineData("omnibus", LaunchKind.Pad, 100), InlineData("omnibus", LaunchKind.Pad, 200)]
    public void StagesDroppedInOneGoAreTheSameAfterLoading(string id, LaunchKind start, int ticks = 5)
    {
        var s = new FlightSession(TestWorld.Content, TestWorld.World, new PartCatalog(TestWorld.Content).Build(PartCatalog.StockCrafts(TestWorld.Content).First(d => d.Id == id)), start);
        void Fly(int count) { for (int i = 0; i < count; i++) s.Tick(); string save = s.Save(); Assert.Equal(save, FlightSession.Load(TestWorld.Content, save).Save()); }
        // On the pad the next press waits for the throttle. This little of it lifts nothing.
        s.Controls.Throttle = .01; for (int i = 0; i < 8; i++) { s.Stage(); Fly(ticks); }
        Assert.True(s.Crafts.Count(c => c.IsDebris) > 1, "This is about more than one stage."); for (int i = 0; i < 40; i++) Fly(50);
    }
}
