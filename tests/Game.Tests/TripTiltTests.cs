using System;
using System.Collections.Generic;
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

    /// <summary>Whatever date is offered can be taken, and costs what was said, from every orbit and to every neighbour. From the moons of the giant every other
    /// date came to nothing when it was picked, and some that did not cost half as much again.</summary>
    [Theory, MemberData(nameof(Everywhere))]
    public void ThePriceOnOfferIsThePriceOfTheBurn(string from)
    {
        // Nobody waits longer than this for an answer. From the farthest worlds it once took minutes.
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(60)); int offered = 0, none = 0; var wrong = new List<string>(); var here = System[from];
        foreach (double lean in new[] { 0.0, 90 })
            foreach (var to in Worlds.Where(b => b != here && b != PlanetOf(here) && (b.Parent == System.Root || b.Parent == here.Parent)))
            {
                var start = Round(from, TransferPlanner.PassingAltitude(here), lean, 20); var plan = TripPlanner.Plan(start, to.Name, cancel: patience.Token);
                // From the giant inwards the cost can fall all the way to the last day that is looked at, and then no date at all is offered.
                if (plan.Options.Count == 0) { output.WriteLine($"{from} to {to.Name}, leaning {lean}: {plan.Problem}"); none++; continue; }
                foreach (var option in plan.Options)
                {
                    var burn = TripPlanner.Leave(start, plan, option); offered++;
                    if (burn is null || Math.Abs(burn.DeltaV - option.LeaveDeltaV) > 1) wrong.Add($"{from} to {to.Name}, leaning {lean}: offered {option.LeaveDeltaV:0}, burn {burn?.DeltaV:0}");
                }
            }
        output.WriteLine($"{offered} dates"); Assert.True(wrong.Count == 0, $"{wrong.Count} of {offered} dates:\n{string.Join("\n", wrong)}"); Assert.True(offered >= 10, $"{offered}"); Assert.True(none <= 2, $"{none} worlds without a date");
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
