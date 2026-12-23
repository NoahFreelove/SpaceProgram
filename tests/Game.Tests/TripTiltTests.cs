using System;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Trips from orbits that do not go round the way worlds turn: over the poles, or backwards. What is promised must be what the burn takes.</summary>
public sealed class TripTiltTests(ITestOutputHelper output)
{
    private static readonly StarSystem System = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build();

    /// <summary>A round orbit whose plane leans by so many degrees; 90 is over the poles, 180 is backwards round the equator.</summary>
    private static TripStart Round(string body, double altitude, double tilt, double node)
    {
        var here = System[body]; double r = here.Radius + altitude, a = tilt * Math.PI / 180, n = node * Math.PI / 180; var clock = new SimClock(.02); clock.Advance(50_000_000);
        Vec3d line = new(Math.Cos(n), 0, -Math.Sin(n)), along = Vec3d.Cross(Vec3d.UnitY, line); var lean = QuatD.FromAxisAngle(line, a);
        var orbit = OrbitalMechanics.FromStateVectors(line * r, lean.Rotate(along) * Math.Sqrt(here.GravitationalParameter / r), here.GravitationalParameter, clock.CurrentSeconds);
        return new(System, clock, here, orbit, System["Terra"]);
    }

    private static CelestialBody[] Worlds => System.Bodies.Where(b => b.Parent is not null && !Passage.IsPassing(b)).ToArray();
    /// <summary>What stands for a craft at a body: the planet it goes round the sun with.</summary>
    private static CelestialBody PlanetOf(CelestialBody b) => b.Parent == System.Root ? b : b.Parent!;
    public static TheoryData<string> Everywhere => new(Worlds.Select(b => b.Name));

    /// <summary>Whatever date is offered must come with a burn that costs about what was said, from every orbit and to every planet.</summary>
    [Theory, MemberData(nameof(Everywhere))]
    public void ThePriceOnOfferIsThePriceOfTheBurn(string from)
    {
        // Nobody waits longer than this for an answer. From the farthest worlds it once took minutes.
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(60)); int offered = 0; bool wide = PlanetOf(System[from]).Name == "Goliath";
        foreach (double lean in new[] { 0.0, 90 })
            foreach (var to in Worlds.Where(b => b.Parent == System.Root && b != PlanetOf(System[from])))
            {
                var start = Round(from, TransferPlanner.PassingAltitude(System[from]), lean, 20); var plan = TripPlanner.Plan(start, to.Name, cancel: patience.Token);
                foreach (var option in plan.Options.Take(2))
                {
                    var burn = TripPlanner.Leave(start, plan, option); string what = $"{from} to {to.Name}, leaning {lean}: offered {option.LeaveDeltaV:0}, burn {burn?.DeltaV:0}";
                    offered++; if (burn is null || Math.Abs(burn.DeltaV - option.LeaveDeltaV) > .12 * option.LeaveDeltaV) output.WriteLine(what);
                    // Getting out of Goliath's reach takes so long that some dates do not hold what they promise. Those are refused.
                    if (burn is null) Assert.True(wide || to.Name == "Sable", what); else Assert.InRange(burn.DeltaV, wide ? 0 : .85 * option.LeaveDeltaV - 20, (wide ? 1.5 : 1.15) * option.LeaveDeltaV + 20);
                }
            }
        Assert.True(offered >= 10, $"{offered}");
    }

    /// <summary>The angle that is told for the burn is counted the way the craft goes, also when that is backwards.</summary>
    [Theory, InlineData("Terra", "Rust", 0), InlineData("Terra", "Rust", 180), InlineData("Terra", "Veil", 0), InlineData("Terra", "Veil", 180), InlineData("Rust", "Terra", 180)]
    public void TheBurnIsWhereItIsSaidToBe(string from, string to, double lean)
    {
        var start = Round(from, TransferPlanner.PassingAltitude(System[from]), lean, 20); var plan = TripPlanner.Plan(start, to); var option = plan.Options[0]; var burn = TripPlanner.Leave(start, plan, option)!;
        var craft = OrbitalMechanics.ToStateVectors(start.Orbit!.Value, burn.AtSeconds); Vec3d ahead = start.Here.ParentRelativeState(burn.AtSeconds).Velocity.Normalized(), normal = Vec3d.Cross(craft.Position, craft.Velocity).Normalized();
        double angle = Math.Atan2(Vec3d.Dot(Vec3d.Cross(ahead, craft.Position), normal), Vec3d.Dot(ahead, craft.Position)) * 180 / Math.PI;
        output.WriteLine($"{from} to {to}, leaning {lean}: said {option.Window!.EjectionAngle:0}, is {angle:0}"); Assert.InRange(Math.Abs(Math.IEEERemainder(angle - option.Window.EjectionAngle, 360)), 0, 15);
    }

    /// <summary>Straight from a moon of the giant to another planet: not one date from this one could be taken.</summary>
    [Fact]
    public void AMoonOfTheGiantCanBeLeftForAnotherPlanet()
    {
        var start = Round("Forge", TransferPlanner.PassingAltitude(System["Forge"]), 0, 0); var plan = TripPlanner.Plan(start, "Rust"); Assert.NotEmpty(plan.Options);
        var burn = TripPlanner.Leave(start, plan, plan.Options[0]); Assert.NotNull(burn);
        // Followed step by step, the burn really leads past Rust.
        var after = TransferPlanner.After(start.Here, start.Orbit!.Value, burn!.Node, start.Clock); var legs = TrajectoryPredictor.Predict(start.Here, after, start.Clock, new(burn.Node.Tick), 5, 2e8);
        Assert.Contains(legs, l => l.Body.Name == "Rust");
    }
}
