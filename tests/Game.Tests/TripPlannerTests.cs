using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Planning a trip: the way there, the dates on offer, what a craft can afford and what is said when it cannot.</summary>
public sealed class TripPlannerTests(ITestOutputHelper output)
{
    internal static FlightSession Orbiting(string craft = "sandpiper", LaunchKind launch = LaunchKind.Orbit) => new(TestWorld.Content, TestWorld.Content.Get<WorldDefinition>("systems", "sol"),
        new Game.Core.Campaigns.CampaignContent(TestWorld.Content).Parts.Catalog.Build(TestWorld.Content.Get<CraftDesign>("crafts", craft)), launch);

    [Theory]
    [InlineData("Terra", "Luna", "Terra>Luna")]
    [InlineData("Terra", "Rust", "Terra=Rust")]
    [InlineData("Terra", "Forge", "Terra=Goliath, Goliath>Forge")]
    [InlineData("Luna", "Terra", "Luna<Terra")]
    [InlineData("Luna", "Dray", "Luna<Terra, Terra=Rust, Rust>Dray")]
    [InlineData("Forge", "Rime", "Forge=Rime")]
    [InlineData("Sun", "Pebble", "Sun>Rust, Rust>Pebble")]
    [InlineData("Rust", "Rust", "")]
    public void TheWayLeadsThroughTheFamily(string from, string to, string way)
    {
        var system = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build();
        Assert.Equal(way, string.Join(", ", TripPlanner.Route(system[from], system[to]).Select(h => $"{h.From}{h.Kind switch { TripHopKind.ToMoon => '>', TripHopKind.ToPlanet => '<', _ => '=' }}{h.To}")));
    }

    [Fact]
    public void ACopyOfTheSystemStandsOnItsOwn()
    {
        var flight = Orbiting(); var copy = flight.System.Copy();
        Assert.Equal(flight.System.Bodies.Select(b => b.Name).Order(), copy.Bodies.Select(b => b.Name).Order());
        foreach (var body in flight.System.Bodies)
        {
            var twin = copy[body.Name]; Assert.NotSame(body, twin); Assert.Equal(body.Parent?.Name, twin.Parent?.Name); Assert.Equal(body.Children.Select(c => c.Name), twin.Children.Select(c => c.Name));
            Assert.Equal((body.SoiRadius, body.PhysicsAltitude, body.Radius, body.GravitationalParameter), (twin.SoiRadius, twin.PhysicsAltitude, twin.Radius, twin.GravitationalParameter));
            Assert.Equal(body.AbsoluteState(123456789.02), twin.AbsoluteState(123456789.02));
        }
    }

    /// <summary>Whoever has just been caught by a big planet is on a long orbit, and the straight line to the next moon may lead through the planet.</summary>
    [Theory] [InlineData("Forge")] [InlineData("Morsel")]
    public void NobodyIsSentThroughAPlanet(string moon)
    {
        var system = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build(); var goliath = system["Goliath"]; double air = goliath.PhysicsEntryRadius, dearest = 0;
        for (int i = 0; i < 24; i++)
        {
            var clock = new SimClock(.02); if (i > 0) clock.Advance((long)(i * 7300 / .02)); double low = goliath.Radius + 1.02e6, high = goliath.Radius + 1.9e7;
            var orbit = new OrbitalElements((low + high) / 2, (high - low) / (high + low), .06, 0, 0, i * 2.4 % (2 * Math.PI), 0, goliath.GravitationalParameter);
            var plan = TripPlanner.Plan(new(system, clock, goliath, orbit, system["Terra"]), moon); Assert.Null(plan.Problem); if (plan.Burn is not { } burn) continue;
            var s = OrbitalMechanics.ToStateVectors(orbit, burn.AtSeconds); var after = OrbitalMechanics.FromStateVectors(s.Position, s.Velocity + ManeuverFrame.ToInertial(burn.Node.DeltaVPnr, s), goliath.GravitationalParameter, burn.AtSeconds);
            double toLow = OrbitalMechanics.Wrap2Pi(-after.MeanAnomalyAt(burn.AtSeconds)) / after.MeanMotion; dearest = Math.Max(dearest, burn.DeltaV);
            Assert.False(after.PeriapsisRadius < air && burn.AtSeconds + toLow < burn.ArrivalSeconds, $"start {i}: {burn.DeltaV:0} m/s, down to {(after.PeriapsisRadius - goliath.Radius) / 1000:0} km");
        }
        output.WriteLine($"{moon}: {dearest:0} m/s at most"); Assert.InRange(dearest, 100, 1300);
    }

    /// <summary>Arriving fast while the moon is round the other side, no push leads to it. Nothing but that was said, and the trip was at an end.</summary>
    [Theory] [InlineData("Luna")] [InlineData("Dray")]
    public void WhoArrivesAtTheWrongMomentStopsAtThePlanetFirst(string name)
    {
        var system = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build(); var moon = system[name]; var planet = moon.Parent!; double mu = planet.GravitationalParameter; var random = new Random(4); int stopped = 0;
        for (int i = 0; i < 40; i++)
        {
            double fast = 400 + 2500 * random.NextDouble(), a = -mu / (fast * fast), low = moon.Orbit!.Value.SemiMajorAxis * (.92 + .16 * random.NextDouble()), e = 1 - low / a, h = Math.Acosh((1 - .98 * planet.SoiRadius / a) / e);
            var clock = new SimClock(.02); clock.Advance((long)(random.NextDouble() * 5e8)); var orbit = new OrbitalElements(a, e, .3 * random.NextDouble(), 6 * random.NextDouble(), 6 * random.NextDouble(), h - e * Math.Sinh(h), clock.CurrentSeconds, mu);
            var plan = TripPlanner.Plan(new(system, clock, planet, orbit, system["Terra"]), name); Assert.True(plan.Problem is null, $"arrival {i} at {fast:0} m/s: {plan.Problem}"); if (plan.Step != TripStep.Settle) continue;
            var after = TransferPlanner.After(planet, orbit, plan.Burn!.Node, clock); clock.Advance(plan.Burn.Node.Tick + 10 - clock.TickCount); var next = TripPlanner.Plan(new(system, clock, planet, after, system["Terra"]), name);
            Assert.Equal(TripStep.Leave, next.Step); Assert.InRange(Assert.Single(next.Options).LeaveDeltaV, 1, 600); stopped++;
        }
        output.WriteLine($"{stopped} of 40 had to stop first"); Assert.InRange(stopped, 1, 25);
    }

    /// <summary>The way to a moon from a high orbit is itself nearly round. It was taken for an orbit to leave from, and the same burn was asked for again and again.</summary>
    [Fact]
    public void WhoHasLeftForAMoonIsOnTheWayThere()
    {
        var system = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build(); int asked = 0;
        foreach (var moon in system.Bodies.Where(b => b.Parent?.Parent is not null))
            foreach (double height in new[] { 0, .4, .7, 1, 1.4 })
            {
                var planet = moon.Parent!; double low = TransferEstimates.LowOrbitRadius(planet), far = moon.Orbit!.Value.SemiMajorAxis * height, r = Math.Max(low, far); if (r > .8 * planet.SoiRadius || height > 0 && far < 1.2 * low) continue;
                var clock = new SimClock(.02); clock.Advance(50_000_000); var orbit = new OrbitalElements(r, 0, .02, 0, 0, 1, clock.CurrentSeconds, planet.GravitationalParameter); var plan = TripPlanner.Plan(new(system, clock, planet, orbit, system["Terra"]), moon.Name);
                if (plan.Burn is not { } burn) { Assert.Contains(plan.Step, new[] { TripStep.Coast, TripStep.Stop }); continue; }
                var after = TransferPlanner.After(planet, orbit, burn.Node, clock); clock.Advance(burn.Node.Tick + 10 - clock.TickCount); var next = TripPlanner.Plan(new(system, clock, planet, after, system["Terra"]), moon.Name); asked++;
                Assert.True(next.Step is TripStep.Coast or TripStep.Stop or TripStep.Correct, $"{planet.Name} to {moon.Name} from {r / 1000:0} km: {plan.Step} {burn.DeltaV:0} m/s, then {next.Step} {next.Burn?.DeltaV:0} m/s");
            }
        output.WriteLine($"{asked} ways"); Assert.True(asked > 25);
    }

    [Fact]
    public void EveryWorldCanBeAskedForAndGetsAnAnswer()
    {
        var flight = Orbiting(); var craft = TripCraft.Of(flight); var calendar = Calendar.For(flight.System, flight.World);
        foreach (var body in flight.System.Bodies.Where(b => b.Parent is not null && b.Name != "Terra"))
        {
            var start = TripStart.Of(flight)!; var watch = Stopwatch.StartNew(); var plan = TripPlanner.Plan(start, body.Name); double ms = watch.Elapsed.TotalMilliseconds;
            Assert.Null(plan.Problem); Assert.Equal(TripStep.Leave, plan.Step); Assert.NotEmpty(plan.Options);
            var judged = TripAdvice.Judge(plan, plan.Options[0], craft, calendar);
            output.WriteLine($"{body.Name,-8} {ms,5:0} ms  {string.Join(" | ", plan.Options.Select(o => $"{calendar.Day(o.DepartureSeconds)} +{calendar.Duration(o.FlightSeconds)} go {o.LeaveDeltaV:0} stop {o.StopDeltaV:0}"))} home {plan.Options[0].HomeDeltaV:0} land {plan.LandingDeltaV:0}");
            output.WriteLine($"         {judged.Verdict} {string.Join(" ", judged.Help)}");
            Assert.All(plan.Options, o => { Assert.InRange(o.LeaveDeltaV, 100, 6000); Assert.InRange(o.StopDeltaV, 1, 9000); Assert.True(o.DepartureSeconds >= flight.Clock.CurrentSeconds); });
            Assert.Equal(plan.Options.OrderBy(o => o.DepartureSeconds), plan.Options);
        }
    }

    [Fact]
    public void ASearchThatFailsSaysSoAndIsOver()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); var failures = new System.Collections.Generic.List<Exception>(); desk.Failed += failures.Add;
        var planner = desk.Planner; desk.Planner = (_, _, _, _, _) => throw new DivideByZeroException();
        desk.Go("Rust"); desk.Update(flight); Assert.True(desk.Searching);
        // Its thread may have to wait for the searches of the other tests.
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); waited.Elapsed.TotalSeconds < 120 && desk.Searching;) { System.Threading.Thread.Sleep(5); desk.Update(flight); }
        Assert.False(desk.Searching); Assert.Null(desk.Plan); Assert.NotNull(desk.Problem); Assert.IsType<DivideByZeroException>(Assert.Single(failures));
        desk.Update(flight); desk.Update(flight); Assert.False(desk.Searching); Assert.Single(failures);
        desk.Planner = planner; desk.Go("Luna"); desk.Finish(flight); Assert.NotNull(desk.Plan); Assert.Null(desk.Problem);
    }

    [Fact]
    public void WindowsAreAboutAsGoodAsTheBestOne()
    {
        var system = TestWorld.Content.Get<WorldDefinition>("systems", "sol").Build(); var terra = system["Terra"];
        foreach (string name in new[] { "Veil", "Rust", "Anvil", "Goliath" })
        {
            var calendar = TransferPlanner.Calendar(terra, system[name], 0)!; var single = TransferPlanner.NextWindow(terra, system[name], 0)!;
            Assert.InRange(calendar.Windows.Count, 3, 5); Assert.True(calendar.Windows.Min(w => w.EjectionDeltaV + w.CaptureDeltaV) < 1.03 * single.TotalDeltaV);
            // The chart and the list tell the same story: every window sits at the bottom of a dip.
            foreach (var w in calendar.Windows)
            {
                double reach = .1 * (calendar.Costs[^1].DepartureSeconds - calendar.Costs[0].DepartureSeconds) / 4; var around = calendar.Costs.Where(c => Math.Abs(c.DepartureSeconds - w.DepartureSeconds) < reach).ToArray();
                Assert.Contains(around, c => c.DeltaV == w.TotalDeltaV); Assert.True(around.Min(c => c.DeltaV) > .93 * w.TotalDeltaV, $"{name}: {around.Min(c => c.DeltaV):0} near {w.TotalDeltaV:0}");
            }
        }
    }

    [Fact]
    public void ASearchCanBeCalledOff()
    {
        var start = TripStart.Of(Orbiting())!; using var stop = new CancellationTokenSource(); int reports = 0;
        var progress = new Counter(() => { if (++reports == 20) stop.Cancel(); });
        Assert.Throws<OperationCanceledException>(() => TripPlanner.Plan(start, "Rust", progress: progress, cancel: stop.Token)); Assert.Equal(20, reports);
    }
    private sealed class Counter(Action seen) : IProgress<double> { public void Report(double value) => seen(); }

    [Fact]
    public void ThePadTellsTheCostsWithoutOfferingABurn()
    {
        var flight = TestWorld.Flight(); var plan = TripPlanner.Plan(TripStart.Of(flight)!, "Luna"); Assert.Equal(TripStep.Launch, plan.Step); Assert.Null(plan.Burn);
        Assert.InRange(plan.AscentDeltaV, 2900, 3600); Assert.InRange(Assert.Single(plan.Options).LeaveDeltaV, 780, 960);
    }

    // ---- the desk: searching while the flight goes on -------------------

    [Fact]
    public void TheFlightNeverWaitsForTheSearch()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); desk.Go("Goliath"); desk.Update(flight); desk.Go("Veil"); // warmed up, and called off
        // Other tests share the machine and the garbage collector, and either can stop this thread for a moment. A search that ran
        // on this thread would stop it every time, for hundreds of milliseconds, so the best of three attempts tells them apart.
        double best = double.MaxValue;
        for (int attempt = 0; attempt < 3 && best > 8; attempt++)
        {
            if (attempt > 0) { desk.Go("Goliath"); desk.Update(flight); desk.Go("Veil"); }
            double worst = 0, last = 0; int frames = 0; var watch = Stopwatch.StartNew();
            do
            {
                flight.Tick(); double before = watch.Elapsed.TotalMilliseconds; desk.Update(flight); worst = Math.Max(worst, watch.Elapsed.TotalMilliseconds - before);
                Assert.InRange(desk.Progress, last, 1); last = desk.Progress; frames++; Thread.Sleep(1);
            }
            while (desk.Searching && watch.Elapsed.TotalSeconds < 30);
            output.WriteLine($"{watch.Elapsed.TotalMilliseconds:0} ms over {frames} frames, longest pause {worst:0.00} ms");
            Assert.Equal("Veil", desk.Plan!.To); Assert.True(frames > 5); best = Math.Min(best, worst);
        }
        Assert.InRange(best, 0, 8);
    }

    [Fact]
    public void AnotherDestinationPutsTheOldSearchAway()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); desk.Go("Rust"); desk.Update(flight); desk.Go("Luna"); Assert.Null(desk.Plan); desk.Finish(flight);
        Assert.Equal("Luna", desk.Plan!.To); desk.Go(null); desk.Finish(flight); Assert.False(desk.Searching); Assert.Null(desk.Plan);
    }

    [Fact]
    public void AnAnswerStandsUntilSomethingChanges()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); desk.Go("Rust"); desk.Finish(flight); var first = desk.Plan;
        for (int i = 0; i < 200; i++) { flight.Tick(); desk.Finish(flight); } Assert.Same(first, desk.Plan);
        // A burn makes another orbit, but the answer is not worked out sixty times a second while the engine runs.
        flight.Stage(); flight.Controls.Throttle = 1; for (int i = 0; i < 300; i++) { flight.Tick(); desk.Update(flight); }
        Assert.True(desk.Outdated); Assert.Same(first, desk.Plan); flight.Controls.Throttle = 0; while (flight.Telemetry.ThrustNewtons > 0) flight.Tick(); desk.Finish(flight); Assert.NotSame(first, desk.Plan);
    }

    [Fact]
    public void ASearchGetsDoneWhileTheAirKeepsChangingTheOrbit()
    {
        var flight = Orbiting(launch: LaunchKind.Descent);
        using var desk = new TripDesk(); desk.Go("Rust"); var watch = Stopwatch.StartNew();
        while (desk.Plan is null && watch.Elapsed.TotalSeconds < 120) { flight.Tick(); desk.Update(flight); Thread.Sleep(1); }   // a second, unless the machine is busy
        Assert.Equal(TripStep.Launch, desk.Plan!.Step); Assert.NotEmpty(desk.Plan.Options);
    }

    [Fact]
    public void AcceptingADatePlansTheBurnThatGetsThere()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); PlannedBurn? told = null; desk.BurnPlaced += b => told = b; desk.Go("Veil"); desk.Finish(flight); var option = desk.Plan!.Options[1];
        desk.Accept(flight, option); Assert.False(desk.Preparing);
        var node = Assert.Single(flight.Plan.Nodes); Assert.Equal(told!.Node.Tick, node.Tick); Assert.InRange(told.AtSeconds - option.DepartureSeconds, -21600, 2 * 21600); Assert.Equal(option.LeaveDeltaV, told.DeltaV);
        var ahead = TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, flight.Telemetry.Orbit!.Elements, flight.Clock, flight.Plan.Nodes);
        Assert.Contains(ahead.Legs, l => l.AfterNode == 0 && l.Body.Name == "Veil");
    }

    /// <summary>Most ways to Luna come by a second time a few weeks later. The panel once told how high that one was: 1,883 km, for a burn that passed 22 km over the ground.</summary>
    [Fact]
    public void TheFirstPassIsTheOneThatCounts()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); desk.Go("Luna"); desk.Finish(flight); desk.Accept(flight, desk.Plan!.Options[0]); desk.Finish(flight); var node = Assert.Single(flight.Plan.Nodes); int twice = 0;
        for (int i = -60; i <= 60; i++)
        {
            var other = node with { DeltaVPnr = node.DeltaVPnr * (1 + i * .0004) }; var ahead = TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, flight.Telemetry.Orbit!.Elements, flight.Clock, [other]);
            var passes = ahead.Legs.Where(l => l.AfterNode == 0 && l.Body.Name == "Luna").ToArray(); if (passes.Length > 1) twice++; Assert.Same(passes.FirstOrDefault(), ahead.Arrival("Luna"));
        }
        Assert.True(twice > 0);
    }

    /// <summary>A change too small for new dates still puts the craft elsewhere on its orbit a hundred turns later. The burn has to be for the orbit it is on.</summary>
    [Fact]
    public void ADateIsWorkedOutAgainForAnOrbitThatHasChangedALittle()
    {
        var flight = Orbiting(); using var desk = new TripDesk(); desk.Go("Veil"); desk.Finish(flight); var plan = desk.Plan!; var option = plan.Options[1]; var before = flight.Telemetry.Orbit!.Elements;
        flight.Controls.Rcs = true; flight.Controls.Translate = new(1, 0, 0); for (int i = 0; i < 4; i++) flight.Tick(); flight.Controls.Translate = Vec3d.Zero; flight.Controls.Rcs = false; do flight.Tick(); while (flight.Telemetry.ThrustNewtons > 0); desk.Finish(flight);
        Assert.Same(plan, desk.Plan); Assert.NotEqual(before, flight.Telemetry.Orbit!.Elements); double turns = (option.DepartureSeconds - flight.Clock.CurrentSeconds) / before.Period;
        desk.Accept(flight, option); Assert.True(desk.Preparing); desk.Finish(flight); var node = Assert.Single(flight.Plan.Nodes); double later = (node.Tick - option.Burn!.Node.Tick) * flight.Clock.FixedDeltaTime;
        output.WriteLine($"{turns:0} turns ahead, the burn is {later:0.0} s later"); Assert.InRange(later, 5, 200);
        var ahead = TrajectoryPlan.Predict(flight.System, flight.Vessel.Parent, flight.Telemetry.Orbit!.Elements, flight.Clock, flight.Plan.Nodes); Assert.Contains(ahead.Legs, l => l.AfterNode == 0 && l.Body.Name == "Veil");
    }

    // ---- what a craft can afford ----------------------------------------

    private static readonly TripOption Now = new(1000, 9000, 1000, 600, 500), Later = new(5e6, 9000, 700, 600, 500);
    private static TripPlan Trip(TripArrival arrival = TripArrival.Orbit) => new() { From = "Terra", To = "Rust", Step = TripStep.Leave, Options = [Now, Later], Air = true, Arrival = arrival };
    private static TripJudgement Ask(double deltaV, bool shield = false, TripArrival arrival = TripArrival.Orbit) => TripAdvice.Judge(Trip(arrival), Now, new(deltaV, 2000, 3000, shield), new(21600, 426));

    [Theory, InlineData(900, TripReach.TooFar), InlineData(1100, TripReach.PassBy), InlineData(1700, TripReach.OneWay), InlineData(2200, TripReach.ThereAndBack)]
    public void WhatACraftCanDoIsSaidPlainly(double deltaV, TripReach reach)
    {
        var told = Ask(deltaV); Assert.Equal(reach, told.Reach); Assert.DoesNotContain("NaN", told.Verdict); Assert.Equal(reach == TripReach.ThereAndBack, told.Help.Count == 0); output.WriteLine($"{told.Verdict} {string.Join(" ", told.Help)}");
    }

    [Fact]
    public void HelpSaysWhatWouldActuallyHelp()
    {
        Assert.Contains(Ask(900).Help, h => h.StartsWith("Wait for year 1, day 232", StringComparison.Ordinal)); Assert.Contains(Ask(1100).Help, h => h.StartsWith("Bring a heat shield", StringComparison.Ordinal));
        Assert.Contains(Ask(1100, shield: true).Help, h => h.StartsWith("Let the air at Rust", StringComparison.Ordinal)); Assert.Equal(TripReach.OneWay, Ask(1100, true, TripArrival.Air).Reach);
        // 130 m/s short of leaving with two tonnes on the last stage: 2000 (e^(130/3000) - 1) = 88.6 kg.
        Assert.Contains(Ask(900).Help, h => h.Contains("at least 90 kg", StringComparison.Ordinal)); Assert.Contains(TripAdvice.Judge(Trip(), Now, new(0, 500, 0, false), new(21600, 426)).Help, h => h.Contains("needs an engine", StringComparison.Ordinal));
    }
}
