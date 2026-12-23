using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Core.World;
using Game.Craft;

namespace Game.Tests;

// At the controls: which craft goes where, and what is done with it when it gets there.
internal sealed partial class CareerPlayer
{
    private FlightSession? F; private Autopilot P = null!; private bool _comesBack; private string _measured = ""; private int _sinceLook; private bool _asked; private Sortie? _sortie;
    private FlightTelemetry T => F!.Telemetry;
    private bool Lost => T.Condition == HullCondition.Destroyed;

    /// <param name="Missions">Any of these on the board makes it worth flying.</param>
    /// <param name="Draw">The craft, which may need parts nobody has yet.</param>
    /// <param name="Go">Flies it. False when it did not come off.</param>
    /// <param name="Returns">What was measured is carried home instead of being sent by radio.</param>
    private sealed record Sortie(string Id, string[] Missions, Func<CareerPlayer, CraftDesign?> Draw, Func<CareerPlayer, bool> Go, int Crew = 0, bool Engineer = false, bool Returns = false)
    {
        internal bool Wants(CareerPlayer p) => !Unless(p) && Missions.Any(m => p.C.State.Active.TryGetValue(m, out var a) && !a.Fulfilled);
        internal Func<Mission, bool> Suits { get; init; } = _ => true;
        /// <summary>A craft of ours that is already out there and will do.</summary>
        internal Func<VesselRecord, bool> Waiting { get; init; } = _ => false;
        internal Func<CareerPlayer, bool> Unless { get; init; } = _ => false;
        /// <summary>When it can leave, in campaign seconds.</summary>
        internal Func<CareerPlayer, double> From { get; init; } = _ => 0;
    }

    private static readonly Sortie[] Sorties =
    [
        new("hop", ["first-hop"], p => p.Stock("shuttlecock"), p => p.Hop(), Returns: true),
        new("to the edge", ["sound-barrier", "seventy-kilometres"], p => p.Stock("firefly"), p => p.Hop(), Returns: true),
        new("thermometer", ["bring-it-back"], p => p.Stock("firefly"), p => p.Hop(), Returns: true),
        new("first orbit", ["sideways"], p => p.Stock("postcard"), p => p.Orbit()),
        new("capsule", ["somebody-in-it"], p => p.Stock("perch"), p => p.Orbit() && p.Laps("somebody-in-it") && p.P.Return(), Crew: 1, Returns: true),
        new("fetch", ["go-back-for-it"], p => p.Stock("boomerang"), p => p.Orbit() && p.Fetch()),
        new("lookout", ["first-light"], p => p.Stock("postcard"), p => p.Orbit() && p.WaitFor("first-light", 50)),

        new("round Luna", ["round-the-back"], p => p.Stock("gnat"), p => p.Orbit() && p.PastLuna()),
        new("steep orbit", ["the-long-look"], p => p.Stock("gnat"), p => p.Orbit() && p.P.ToMoon("Luna") && p.P.Tilt(65) && p.WaitFor("the-long-look", 50)),
        new("hammer", ["ring-the-bell"], p => p.Stock("gnat"), p => p.Orbit() && p.Hit("Luna") && p.Finished("ring-the-bell")),
        new("feet on Luna", ["soft-hands"], p => p.Stock("mosquito"), p => p.LandOnLuna(0) && p.Settled("soft-hands")),
        new("crew to Luna", ["cass-down-there"], p => p.Stock("lunar-ferry"), p => p.LandOnLuna(0) && p.Sample() && p.HomeFromLuna(), Crew: 1, Returns: true),
        new("cupboard", ["a-cup-of-sugar"], p => p.Stock("pantry"), p => p.Orbit(130000) && p.Shelve()) { Unless = p => p.Shelf is not null },
        new("a cup of sugar", ["a-cup-of-sugar"], p => p.Stock("calling-card"), p => p.Orbit(90000) && p.Borrow(), Crew: 1, Returns: true) { Unless = p => p.Shelf is null },
        new("lookout at Luna", ["weather-station"], p => p.Stock("gnat"), p => (p.T.BodyName == "Luna" || p.Orbit() && p.P.Burn(SasMode.Prograde, () => p.P.Apoapsis > 4.2e6)) && p.WaitFor("weather-station", 10000)) { Waiting = v => v.Body == "Luna" && !v.Landed },
        new("far side", ["working-backwards"], p => p.Stock("mosquito"), p => p.LandOnLuna(180) && p.Settled("working-backwards")),
        new("the hut", ["somewhere-to-put-the-kettle"], p => p.Stock("omnibus"), p => p.LandOnLuna(20) && p.WaitFor("somewhere-to-put-the-kettle", 50), Crew: 3),

        new("past Rust", ["postcards-from-rust"], p => p.Stock("sandpiper"), p => p.Orbit(97000) && p.P.Voyage("Rust", 60000) && p.P.Settle("Rust", 60000)),
        new("down on Rust", ["combed-sand"], p => p.Stock("sandpiper"), p => (p.T.BodyName == "Rust" || p.Orbit(97000) && p.P.Voyage("Rust", 60000) && p.P.Settle("Rust", 60000)) && p.P.Land() && p.Settled("combed-sand")) { Waiting = v => v.Body == "Rust" && !v.Landed },
        new("a stone on a string", ["into-the-kettle"], p => p.Stock("plumb-line"), p => p.Orbit(97000) && p.P.Voyage("Veil", 200000) && p.P.Settle("Veil", 200000) && p.LetGo()),
        new("Cinder's watch", ["forty-one-seconds"], p => p.Stock("long-letter"), p => (p.T.BodyName == "Veil" ? p.OnTo("Cinder", 1e6) : p.Orbit(97000) && p.P.Voyage("Cinder", 1e6)) && p.WaitFor("forty-one-seconds", 10000)) { Waiting = v => v.Body == "Veil" && !v.Landed },
        new("Goliath", ["the-big-one"], p => p.Stock("long-letter"), p => p.Orbit(97000) && p.P.Voyage("Goliath", 1e6) && p.Stay("Goliath", 1e6, 1.9e7) && p.Settled("the-big-one")),
        new("a moon breaks", ["weather-at-goliath"], p => p.Stock("postcard"), p => (p.T.BodyName == "Goliath" || p.Orbit()) && p.WaitFor("weather-at-goliath", p.T.BodyName == "Goliath" ? 1000 : 50)) { Waiting = v => v.Body == "Goliath" },
        new("the larger piece", ["crumb"], p => p.Stock("long-letter"), p => (p.T.BodyName == "Goliath" || p.Orbit(97000) && p.P.Voyage("Goliath", 1e6) && p.Stay("Goliath", 1e6, 1.9e7)) && p.ToCrumb()) { Waiting = v => v.Body == "Goliath", Unless = p => p.C.State.Act > 3 },
        new("the scales", ["past-the-last-light"], p => p.Stock("steelyard"), p => p.Orbit(130000) && p.Shelve()) { Unless = p => p._clumsiness > 0 || p.Scales is not null },
        new("the horse", ["past-the-last-light"], p => p.Stock("clydesdale"), p => p.Orbit(90000) && p.Push()) { Unless = p => p._clumsiness > 0 || p.Scales is null },
        new("Sable, light", ["past-the-last-light"], p => p.Stock("long-letter"), p => p.Orbit(97000) && p.P.Voyage("Sable", 1e6) && p.Settled("past-the-last-light")) { Unless = p => p._clumsiness <= 0 },

        new("long exposure", ["first-sight"], p => p.Stock("postcard"), p => p.Orbit() && p.P.Burn(SasMode.Prograde, () => p.P.Apoapsis > 420000) && p.P.Coast(() => p.T.AltitudeDatum > 350000, 50) && p.Settled("first-sight")),
        new("the Heel", ["the-heel"], p => p.Stock("sandpiper"), p => p.LandOnLuna(90) && p.Settled("the-heel")),
        new("one arm", ["one-arm", "the-other-arm"], p => p.Stock("percheron"), p => p.LandOnLuna(90) && p.Settled("one-arm", "the-other-arm")),
        new("the lever", ["one-metre-per-second"], p => p.Stock("lunar-ferry"), p => p.LandOnLuna(90) && p.Settled("one-metre-per-second") && p.HomeFromLuna(), Crew: 1, Engineer: true, Returns: true),
        new("three seats", ["three-seats"], p => p.Stock("omnibus"), p => p.LandOnLuna(20) && p.HomeFromLuna(), Returns: true),
        new("album", ["on-paper"], p => p.Stock("sandpiper"), p => p.Album()) { Unless = p => p.Checked("on-paper", 0) },
        new("a stone", ["on-paper"], p => p.Stock("lunar-ferry"), p => p.LandOnLuna(40) && p.Sample() && p.HomeFromLuna(), Crew: 1, Returns: true) { Unless = p => !p.Checked("on-paper", 0) },
        new("listening post", ["through-the-gap"], p => p.Stock("gnat"), p => p.Orbit() && p.P.Burn(SasMode.Prograde, () => p.P.Apoapsis > 1.5e7) && p.P.Coast(() => p.T.AltitudeDatum > 1.42e7, 1000) && p.Settled("through-the-gap")),
        new("a window seat", ["one-spare-seat"], p => p.Stock("charabanc"), p => p.Orbit() && p.Laps("one-spare-seat") && p.P.Return(), Crew: 1, Returns: true),
        new("to the Visitor", ["alongside"], p => p.Stock("long-letter"), p => p.Alongside()) { From = p => p.VisitorDay(225) },
        new("the last hop", ["still-a-direction"], p => p.Stock("perch"), p => p.LastHop(), Crew: 1, Returns: true),
    ];
    /// <summary>Paid work this player knows how to do with what is in the shed anyway.</summary>
    private static readonly Sortie[] Contracts =
    [
        new("thrift", [], p => p.Stock("postcard"), p => p.Orbit()),
        new("relay", [], p => p.Stock("gnat"), p => p.Orbit() && p.Relay()),
        new("lunch-in-orbit", [], p => p.Stock("perch"), p => p.Orbit() && p.Laps(p._offer!.Id) && p.P.Return(), Crew: 1, Returns: true),
        new("sounding", [], p => p.Stock("firefly"), p => p.Hop(), Returns: true) { Suits = m => m.Objectives[^1].Text.Contains("30 km", StringComparison.Ordinal) || m.Objectives[^1].Text.Contains("50 km", StringComparison.Ordinal) || m.Objectives[^1].Text.Contains("70 km", StringComparison.Ordinal) },
        new("airshow", [], p => p.Stock("firefly"), p => p.Hop(), Returns: true),
        new("luna-freight", [], p => p.Stock("mosquito"), p => p.LandOnLuna(20)),
    ];

    private Autopilot Pilot(FlightSession flight)
    {
        flight.EventRaised += e =>
        { if (e.Kind == FlightEventKind.WarpLimited && e.Message.Contains("flying low", StringComparison.Ordinal)) HeldBack[e.Message] = HeldBack.GetValueOrDefault(e.Message) + FlightSession.TickSeconds; };
        return new(flight) { Watch = _ => { C.Observe(flight); Measure(); Slip(); }, Called = () => _called, Detour = Weigh };
    }
    /// <summary>Seconds at the controls lost to a time warp that something else held back, by what it was.</summary>
    internal readonly Dictionary<string, double> HeldBack = new(StringComparer.Ordinal);


    private void Fly(Sortie s, CraftDesign design)
    {
        var crew = C.Roster.Where(c => c.Status == CrewStatus.Ready).OrderBy(c => s.Engineer && c.Role != CrewRole.Engineer).ThenBy(c => c.Role != CrewRole.Pilot).ThenByDescending(c => c.Level).Take(s.Crew).Select(c => c.Id).ToArray();
        string name = C.UnusedName(design.Name); var request = new FlightRequest(C.Content.Parts.Catalog.Build(design), name, crew); var plan = C.PlanFlight(request);
        double day = Today, played = C.State.PlayedSeconds; int act = C.State.Act; var there = Ready(s); if (there is not null) { name = there.Name; crew = there.Crew; }
        Write($"{Flights.Count + 1,3}. day {day:0.0}, act {act}: {name} for {string.Join(", ", C.ActiveMissions.Where(m => s.Missions.Contains(m.Id) || m == _offer).Select(m => m.Title))}. {(there is null ? $"{plan.Cost:N0} of {C.State.Funds:N0} cr" : $"back to the controls at {there.Body}")}{(crew.Length > 0 ? $", aboard {string.Join(", ", crew)}" : "")}");
        if (there is null) foreach (string w in plan.Warnings) Write($"        (hangar) {w}");
        F = there is null ? C.BeginFlight(request) : C.ResumeFlight(name); P = Pilot(F); _comesBack = s.Returns; _measured = ""; _sortie = s; _called = false; _refused.Clear(); int gone = Passed.Count; _clumsy = _dice.NextDouble() < _clumsiness; _passed.Clear(); _slipped = ""; Listen();
        bool went = s.Go(this); foreach (string line in P.Journal) Write("        - " + line);
        bool empty = there is not null && !went && !Lost && T.TotalDeltaV < 100;
        if (!went) { Write($"        - gave up: {T.Condition}, {T.Situation} at {T.BodyName}, {T.AltitudeDatum:N0} m, {T.SurfaceSpeed:N0} m/s, {T.TotalDeltaV:N0} m/s left");
            foreach (var m in C.ActiveMissions.Where(m => s.Missions.Contains(m.Id) || m == _offer)) foreach (var o in C.Checklist(m.Id).Where(o => o.State != ObjectiveState.Done)) Write($"          still open: {o.Text} [{o.State}] {o.Reading}"); if (Lost || T.TotalDeltaV < 100) _spent.Add(name); Salvage(); }
        var preview = C.PreviewEnd(F); int lostBefore = C.Memorial.Count; Listen(); var report = C.EndFlight(F); F = null; Listen();
        var flown = new Flown(Flights.Count + 1, day, act, s.Id, name, there is null ? plan.Cost : 0, Today - day, (C.State.PlayedSeconds - played) / 3600, report.Entry.Outcome, went, _slipped, report.Entry.Missions, C.State.Funds, C.State.Science, crew.Length, C.Memorial.Count - lostBefore);
        Flights.Add(flown);
        Write($"     => {flown.Outcome}{(went ? "" : ", NOT AS PLANNED")}{(_slipped.Length > 0 ? $" ({_slipped})" : "")}, back {report.Refund:N0} cr, {report.ScienceRecovered + report.Entry.Science:0.#} science, {flown.Days:0.0} days, {flown.Hours * 60:0} min at the controls. Now {C.State.Funds:N0} cr, {C.State.Science:0} science, reputation {C.State.Reputation:0}. Done: {(flown.Missions.Length > 0 ? string.Join(", ", flown.Missions) : "nothing")}");
        // Both of these pay extra for what is still in the tanks on arrival.
        bool dry = report.Entry.Missions.Any(m => m is "postcards-from-rust" && C.State.Completed[m].BonusesMet < 2 || m is "the-big-one" && C.State.Completed[m].BonusesMet < 1);
        // A ship that is taken up again and runs dry would have had more, had it gone straight on the first time.
        if (empty) for (int i = 0; i < gone; i++) if (!Passed[i].Regretted && Flights[Passed[i].Flight - 1].Craft is var ship && (name == ship || name.StartsWith(ship + " probe", StringComparison.Ordinal)))
            { Passed[i] = Passed[i] with { Regretted = true }; Write($"     REGRETS going by way of {Passed[i].Name} for {Passed[i].Quoted:0} m/s: the ship ran dry later"); }
        for (int i = gone; i < Passed.Count; i++) if (!went || dry && i == Passed.Count - 1) { Passed[i] = Passed[i] with { Regretted = true }; Write($"     REGRETS going by way of {Passed[i].Name} for {Passed[i].Quoted:0} m/s: {(dry ? "the extra for a full tank is gone" : "nothing came of the flight")}"); }
        Reload();
    }

    /// <summary>Whoever is aboard gets the best chance there is; an empty craft is left to it.</summary>
    private void Salvage()
    {
        if (Lost || C.State.Flight!.Crew.Length == 0 || F!.Vessel.Mode == VesselMode.Landed || T.BodyName != "Terra") return;
        if (T.Orbit is { PeriapsisAltitude: > 60000 } && T.TotalDeltaV > 20 && P.Return(28000)) return;
        while (F.Active.Loadout.RemainingStages.FirstOrDefault() is { DeployInstanceIds: null }) { F.Stage(); for (int i = 0; i < 100; i++) P.Tick(); }
        P.Descend(8000);
    }

    /// <summary>Works the instruments once in every new place, as the science page invites one to.</summary>
    private void Measure()
    {
        if (++_sinceLook < 50 || Lost || F is null) return; _sinceLook = 0;
        // What was measured a moment ago has been read out by now, and may go down the radio.
        if (!_comesBack) foreach (var data in C.State.Flight!.Data.Where(d => C.Content.Experiments[d.Experiment].Transmit > 0).ToArray()) C.Transmit(data.Id);
        string here = T.BodyName + Situations.Of(T, F.Vessel.Parent) + (F.Vessel.Mode == VesselMode.Landed && !C.State.Flight!.HasFlown) + C.Beside?.Stray.Id; if (here == _measured) return; _measured = here;
        foreach (var o in C.Experiments(F).Where(o => o.Blocked.Length == 0 && (o.Value >= .5 || _asked)))
        { C.PerformScience(F, o.Experiment.Id); if (C.Beside is not null) _read += o.Value; }
    }

    // ---- things that go wrong ---------------------------------------------

    /// <summary>One wrong move, made once, when the moment for it comes.</summary>
    private sealed record Blunder(string What, Func<CareerPlayer, bool> When, Action<CareerPlayer> Do);
    private string _slipped = ""; private bool _clumsy; private readonly HashSet<Blunder> _passed = [];
    private static readonly Blunder[] Blunders =
    [
        new("lit the next stage while the first was still burning", p => p.T is { ThrustNewtons: > 0, AltitudeDatum: > 3000 and < 30000 } && p.F!.Active.Loadout.HasNextStage && !p.F.StageSpent, p => p.F!.Stage()),
        new("pushed the nose over in thick air", p => p.T is { ThrustNewtons: > 0, AltitudeDatum: > 5000 and < 15000, SurfaceSpeed: > 280 }, p => p.Wrongly(4, f => { f.Controls.Sas = SasMode.Off; f.Controls.Pitch = 1; })),
        new("let the engine burn on for too long", p => p.T is { ThrustNewtons: > 0, AltitudeDatum: > 80000 }, p => p.Wrongly(6, f => f.Controls.Throttle = 1)),
        new("opened the parachute far too early", p => p.T is { Chutes: ChuteSafety.Unsafe, VerticalSpeed: < -20 } && p.F!.Parachutes is { Packed: > 0 }, p => p.F!.DeployParachutes()),
        new("started braking late", p => p.F!.Vessel.Parent.Atmosphere is null && p.T is { VerticalSpeed: < -20, AltitudeTerrain: < 12000, ThrustNewtons: > 0 }, p => p.Wrongly(9, f => f.Controls.Throttle = 0)),
        new("pressed Space once too often in orbit", p => p.T.Orbit is { PeriapsisAltitude: > 70000 } && p.T.ThrustNewtons <= 0 && p.F!.Active.Loadout.HasNextStage, p => p.F!.Stage()),
    ];
    /// <summary>The wrong thing, held for a few seconds before anybody notices.</summary>
    private void Wrongly(double seconds, Action<FlightSession> hands) { for (int i = 0; i < seconds * 50 && !Lost; i++) { hands(F!); F!.Tick(); C.Observe(F); } }
    private void Slip()
    {
        if (!_clumsy || F is null || Lost) return;
        foreach (var b in Blunders)
        {
            if (_passed.Contains(b) || !b.When(this)) continue;
            // Every chance to do the wrong thing is met once, and most of them are missed.
            _passed.Add(b); if (_dice.NextDouble() > .4) continue;
            _clumsy = false; _slipped = b.What; b.Do(this); return;
        }
    }

    // ---- flights ------------------------------------------------------------

    private bool Hop() { P.Loft(); return P.Descend(); }
    private bool Orbit(double altitude = 85000)
    {
        if (!P.Ascend(altitude)) return false;
        if (F!.Active.Loadout.Parts.Any(p => p.Definition.Solar?.Deployable == true)) F.ToggleSolarPanels();
        for (int i = 0; i < 50; i++) P.Tick();
        // Half way through a flight is where people stop for supper.
        Reload(); return true;
    }
    private bool Finished(string mission) => !C.State.Active.TryGetValue(mission, out var m) || m.Fulfilled;
    private bool WaitFor(string mission, long warp, int ticks = 1000000) => P.Coast(() => Finished(mission), warp, ticks);
    /// <summary>Round and round until only the way home is left to do.</summary>
    private bool Laps(string mission) => P.Coast(() => C.Checklist(mission).Any(o => o is { Depth: > 0, State: ObjectiveState.Done }), 50);
    /// <summary>One more look at the instruments, for jobs that are done the moment something has been measured on the spot.</summary>
    private bool Settled(params string[] missions)
    {
        _asked = true; _measured = ""; for (int i = 0; i < 200 && !missions.All(Finished); i++) P.Tick();
        _asked = false;
        return missions.Any(m => !C.State.Active.ContainsKey(m)) || missions.Any(m => C.State.Active[m].Fulfilled);
    }
    private bool Checked(string mission, int goal) => C.Checklist(mission).Where(o => o.Depth == 0).ElementAt(goal).State == ObjectiveState.Done;

    private string? Shelf => C.State.Vessels.Keys.FirstOrDefault(v => v.StartsWith("Pantry", StringComparison.Ordinal));
    /// <summary>Lets go of the spent stage, so that only the tanks and the door stay up.</summary>
    private bool Shelve() { while (F!.Active.Loadout.RemainingStages.FirstOrDefault() is { ArmEngineGroupIds.Count: > 0 }) F.Stage(); P.Tick(); return true; }
    /// <summary>Goes where the planner says, knocks, fills up, and comes home.</summary>
    private bool Borrow()
    {
        string there = Shelf!; using (var desk = new TripDesk()) if (!P.Meet(desk, there)) return false;
        if (!P.Dock(there)) return false; Reload();
        if (!F!.StartTransfer(StoreKind.Propellant, 1, 0)) return false; for (int i = 0; i < 300 * 50 && F.Transfer is not null; i++) P.Tick();
        if (!Finished("a-cup-of-sugar") || !P.Leave("door")) return false; F.Controls.Rcs = false; return P.Return();
    }

    private bool PastLuna() => Toward("Luna", 200000) && WaitFor("round-the-back", 1000);
    /// <summary>One burn to leave and one on the way, as the planner on the map offers them.</summary>
    private bool Toward(string moon, double pass) =>
        P.Fly(TransferPlanner.Next(F!, moon, pass)) && (TransferPlanner.Next(F!, moon, pass) is not { DeltaV: > .3 } trim || P.Fly(trim)) && P.Until(moon, 40);
    private bool LandOnLuna(double longitude) => Orbit(97000) && P.ToMoon("Luna") && P.LandNear(longitude, 69);
    private bool HomeFromLuna() => P.LeaveSurface() && P.HomeFrom("Luna");
    private bool Sample()
    { _asked = true; _measured = ""; for (int i = 0; i < 60; i++) P.Tick(); _asked = false; return C.State.Flight!.Data.Any(d => d.Experiment == "surface-sample"); }
    /// <summary>Straight at it, spending what is left on the way down.</summary>
    private bool Hit(string moon)
    {
        if (!Toward(moon, -150000)) return false;
        if (T.Orbit!.PeriapsisAltitude > -50000 && !P.Fly(TransferPlanner.SetPeriapsis(F!.Vessel.Parent, T.Orbit.Elements, F.Clock, F.Clock.CurrentSeconds + 400, -150000))) return false;
        if (!P.Coast(() => T.AltitudeDatum < 400000, 50)) return false;
        P.Burn(SasMode.Prograde, () => T.TotalDeltaV < 5); while (!Lost && T.BodyName == moon && F!.Vessel.Mode != VesselMode.Landed) P.Tick();
        for (int i = 0; i < 10; i++) P.Tick(); return true;
    }
    /// <summary>Lowers the orbit into the air, lets the bell go, lifts the ship out again and rides the bell down.</summary>
    private bool LetGo()
    {
        var f = F!; if (!P.Fly(TransferPlanner.SetPeriapsis(f.Vessel.Parent, T.Orbit!.Elements, f.Clock, f.Clock.CurrentSeconds + 400, 30000))) return false;
        string bell = f.Active.VesselName; string? ship = null; var before = f.Crafts.Select(c => c.VesselName).ToHashSet();
        while (ship is null && f.Active.Loadout.HasNextStage) { f.Stage(); for (int i = 0; i < 50; i++) P.Tick(); ship = f.Crafts.FirstOrDefault(c => !c.IsDebris && !before.Contains(c.VesselName))?.VesselName; }
        if (ship is null || !f.SwitchTo(ship)) return false; for (int i = 0; i < 500; i++) P.Tick();
        if (!P.Fly(TransferPlanner.SetPeriapsis(f.Vessel.Parent, T.Orbit!.Elements, f.Clock, f.Clock.CurrentSeconds + 200, 150000)) || !f.SwitchTo(bell)) return false;
        f.Controls.Sas = SasMode.Retrograde; if (!P.Coast(() => T.AltitudeDatum < 100000, 50)) return false;
        f.Controls.Frame = SpeedFrame.Surface; f.Controls.Sas = SasMode.Retrograde; while (!Lost && T.AltitudeDatum > 45000) P.Tick(); f.DeployParachutes();
        for (int i = 0; i < 4000 * 50 && !Lost && !Finished("into-the-kettle"); i++) P.Tick();
        for (int i = 0; i < 4000 * 50 && !Lost && f.Vessel.Mode != VesselMode.Landed; i++) P.Tick();
        return Finished("into-the-kettle");
    }
    /// <summary>From one world to the next with what is left: on the first day that is not too dear.</summary>
    private bool OnTo(string planet, double pass)
    {
        var f = F!; var here = f.Vessel.Parent; var orbit = T.Orbit!.Elements; var at = OrbitalMechanics.ToStateVectors(orbit, f.Clock.CurrentSeconds);
        var days = TransferPlanner.Calendar(here, f.System[planet], f.Clock.CurrentSeconds, 4, orbit.SemiMajorAxis, Vec3d.Cross(at.Position, at.Velocity).Normalized());
        if (days?.Windows.FirstOrDefault(w => w.EjectionDeltaV < T.TotalDeltaV - 80) is not { } day) { P.Journal.Add($"no day to leave {here.Name} for {planet} with {T.TotalDeltaV:0} m/s"); _spent.Add(f.Active.VesselName); return false; }
        if (!P.Fly(TransferPlanner.Eject(here, orbit, f.Clock, f.System[planet], day, pass)) || !P.Until("Sun")) return false;
        return P.Steer(planet, pass);
    }
    /// <summary>A low pass, a burn at the bottom of it, and what is left of the speed becomes an orbit.</summary>
    private bool Stay(string body, double low, double high)
    {
        for (int n = 0; n < 3 && Math.Abs(T.Orbit!.PeriapsisAltitude - low) > Math.Max(2000, .1 * low); n++) if (!P.Fly(TransferPlanner.SetPeriapsis(F!.Vessel.Parent, T.Orbit.Elements, F.Clock, F.Clock.CurrentSeconds + 400, low))) return false;
        return T.BodyName == body && P.Fly(TransferPlanner.Capture(F!.Vessel.Parent, T.Orbit!.Elements, F.Clock, high));
    }
    private bool ToCrumb()
    {
        // The larger piece hardly pulls at all, so a pass is a matter of being there when it is. What the first burn misses the next one is shorter for.
        for (int n = 0; n < 4 && !Lost && !Finished("crumb") && TransferPlanner.Next(F!, "Crumb", 50000) is { } burn; n++)
        { if (!P.Fly(burn)) return false; double by = (burn.ArrivalSeconds ?? F!.Clock.CurrentSeconds) + 1800; P.Coast(() => Finished("crumb") || F!.Clock.CurrentSeconds > by, 1000); }
        return Finished("crumb");
    }
    private string? Scales => C.State.Vessels.Values.FirstOrDefault(v => v.Name.StartsWith("Steelyard", StringComparison.Ordinal) && v.Body == "Terra")?.Name;
    /// <summary>Finds the scales, puts its forehead against them and leans until they are on their way.</summary>
    private bool Push()
    {
        var f = F!; string scales = Scales!; using (var desk = new TripDesk()) if (!P.Meet(desk, scales)) return false;
        if (!P.Dock(scales)) return false; Reload(); f = F!; f.Controls.Rcs = true;
        if (!P.Fly(TransferPlanner.Next(f, "Sable", 1e6)) || !P.Leave("door") || !f.SwitchTo(scales) || !P.Until("Sun")) return false;
        return P.Steer("Sable", 1e6) && Settled("past-the-last-light");
    }
    private bool Album()
    {
        if (!Orbit(97000) || !P.ToMoon("Luna") || !P.Tilt(65)) return false;
        Settled("on-paper"); return P.LandWithin(0, 180, 150000) && Settled("on-paper");
    }
    /// <summary>Campaign time of a day counted from when the Visitor was found.</summary>
    private double VisitorDay(double day) => C.State.Events.FirstOrDefault(e => e.Id == "visitor")?.StartedAt is { } found ? found + day * Day : double.MaxValue;
    /// <summary>Leaves when the trip panel says so, stands in the road, and measures as it goes by.</summary>
    private bool Alongside()
    {
        if (!Orbit(97000)) return false; using var desk = new TripDesk(); desk.Go("Visitor"); desk.Due = F!.Clock.CurrentSeconds + VisitorDay(820) - C.State.TimeSeconds;
        return P.Travel(desk, "Visitor") && Settled("alongside");
    }
    private bool Relay()
    {
        double height = Convert.ToDouble(C.State.Contracts[_offer!.Id].Values["altitude"].GetDouble()) + 6000;
        return P.Burn(SasMode.Prograde, () => P.Apoapsis > height) && P.Coast(() => T.Orbit!.TimeToApoapsis < 60, 50) && P.Coast(() => T.Orbit!.TimeToApoapsis is < 4 or > 1000, 1) && P.Burn(SasMode.Prograde, () => T.Orbit!.PeriapsisAltitude > height - 4000) && Finished(_offer.Id);
    }
    /// <summary>Up a little way, off with everything but the capsule, and down under cloth.</summary>
    private bool LastHop()
    {
        F!.Controls.Throttle = 1; F.Stage(); while (!Lost && T.AltitudeTerrain < 3000) { P.Steer(T.Up); P.Tick(); }
        F.Controls.Throttle = 0; while (F.Active.Loadout.RemainingStages.FirstOrDefault() is { DeployInstanceIds: null }) { F.Stage(); for (int i = 0; i < 50; i++) P.Tick(); }
        return P.Descend();
    }

    /// <summary>Drops a stage, leaves it two kilometres behind and comes back to it.</summary>
    private bool Fetch()
    {
        var flight = F!; flight.Stage(); for (int i = 0; i < 100; i++) P.Tick();
        if (flight.Crafts.Where(c => c.IsDebris).MinBy(c => (flight.VesselOf(c).ParentRelativeState(flight.Clock.CurrentSeconds).Position - T.Position).Length) is not { } stage) return false;
        Vec3d Offset() => flight.VesselOf(stage).ParentRelativeState(flight.Clock.CurrentSeconds).Position - T.Position;
        Vec3d Drift() => flight.VesselOf(stage).ParentRelativeState(flight.Clock.CurrentSeconds).Velocity - T.Velocity;
        void Push(Vec3d way, double throttle) { P.Steer(way); flight.Controls.Throttle = Vec3d.Dot(T.Orientation.Rotate(Vec3d.UnitY), way.Normalized()) > .99 ? throttle : 0; }
        if (T.MaxThrustNewtons <= 0) flight.Stage();
        Vec3d away = -Offset().Normalized(); for (int i = 0; i < 300 * 50 && Drift().Length < 15; i++) { Push(away, .1); P.Tick(); }
        flight.Controls.Throttle = 0; for (int i = 0; i < 600 * 50 && Offset().Length < 2100; i++) { P.Steer(Offset()); P.Tick(); }
        for (int i = 0; i < 2000 * 50 && !Finished("go-back-for-it") && !Lost; i++)
        {
            double range = Offset().Length; Vec3d closing = Offset().Normalized() * (range < 70 ? 0 : Math.Min(20, (range - 50) * .05)), change = closing + Drift();
            if (change.Length > .3) Push(change, Math.Clamp(change.Length * .05, .005, .4)); else { P.Release(); flight.Controls.Throttle = 0; }
            P.Tick();
        }
        flight.Controls.Throttle = 0; P.Release(); return Finished("go-back-for-it");
    }
}
