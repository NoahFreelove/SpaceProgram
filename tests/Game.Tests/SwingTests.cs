using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>Passing a world on purpose: to be thrown out towards another star, and to be caught at the other end.</summary>
public class SwingTests
{
    private static readonly ContentDatabase Content = ContentDatabase.LoadDefault();
    private static readonly WorldDefinition Kitchen = Content.Get<WorldDefinition>("systems", "kitchen");
    private static readonly Neighbour There = Heavens.Around(Content, Content.Get<WorldDefinition>("systems", "sol")).First(n => n.System == "kitchen");
    private static readonly FarStar Star = new("The Kitchen", There.Way, There.LightYears, By: "Visitor");
    internal static readonly Dictionary<string, string> Careers = Read();
    private static Dictionary<string, string> Read()
    { using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Saves", "careers.json.br")); using var text = new BrotliStream(file, CompressionMode.Decompress); return JsonSerializer.Deserialize<Dictionary<string, string>>(text)!; }

    /// <summary>In a low orbit at home, some day after the epilogue of a career that ended one way or another.</summary>
    private static TripStart After(string ending)
    {
        var c = Campaign.Load(Content, Careers[ending], out _); var flight = c.BeginFlight(new(c.Content.Parts.Catalog.Build(Content.Get<CraftDesign>("crafts", "postcard")), "Early"));
        var start = TripStart.Of(flight, beyond: Star)!; return start with { Orbit = TripPlanner.LowOrbit(start.Here, start.Clock.CurrentSeconds) };
    }

    /// <summary>Follows its path to a moment, or, without one, until the next world takes over.</summary>
    private static TripStart Coast(TripStart at, double until = double.PositiveInfinity)
    {
        while (true)
        {
            var clock = new SimClock(at.Clock.FixedDeltaTime, at.Clock.EpochSeconds); var next = TransferPlanner.Handover(at.Here, at.Orbit!.Value, at.Clock, at.Clock.TickCount); long stop = double.IsFinite(until) ? TransferPlanner.Tick(at.Clock, until) : long.MaxValue;
            if (next is { } n && n.Tick <= stop) { clock.Advance(n.Tick); at = at with { Here = n.Body, Orbit = n.Orbit, Clock = clock }; if (stop == long.MaxValue) return at; continue; }
            if (stop == long.MaxValue) return at; clock.Advance(stop); return at with { Clock = clock };
        }
    }
    private static TripStart Burn(TripStart at, PlannedBurn burn, double well = 1)
    { at = Coast(at, burn.AtSeconds); return at with { Orbit = TransferPlanner.After(at.Here, at.Orbit!.Value, burn.Node with { DeltaVPnr = burn.Node.DeltaVPnr * well }, at.Clock) }; }

    /// <summary>Does what the planner says until there is nothing left to do, and adds up what it takes.</summary>
    private static (TripStart End, TripPlan Last, double Spent, List<TripPlan> Told) Fly(TripStart at, string to, TripArrival arrival = TripArrival.Orbit, Func<TripStart, bool>? until = null, double well = 1)
    {
        double spent = 0; var told = new List<TripPlan>();
        for (int i = 0; i < 40; i++)
        {
            var plan = TripPlanner.Plan(at, to, arrival); told.Add(plan); if (until?.Invoke(at) == true || plan.Problem is not null) return (at, plan, spent, told);
            if (plan.Step == TripStep.Coast && plan.NextSeconds is { } next) at = Coast(at, next + 5); else if (plan.Step == TripStep.Correct && plan.Burn is { } push) { at = Burn(at, push, well); spent += push.DeltaV; } else return (at, plan, spent, told);
        }
        throw new InvalidOperationException("The planner never comes to an end: " + string.Join(", ", told.TakeLast(4).Select(p => $"{p.Step} {p.Burn?.DeltaV}")));
    }

    [Theory, InlineData("pushed Luna"), InlineData("brought them home"), InlineData("went to meet it")]
    public void TheVisitorThrowsACraftToAnotherStar(string ending)
    {
        var at = After(ending); var plan = TripPlanner.Plan(at, Star.Name); var past = Assert.Single(plan.Options, o => o.Past == "Visitor"); var straight = Assert.Single(plan.Options, o => o.Past is null); Assert.Equal(TripStep.Leave, plan.Step);
        // The whole point of the detour.
        Assert.InRange(past.LeaveDeltaV, 2900, 3400); Assert.True(straight.LeaveDeltaV > past.LeaveDeltaV + 1000); Assert.InRange(past.DepartureSeconds - at.Clock.CurrentSeconds, 0, 430 * Units.DaySeconds);
        var (end, last, spent, told) = Fly(Burn(at, past.Burn!), Star.Name); Assert.Equal(TripStep.Arrived, last.Step); Assert.True(spent < 15, $"{spent} m/s on the way"); Assert.Contains(told, p => p.Swing is { By: "Visitor", Now: not null });
        var way = last.Swing!.Leads!.Value; Assert.True(way.Suits(Star)); Assert.InRange(way.Off * 180 / Math.PI, 0, .4); Assert.InRange(way.Excess, 2500, 4500); Assert.Equal("Sun", end.Here.Name);
        // And what the planner says of the way out is what the way out is.
        var s = OrbitalMechanics.ToStateVectors(end.Orbit!.Value, end.Clock.CurrentSeconds + 3e9); Assert.InRange((s.Velocity.Normalized() - Star.Way).Length, 0, .012); Assert.InRange(s.Velocity.Length, way.Excess, way.Excess + 60);
    }

    [Fact]
    public void WithoutHelpItTakesOneLongBurn()
    {
        var at = After("pushed Luna") with { Beyond = Star with { By = null } }; var plan = TripPlanner.Plan(at, Star.Name); var road = Assert.Single(plan.Options); Assert.Null(road.Past);
        var (_, last, spent, _) = Fly(Burn(at, road.Burn!), Star.Name); Assert.Equal((TripStep.Arrived, 0.0), (last.Step, spent)); Assert.InRange(last.Swing!.Leads!.Value.Excess, 2950, 3050);
    }

    /// <summary>The same question has the same answer, to the last bit, however often it is asked and whether or not the career has been put away in between.</summary>
    [Fact]
    public void TheSameQuestionHasTheSameAnswer()
    {
        var first = TripPlanner.Plan(After("went to meet it"), Star.Name); var again = TripPlanner.Plan(After("went to meet it"), Star.Name); Assert.Equal(first.Options.Select(o => (o.DepartureSeconds, o.Burn)), again.Options.Select(o => (o.DepartureSeconds, o.Burn)));
        var one = Welcome.Find(Kitchen.Build(), There.Way, 3000, "Tureen", "Elevenses", 1.5e11, 1.2e8); Assert.NotNull(one); Assert.Equal(one, Welcome.Find(Kitchen.Build(), There.Way, 3000, "Tureen", "Elevenses", 1.5e11, 1.2e8));
    }

    /// <summary>Whatever goes wrong at the pass, the pilot is told where that leads and what can still be done about it.</summary>
    [Theory, InlineData(-1), InlineData(.05), InlineData(4)]
    public void AfterABadPassThereIsAPriceOrAWayOnAgain(double share)
    {
        // On the wrong side, so low that it is turned right round, and far too high.
        var start = After("went to meet it"); start = Coast(Burn(start, TripPlanner.Plan(start, Star.Name).Options.First(o => o.Past is not null).Burn!)); var beside = Fly(start, Star.Name, until: a => a.Here.Name == "Visitor").End; var by = beside.Here;
        // A little push twenty days before is all it takes to miss.
        double early = 20 * Units.DaySeconds, when = beside.Clock.CurrentSeconds - early; var (_, miss) = Swing.Coming(beside.Orbit!.Value); start = Fly(start, Star.Name, until: a => a.Here != a.Here.Centre || a.Clock.CurrentSeconds > when - 300 * Units.DaySeconds).End;
        var far = Coast(start, when); var s = OrbitalMechanics.ToStateVectors(far.Orbit!.Value, far.Clock.CurrentSeconds); var at = Coast(far with { Orbit = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + miss * ((share - 1) / early), far.Here.GravitationalParameter, far.Clock.CurrentSeconds) }); Assert.Equal(by.Name, at.Here.Name);
        var told = TripPlanner.Plan(at, Star.Name); Assert.Equal((null, TripStep.Correct), (told.Problem, told.Step)); Assert.False(told.Swing!.Done); Assert.NotNull(told.Burn); Assert.NotNull(told.Swing.Wanted); Assert.True(told.Burn.DeltaV > 20);
        // Nothing is done about it, and it goes by.
        at = Coast(at); Assert.Equal("Sun", at.Here.Name); var after = TripPlanner.Plan(at, Star.Name); Assert.Equal(TripStep.Correct, after.Step); Assert.Null(after.Problem); Assert.Null(after.Swing!.By); Assert.InRange(after.Burn!.DeltaV, 50, share == .05 ? 7000 : 2000);
        Assert.True(Swing.Beyond(Burn(at, after.Burn).Orbit!.Value, Star).Suits(Star));
    }

    /// <summary>A burn that ends a little early or late is put right for next to nothing.</summary>
    [Theory, InlineData(.998), InlineData(1.002)]
    public void ASloppyBurnIsPutRight(double well)
    {
        var at = After("brought them home"); var past = TripPlanner.Plan(at, Star.Name).Options.First(o => o.Past is not null); var (_, last, spent, _) = Fly(Burn(at, past.Burn!, well), Star.Name, well: .99);
        Assert.Equal(TripStep.Arrived, last.Step); Assert.InRange(spent, 1, 80);
    }

    [Theory, InlineData(2150), InlineData(3000), InlineData(3700), InlineData(4850)]
    public void TheBigWorldCatchesWhatComesFromOutside(double excess)
    {
        var system = Kitchen.Build(); var found = Welcome.Find(system, There.Way, excess, "Tureen", "Elevenses", 1.5e11, 1.2e8)!; Assert.InRange(found.Coming.Position.Length, 1.49e11, 1.51e11); Assert.True(Vec3d.Dot(found.Coming.Position, found.Coming.Velocity) < 0);
        var clock = new SimClock(.02, 0); clock.Advance(TransferPlanner.Tick(clock, found.AtSeconds)); var centre = system["Tureen"].Parent!;
        var at = new TripStart(system, clock, centre, OrbitalMechanics.FromStateVectors(found.Coming.Position, found.Coming.Velocity, centre.GravitationalParameter, clock.CurrentSeconds), system["Elevenses"]);
        // Left alone it is thrown out again.
        var alone = TrajectoryPredictor.Predict(centre, at.Orbit!.Value, clock, clock.Now, 4); Assert.Equal("Tureen", alone[1].Body.Name); Assert.True(alone[2].Elements.IsHyperbolic);
        var (end, last, spent, told) = Fly(at, "Elevenses", TripArrival.Air, a => a.Here.Name == "Elevenses"); Assert.Equal("Elevenses", end.Here.Name); Assert.Contains(told, p => p.Swing is { By: "Tureen", Star: null, Done: true });
        Assert.InRange(spent, 0, 320); Assert.InRange(Swing.Coming(end.Orbit!.Value).Approach.Length, 2500, 3500);
    }

    private static TripStart Arriving(double excess = 3000)
    {
        var system = Kitchen.Build(); var found = Welcome.Find(system, There.Way, excess, "Tureen", "Elevenses", 1.5e11, 1.2e8)!; var clock = new SimClock(.02, 0); clock.Advance(TransferPlanner.Tick(clock, found.AtSeconds)); var centre = system["Tureen"].Parent!;
        return new(system, clock, centre, OrbitalMechanics.FromStateVectors(found.Coming.Position, found.Coming.Velocity, centre.GravitationalParameter, clock.CurrentSeconds), system["Elevenses"]) { Abroad = true };
    }

    /// <summary>Too low leads through the air, and that is said as long as it can be helped. Too high it stays as well, but where everything else is dear to reach, and that is said too.</summary>
    [Theory, InlineData(.8, true), InlineData(2, false)]
    public void AClumsyCatchIsToldInTime(double share, bool low)
    {
        var start = Arriving(); var beside = Fly(start, "Elevenses", TripArrival.Air, a => a.Here.Name == "Tureen").End; var (_, miss) = Swing.Coming(beside.Orbit!.Value); double early = 20 * Units.DaySeconds;
        start = Fly(start, "Elevenses", TripArrival.Air, a => a.Clock.CurrentSeconds > beside.Clock.CurrentSeconds - 90 * Units.DaySeconds).End; var at = Coast(start, beside.Clock.CurrentSeconds - early); var s = OrbitalMechanics.ToStateVectors(at.Orbit!.Value, at.Clock.CurrentSeconds);
        at = at with { Orbit = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + miss * ((share - 1) / early), at.Here.GravitationalParameter, at.Clock.CurrentSeconds) };
        var told = TripPlanner.Plan(at, "Elevenses", TripArrival.Air); Assert.Equal((null, TripStep.Correct, low, false), (told.Problem, told.Step, told.Swing!.TooLow, told.Swing.Done)); Assert.True(low || told.Swing.Astray); Assert.InRange(told.Burn!.DeltaV, .3, 30);
        var good = TripPlanner.Plan(Coast(Burn(at, told.Burn), beside.Clock.CurrentSeconds - early + 5000), "Elevenses", TripArrival.Air); Assert.False(good.Swing!.TooLow || good.Swing.Astray);
    }

    /// <summary>There is nobody at the other end with a lamp: whatever comes down there comes down on a morning.</summary>
    [Fact]
    public void ItComesDownByDay()
    {
        var end = Fly(Arriving(), "Elevenses", TripArrival.Air, a => a.Here.Name == "Elevenses").End; var orbit = end.Orbit!.Value; double low = orbit.EpochSeconds - orbit.MeanAnomalyAtEpoch / orbit.MeanMotion; Vec3d up = OrbitalMechanics.ToStateVectors(orbit, low).Position.Normalized(), here = end.Here.AbsolutePosition(low);
        Assert.InRange(orbit.PeriapsisRadius - end.Here.Radius, 24000, 30000); foreach (var sun in end.System.Suns.Take(2)) Assert.InRange(Math.Asin(Vec3d.Dot(up, (sun.AbsolutePosition(low) - here).Normalized())) * 180 / Math.PI, 35, 75);
    }

    /// <summary>The bell and the ship come apart above the air. The ship is steered over it and a little later; the bell needs nobody, and one that cannot pay for a round orbit is offered a long one.</summary>
    [Fact]
    public void ShipAndBellPartAboveTheAir()
    {
        var at = Fly(Arriving(), "Elevenses", TripArrival.Air, a => a.Here.Name == "Elevenses").End; double low = at.Clock.CurrentSeconds + TripPlanner.TimeToPeriapsis(at.Orbit!.Value, at.Clock.CurrentSeconds)!.Value;
        var bell = TripPlanner.Plan(at with { DeltaV = 0, Beside = "ship" }, "Elevenses", TripArrival.Air); Assert.Equal((TripStep.Coast, true, "ship", null), (bell.Step, bell.Falls, bell.SteerFirst, bell.Burn)); Assert.Null(TripPlanner.Plan(at with { DeltaV = 0, Beside = "ship", Abroad = false }, "Elevenses", TripArrival.Air).SteerFirst);
        var ship = at with { DeltaV = 1800, Ahead = ("bell", low) }; var plan = TripPlanner.Plan(ship, "Elevenses", TripArrival.Air); Assert.Equal((TripStep.Correct, "bell"), (plan.Step, plan.GoneAhead)); Assert.InRange(plan.Burn!.DeltaV, 20, 150);
        ship = Burn(ship, plan.Burn); double later = ship.Clock.CurrentSeconds + TripPlanner.TimeToPeriapsis(ship.Orbit!.Value, ship.Clock.CurrentSeconds)!.Value; Assert.InRange(later - low, 600, 900); Assert.True(ship.Orbit.Value.PeriapsisRadius > ship.Here.AtmosphereTopRadius + 5000);
        Assert.Equal((TripStep.Coast, "bell"), (TripPlanner.Plan(ship, "Elevenses", TripArrival.Air).Step, TripPlanner.Plan(ship, "Elevenses", TripArrival.Air).GoneAhead));
        // The bell is down. What the ship has left decides how long an orbit it can stop in.
        ship = Coast(ship with { Ahead = null }, later - 900); var round = TripPlanner.Plan(ship with { DeltaV = 4000 }, "Elevenses").Burn!; var held = TripPlanner.Plan(ship, "Elevenses").Burn!; Assert.True(round.DeltaV > 1800); Assert.InRange(held.DeltaV, 1000, 1800);
        var stays = Burn(ship, held); Assert.True(stays.Steady); Assert.Equal(TripStep.Arrived, TripPlanner.Plan(stays with { DeltaV = 1800 - held.DeltaV }, "Elevenses").Step);
    }

    /// <summary>A craft that is not too fast, or has nothing to slow it down, is told the ordinary way.</summary>
    [Fact]
    public void NobodyIsSentRoundWithoutNeed()
    {
        var system = Kitchen.Build(); var clock = new SimClock(.02, 0); var centre = system["Tureen"].Parent!; var orbit = OrbitalMechanics.FromStateVectors(new(4e10, 0, 0), new(0, 0, -7000), centre.GravitationalParameter, 0);
        Assert.Null(SwingPlanner.Catcher(new(system, clock, centre, orbit, system["Elevenses"]), system["Elevenses"]));
        Assert.Null(TripPlanner.Plan(new(system, clock, centre, orbit, system["Elevenses"]), "Elevenses").Swing);
    }
}
