using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Finding the way to another craft: what the planner suggests, and what comes of doing it.</summary>
public sealed class MeetingPlannerTests(ITestOutputHelper output)
{
    private static readonly StarSystem System = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build();
    private static CelestialBody Terra => System["Terra"];

    private static OrbitalElements Round(double altitude, double angle, double tilt = 0, double node = 0, double eccentricity = 0)
    {
        double r = Terra.Radius + altitude, mu = Terra.GravitationalParameter; QuatD lean = QuatD.FromAxisAngle(new(Math.Cos(node), 0, Math.Sin(node)), tilt);
        Vec3d at = new(r * Math.Cos(angle), 0, -r * Math.Sin(angle)), along = new(-Math.Sin(angle), 0, -Math.Cos(angle));
        return OrbitalMechanics.FromStateVectors(lean.Rotate(at), lean.Rotate(along) * Math.Sqrt(mu / r * (1 + eccentricity)), mu, 0);
    }
    private static TripStart Start(in OrbitalElements own, in OrbitalElements other, SimClock? clock = null) =>
        new(System, clock ?? new SimClock(.02, 0), Terra, own, Terra, default, new("Store", "Terra", other, 12));

    [Fact]
    public void ManyTurnsOnTheWayStillArriveOnTime()
    {
        double mu = Terra.GravitationalParameter, period = Round(100e3, 0).Period; var own = Round(100e3, .3); var other = Round(140e3, 2.1, .02, 1, .03);
        foreach (int turns in new[] { 1, 2, 5, 9 })
        {
            double flight = period * (turns + 1.1); var from = OrbitalMechanics.ToStateVectors(own, 0); var to = OrbitalMechanics.ToStateVectors(other, flight);
            var two = Lambert.Solve(from.Position, to.Position, flight, mu, Vec3d.Cross(from.Position, from.Velocity), turns); Assert.NotNull(two);
            foreach (var (leave, arrive) in new[] { two!.Value.Short, two.Value.Long })
            {
                var path = OrbitalMechanics.FromStateVectors(from.Position, leave, mu, 0); var end = OrbitalMechanics.ToStateVectors(path, flight);
                Assert.InRange((end.Position - to.Position).Length, 0, 1); Assert.InRange((end.Velocity - arrive).Length, 0, .01);
                Assert.InRange(flight / path.Period, turns, turns + 1);
            }
            Assert.True(two.Value.Short.Departure.Length != two.Value.Long.Departure.Length);
        }
        Assert.Null(Lambert.Solve(OrbitalMechanics.ToStateVectors(own, 0).Position, OrbitalMechanics.ToStateVectors(other, period).Position, period, mu,
            Vec3d.UnitY, 3));
    }

    public static TheoryData<string, double, double, double, double, double> Cases => new()
    {
        // name, own altitude, their altitude, how far they are ahead, tilt, eccentricity; km and degrees
        { "a quarter ahead, higher", 100, 150, 90, 0, 0 }, { "just gone by", 100, 150, 5, 0, 0 }, { "same orbit, other side", 120, 120, 180, 0, 0 },
        { "same orbit, a little ahead", 120, 120, 4, 0, 0 },
        { "same orbit, a little behind", 120, 120, -4, 0, 0 }, { "lower than us", 300, 100, 200, 0, 0 }, { "far above", 100, 2000, 60, 0, 0 },
        { "leaning", 100, 200, 140, 12, 0 },
        { "leaning a little, long orbit", 90, 160, 250, .3, .15 }, { "long orbit", 100, 110, 30, 0, .3 }, { "barely higher", 100, 104, 300, .1, .002 },
    };

    [Theory, MemberData(nameof(Cases))]
    public void FollowingTheBurnsEndsNextToTheOtherCraft(string name, double own, double other, double ahead, double tilt, double eccentricity)
    {
        const double rad = Math.PI / 180; var orbit = Round(own * 1000, 1); var away = Round(other * 1000, 1 + ahead * rad, tilt * rad, 2, eccentricity);
        var clock = new SimClock(.02, 0);
        double spent = 0, slowest = 0; var steps = new List<string>();
        for (int i = 0; i < 14; i++)
        {
            var watch = Stopwatch.StartNew(); var plan = TripPlanner.Plan(Start(orbit, away, clock), "Store");
            slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds); Assert.Null(plan.Problem);
            string pass = plan.Meeting!.Pass is { } p ? $"pass {p.Distance:0} m at {p.RelativeSpeed:0.0} m/s in {p.TimeSeconds - clock.CurrentSeconds:0} s"
                : "";
            steps.Add($"{clock.CurrentSeconds / 1958:0.0} turns: {plan.Step}, {plan.Meeting.Distance:0} m apart, {plan.Meeting.RelativeSpeed:0.00} m/s, {pass} | {string.Join("; ", plan.Options.Select(o => $"in {o.DepartureSeconds - clock.CurrentSeconds:0} s takes {o.FlightSeconds / 1958:0.0} turns: {o.LeaveDeltaV:0.0} + {o.StopDeltaV:0.0}"))}");
            if (plan.Step == TripStep.Arrived)
            {
                output.WriteLine($"{name}: {spent:0} m/s, slowest answer {slowest:0} ms\n  " + string.Join("\n  ", steps));
                Assert.InRange(plan.Meeting.Distance, 25, 120); Assert.InRange(plan.Meeting.RelativeSpeed, 0, .4); return;
            }
            var burn = plan.Burn ?? plan.Options.MinBy(o => o.LeaveDeltaV + o.StopDeltaV)!.Burn!; clock.Advance(burn.Node.Tick - clock.TickCount);
            var s = OrbitalMechanics.ToStateVectors(orbit, clock.CurrentSeconds);
            // Nobody burns perfectly: half a percent too much, a tenth of a degree off.
            Vec3d push = ManeuverFrame.ToInertial(burn.Node.DeltaVPnr, s); push = QuatD.FromAxisAngle(s.Position.Normalized(), .0017).Rotate(push) * 1.005;
            spent += push.Length;
            orbit = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + push, orbit.GravitationalParameter, clock.CurrentSeconds); clock.Advance(500);
            Assert.True(orbit.PeriapsisRadius > Terra.PhysicsEntryRadius, "into the air");
        }
        Assert.Fail(name + "\n  " + string.Join("\n  ", steps));
    }

    [Fact]
    public void ThereIsAPlainAnswerWhenThereIsNoWay()
    {
        var own = Round(100e3, 0); MeetingTarget store = new("Store", "Luna", Round(100e3, 1), 10); var start = Start(own, own) with { Other = store };
        Assert.Contains("Luna", TripPlanner.Plan(start, "Store").Problem);
        Assert.Contains("ground", TripPlanner.Plan(start with { Other = store with { Body = "Terra", Orbit = null } }, "Store").Problem);
        Assert.Contains("air", TripPlanner.Plan(start with { Other = store with { Body = "Terra", Orbit = Round(100e3, 1, 0, 0, -.1) } }, "Store").Problem);
    }

    [Fact]
    public void FromThePadItSaysWhenAndWhichWay()
    {
        double day = Terra.Rotation!.Value.SiderealPeriodSeconds; Vec3d site = new(Terra.Radius, 0, 0);
        var level = Start(Round(100e3, 0), Round(100e3, 0)) with { Orbit = null, Site = site };
        var plan = TripPlanner.Plan(level, "Store"); Assert.Equal(TripStep.Launch, plan.Step); Assert.Equal(0, plan.NextSeconds!.Value, 3);
        Assert.Equal(90, plan.Meeting!.Heading!.Value, 1); Assert.InRange(plan.AscentDeltaV, 2500, 5000);
        // An orbit leaning by thirty degrees whose planes cross a sixth of a turn from here: wait until the world has turned that far.
        var leaning = TripPlanner.Plan(level with { Other = level.Other! with { Orbit = Round(200e3, 0, Math.PI / 6, -Math.PI / 3) } }, "Store");
        Assert.InRange(leaning.NextSeconds!.Value / day, 1 / 6.0 - .01, 1 / 6.0 + .01);
        Assert.True(Math.Abs(leaning.Meeting!.Heading!.Value - 60) < 1 || Math.Abs(leaning.Meeting.Heading.Value - 120) < 1, $"{leaning.Meeting.Heading}");
    }

    /// <summary>The ground of a turning world throws a craft on its way east. Going west it has to be overcome first, and over the poles it neither helps nor hinders.</summary>
    [Fact]
    public void AnAscentAgainstTheTurnOfTheWorldCostsMore()
    {
        double turn = 2 * Math.PI * Terra.Radius / Terra.Rotation!.Value.SiderealPeriodSeconds; Assert.True(turn > 100);
        double Up(double tilt) => TripPlanner.Plan(Start(Round(100e3, 0), Round(100e3, 0, tilt)) with { Orbit = null, Site = new(Terra.Radius, 0, 0) }, "Store").AscentDeltaV;
        Assert.Equal(turn, Up(Math.PI / 2) - Up(0), .05 * turn); Assert.Equal(2 * turn, Up(Math.PI - .001) - Up(0), .05 * turn);
    }

    [Fact]
    public void OnlyABurnFromAnOrbitRoundThePlanetItselfIsToldAsAnAngle()
    {
        string Tip(string from) { var here = System[from]; double r = TransferEstimates.LowOrbitRadius(here); var start = new TripStart(System, new SimClock(.02, 0), here, new(r, 0, 0, 0, 0, 0, 0, here.GravitationalParameter), Terra);
            return Game.Client.Flight.MapView.WindowWords(TripPlanner.Plan(start, "Rust").Options[0].Window!, from); }
        Assert.Contains("round from the way Terra travels", Tip("Terra")); Assert.DoesNotContain("travels", Tip("Luna"));
    }

    /// <summary>One went east from the equator and the other west: any place is as good as any other to turn round.</summary>
    [Theory, InlineData(Math.PI), InlineData(Math.PI - 1e-12), InlineData(Math.PI - 1e-4)]
    public void OrbitsThatGoExactlyTheOtherWayStillHaveABurn(double tilt)
    {
        var own = Round(100e3, .3); var start = Start(own, Round(150e3, 2, tilt)); var plan = TripPlanner.Plan(start, "Store");
        Assert.Equal(TripStep.Tilt, plan.Step); var burn = Assert.IsType<PlannedBurn>(plan.Burn); double at = start.Clock.ToSeconds(new(burn.Node.Tick)); var s = OrbitalMechanics.ToStateVectors(own, at);
        Vec3d after = s.Velocity + ManeuverFrame.ToInertial(burn.Node.DeltaVPnr, s), plane = Vec3d.Cross(s.Position, after).Normalized(); var other = OrbitalMechanics.ToStateVectors(start.Other!.Orbit!.Value, 0);
        Assert.InRange(Math.Acos(Math.Clamp(Vec3d.Dot(plane, Vec3d.Cross(other.Position, other.Velocity).Normalized()), -1, 1)), 0, .002);
    }
}
