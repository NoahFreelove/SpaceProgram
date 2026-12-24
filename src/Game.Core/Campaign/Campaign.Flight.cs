using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Core.Campaigns;

/// <summary>One line of a mission checklist, ready to draw.</summary>
/// <param name="Reading">Live value or time left; may be empty.</param>
/// <param name="Depth">Indent level inside combined objectives.</param>
public sealed record ObjectiveView(string Text, ObjectiveState State, double Fraction, string Reading, bool Bonus, int Depth);

/// <summary>What ending the flight right now would mean.</summary>
/// <param name="Fraction">Share of the vessel's value that would be refunded.</param>
/// <param name="Warning">Non-empty when something would be lost.</param>
public sealed record EndPreview(FlightOutcome Outcome, double Refund, double Fraction, double ScienceAboard, string Warning);

public sealed record CrewReport(string Id, string Name, CrewStatus Status, double Experience, bool Promoted);

/// <summary>The debrief of a finished flight.</summary>
public sealed record FlightReport(FlightLogEntry Entry, double Refund, double Fraction, double DistanceHome, double ScienceRecovered,
    IReadOnlyList<CrewReport> Crew, IReadOnlyList<Mission> Missions)
{
    /// <summary>Science got out of the wreckage.</summary>
    public double Lessons { get; init; }
    /// <summary>Set for a craft that has gone to another star.</summary>
    public Farewell? Farewell { get; init; }
}

/// <summary>An experiment and what running it here and now would bring.</summary>
/// <param name="Blocked">Why it cannot be run, or empty.</param>
public sealed record ExperimentOption(ExperimentDefinition Experiment, string Situation, string Biome, double Value, string Blocked)
{
    internal string Region { get; init; } = Biome;
    /// <summary>What it would be a reading of: the world the craft is at, or a stray going by.</summary>
    public string Body { get; init; } = "";
    /// <summary>The job that is waiting for exactly this, or null.</summary>
    public string? Job { get; init; }
}

public sealed partial class Campaign
{
    private static readonly HashSet<FlightEventKind> DerivedHere = [FlightEventKind.OrbitReached, FlightEventKind.EnteredAtmosphere, FlightEventKind.LeftAtmosphere,
        FlightEventKind.BodyChanged, FlightEventKind.BodyImpact, FlightEventKind.WorldEvent, FlightEventKind.ScienceCollected, FlightEventKind.WarpChanged, FlightEventKind.WarpLimited, FlightEventKind.Message,
        FlightEventKind.PropellantLow, FlightEventKind.CraftSwitched, FlightEventKind.CraftRemoved, FlightEventKind.DebrisRemoved];
    internal static readonly Dictionary<FlightEventKind, string> SignalNames = Enum.GetValues<FlightEventKind>().Where(k => !DerivedHere.Contains(k))
        .ToDictionary(k => k, k => char.ToLowerInvariant(k.ToString()[0]) + k.ToString()[1..]);

    /// <summary>After these there may be more craft than before, or fewer.</summary>
    private static readonly HashSet<FlightEventKind> Separations = [FlightEventKind.Docked, FlightEventKind.Undocked, FlightEventKind.StageSeparated, FlightEventKind.StructuralFailure, FlightEventKind.PartFailed];

    private FlightSession? _session;
    private FlightFacts? _facts;
    private readonly List<FlightEvent> _incoming = [];
    private ScenarioEventPhase[] _phases = [];
    private string[] _bodies = [];
    private long _generation;
    private double _lastClock;
    private bool _wasLanded, _wasAbove;
    private string _wasAt = "";
    private int _craters;
    private readonly Dictionary<string, int> _cratersOn = new(StringComparer.Ordinal);
    private static bool Finished(ScenarioEventPhase phase) => phase is ScenarioEventPhase.Resolved or ScenarioEventPhase.Skipped or ScenarioEventPhase.Failed;
    private static int Craters(FlightSession session) { int n = 0; foreach (var b in session.System.Bodies) n += b.Craters.Count; return n; }
    private void CountCraters(FlightSession session) { _craters = Craters(session); _cratersOn.Clear(); foreach (var b in session.System.Bodies) _cratersOn[b.Name] = b.Craters.Count; }

    /// <summary>Builds a craft at its launch site in an untouched world; the campaign then moves it into its own.</summary>
    public Func<LaunchOrder, FlightSession> Launcher { get; set; } = o => new(o.Content, o.World, o.Craft, LaunchKind.Pad, o.VesselName, o.Site);
    public bool InFlight => State.Flight is not null;
    private FlightRecord Record => State.Flight ?? throw new InvalidOperationException("No flight is in progress.");

    // ---- before -----------------------------------------------------------

    /// <summary>What policies and standing works do to the price of every craft.</summary>
    public double CraftPriceFactor => Effect(s => s.CraftCost);

    /// <summary>Price of a craft for this crew, after policies, standing works and engineers.</summary>
    public double CostOf(CraftLoadout craft, IReadOnlyList<string>? crew = null) =>
        Math.Round(Content.Parts.CostOf(craft) * CraftPriceFactor * (1 - .015 * BestLevel(crew ?? [], CrewRole.Engineer)));

    /// <summary>Level + 1 of the best of a trade aboard, or 0 when there is none.</summary>
    private int BestLevel(IEnumerable<string> crew, CrewRole role) => crew.Select(id => State.Crew.GetValueOrDefault(id)).Where(c => c?.Role == role).Select(c => c!.Level + 1).DefaultIfEmpty(0).Max();

    public FlightPlan PlanFlight(FlightRequest request)
    {
        var craft = new CraftLoadout(request.Craft.Assembly.Blueprint); var crew = request.Crew ?? [];
        var problems = new List<string>(); var warnings = new List<string>();
        double cost = CostOf(craft, crew); int seats = Content.Parts.SeatsOf(craft);
        if (State.Flight is not null) problems.Add($"{State.Flight.Vessel} is still flying.");
        if (GroundLost(request.Site) is { } gone) problems.Add(gone);
        foreach (var part in craft.Parts.Select(p => p.Definition).DistinctBy(p => p.Id).Where(p => !IsPartAvailable(p.Id)))
            problems.Add($"{part.Name} has not been developed yet ({string.Join(" or ", Content.Parts.ProvidersOf(part.Id).Select(id => Content.Tech[id].Name))}).");
        if (cost > State.Funds) problems.Add($"Costs {Units.Count(cost)} {Content.Rules.Currency.Name}; the account holds {Units.Count(Math.Floor(State.Funds))}.");
        if (string.IsNullOrWhiteSpace(request.Name)) problems.Add("The craft needs a name.");
        else if (IsOurs(request.Name)) problems.Add($"There is already a {request.Name} out there.");
        else if (Content.TakenNames.Contains(request.Name)) problems.Add($"The name {request.Name} is reserved. Pick another.");
        if (crew.Count > seats) problems.Add(seats == 0 ? "This craft has no seats." : $"Only {seats} of {crew.Count} crew fit.");
        foreach (string id in crew) if (!State.Crew.TryGetValue(id, out var c)) problems.Add($"Nobody called \"{id}\" works here."); else if (c.Status != CrewStatus.Ready) problems.Add($"{c.Name} is not available.");
        var (_, deltaV) = FlightSession.ComputeDeltaV(craft, 1);
        // A craft is built for one job. It is only worth a word when it is no use for any, or when a seat it has is empty.
        bool useful = ActiveMissions.Any(m => m.Choices.Count == 0 && m.Estimate.DeltaV <= deltaV && m.Estimate.Crew <= crew.Count);
        foreach (var m in ActiveMissions.Where(m => !useful && m.Estimate.DeltaV > deltaV)) warnings.Add($"{m.Title}: about {Units.Speed(m.Estimate.DeltaV)} needed, {Units.Speed(deltaV)} aboard.");
        foreach (var m in ActiveMissions.Where(m => m.Estimate.Crew > crew.Count && (!useful || m.Estimate.Crew <= seats))) warnings.Add($"{m.Title}: needs {m.Estimate.Crew} aboard.");
        if (crew.Count == 0 && !Wakes(craft) && WayOut?.Flag is { } sent && ActiveMissions.FirstOrDefault(m => m.Objectives.Any(o => o is FlagObjective f && f.Name == sent)) is { } far && far.Estimate.DeltaV <= deltaV)
            warnings.Add($"{far.Title}: no solar panels aboard. A generator is stone cold by the time it gets there, and nothing else would wake it.");
        return new(cost, craft.DryMassKg + craft.FuelKg, deltaV, craft.Assembly.Blueprint.Stages.Count + 1, seats, problems, warnings);
    }

    /// <summary>Whether a craft has the speed and the seats somebody sensible would want for a job.</summary>
    public bool CouldDo(Mission job, CraftLoadout craft) =>
        job.Choices.Count == 0 && FlightSession.ComputeDeltaV(craft, 1).Item2 >= job.Estimate.DeltaV && Content.Parts.SeatsOf(craft) >= job.Estimate.Crew;

    /// <summary>A name nobody of ours is using: "Pathfinder", then "Pathfinder 2".</summary>
    public string UnusedName(string name) => Enumerable.Range(1, int.MaxValue).Select(n => n == 1 ? name : $"{name} {n}").First(n => !IsOurs(n) && !Content.TakenNames.Contains(n) && State.Log.Concat(State.Places.Values.SelectMany(p => p.Log)).All(l => l.Vessel != n));

    /// <summary>What the story has called for and nobody has been up there to see begin.</summary>
    private string[] Due => State.Events.Where(e => e.StartedAt is null).Select(e => e.Id).ToArray();

    /// <summary>Pays for a craft, boards the crew and puts it on the pad. Save first if you want to offer a revert.</summary>
    public FlightSession BeginFlight(FlightRequest request)
    {
        var plan = PlanFlight(request);
        if (!plan.CanLaunch) throw new InvalidOperationException(string.Join(" ", plan.Problems));
        var pad = Launcher(new(Content.Database, Content.World, request.Craft, request.Name, request.Site ?? Content.Rules.HomeSite));
        var session = Universe.Launch(pad, State.World, State.TimeSeconds - State.WorldAt, Due, out var started);
        Began(started);
        State.World = null;
        Spend(plan.Cost); State.Count("flights");
        State.Flight = new()
        {
            Vessel = request.Name, StartedAt = State.TimeSeconds, LaunchedAt = State.TimeSeconds, ClockAtStart = session.Clock.CurrentSeconds, Crew = (request.Crew ?? []).ToArray(),
            Cost = plan.Cost, MassKg = plan.MassKg, Stages = plan.Stages, Parts = request.Craft.Parts.Count,
        };
        foreach (string id in State.Flight.Crew) { var c = State.Crew[id]; c.Status = CrewStatus.Flying; c.Vessel = request.Name; c.Flights++; }
        foreach (var mission in Flown) AttemptFor(mission, request.Name);
        session.Computer.Rest(); Attach(session); Signal("flightBegan", request.Name); Drain();
        return session;
    }

    /// <summary>Takes control of a craft that was left somewhere, at the present time.</summary>
    public FlightSession ResumeFlight(string vessel)
    {
        if (State.Flight is not null) throw new InvalidOperationException($"{State.Flight.Vessel} is still flying.");
        if (PlaceOf(vessel) is { } elsewhere) return ResumeElsewhere(vessel, elsewhere);
        if (!State.Vessels.TryGetValue(vessel, out var left)) throw new ArgumentException($"No craft called \"{vessel}\" is out there.", nameof(vessel));
        if (State.World is null) throw new InvalidOperationException("The world these craft are in was not saved.");
        var session = Universe.Resume(Content.Database, Content.World, State.World, left.DockedTo ?? vessel, State.TimeSeconds - State.WorldAt, State.TimeSeconds - left.LaunchedAt, Due, out var started);
        Began(started);
        // A docked craft is flown from its own seat where it has one, and from the craft it is attached to otherwise.
        if (left.DockedTo is { } host && !session.SwitchTo(vessel) && State.Vessels.TryGetValue(host, out var other)) (vessel, left) = (host, other);
        State.Vessels.Remove(vessel); State.World = null; Regroup(session);
        State.Flight = left.Flight with { StartedAt = State.TimeSeconds, ClockAtStart = session.Clock.CurrentSeconds };
        foreach (string id in State.Flight.Crew) if (State.Crew.TryGetValue(id, out var c)) c.Status = CrewStatus.Flying;
        session.Computer.Rest(); Attach(session);
        return session;
    }

    // ---- during -----------------------------------------------------------

    private void Attach(FlightSession session)
    {
        if (_session is not null) { _session.EventRaised -= OnFlightEvent; _session.Computer.Career = null; }
        _session = session; session.Computer.Career = this; _incoming.Clear(); _lastClock = session.Clock.CurrentSeconds; session.EventRaised += OnFlightEvent;
        Arrive(session); _facts = new(session, Record, Content.Parts, State, Content.Home);
        _generation = session.Bodies.Generation; _bodies = session.System.Bodies.Select(b => b.Name).ToArray(); if (Here is null) LookAround(session);
        CountCraters(session); _wasLanded = session.Telemetry.Mode == VesselMode.Landed; _wasAt = session.Vessel.Parent.Name;
        _wasAbove = session.Telemetry.AltitudeDatum > _facts.AtmosphereTop; Record.Bodies.Add(_wasAt);
    }
    /// <summary>Whatever happened at home while nobody was flying is history by now, not news.</summary>
    private void LookAround(FlightSession session)
    {
        _phases = session.Bodies.Events?.States.Select(s => s.Phase).ToArray() ?? [];
        foreach (var e in session.Bodies.Events?.States ?? []) if (e.Phase == ScenarioEventPhase.Resolved) State.Flags["seen." + e.Id] = "true";
        foreach (string gone in Content.BodyNames.Where(n => session.System.Bodies.All(b => b.Name != n))) Lose(gone);
        Met(session.Bodies, session.System.Bodies); CloseEventSets(session.Bodies.Events?.States ?? []); Find(_bodies);
    }
    private void Detach() { if (_session is not null) { _session.EventRaised -= OnFlightEvent; _session.Computer.Career = null; } _session = null; _facts = null; _incoming.Clear(); _beside = null; State.Detour = null; }
    private void OnFlightEvent(FlightEvent e) => _incoming.Add(e);
    private void Signal(string name, string subject = "", double magnitude = 0) => _facts!.Signals.Add(new(name, subject, magnitude, _facts.Body.Name));
    private void SignalOnce(string name, string subject = "", double magnitude = 0, string? key = null) { if (Record.Given.Add(key ?? name)) Signal(name, subject, magnitude); }

    /// <summary>Call after every <see cref="FlightSession.Tick"/>. Cheap: objectives already met are skipped.</summary>
    public void Observe(FlightSession session)
    {
        if (!ReferenceEquals(session, _session)) Attach(session);
        if (_incoming.Any(e => Separations.Contains(e.Kind)) || session.Active.VesselName != Record.Vessel) { Regroup(session); EnterParted(session); }
        if (session.Active.VesselName != Record.Vessel && !TakeOver(session)) return;
        var record = Record; var f = _facts!; var t = session.Telemetry; double clock = session.Clock.CurrentSeconds;
        if (session.Paused && _incoming.Count == 0) return;
        double before = _lastClock; State.PlayedSeconds += FlightSession.TickSeconds; f.DeltaSeconds = clock - before; _lastClock = clock;
        Elapse(record.StartedAt + clock - record.ClockAtStart);

        foreach (var e in _incoming)
        {
            if (e is { Kind: FlightEventKind.ScienceCollected, Data: { } experiment } && e.Subject == session.Active.VesselName) Measure(session, experiment);
            // One of a docked group is gone while the rest flies on, or another craft of ours with everything docked to it.
            if (e.Kind == FlightEventKind.Destroyed && e.Subject != record.Vessel)
            {
                foreach (var lost in Ours.Values.Where(v => (v.Name == e.Subject || v.DockedTo == e.Subject) && IsGone(session, v.Name)).ToArray())
                    Close(lost, FlightOutcome.Destroyed, e.Magnitude, _wasAt);
                continue;
            }
            if (!SignalNames.TryGetValue(e.Kind, out var name) || session.Crafts.Any(c => c != session.Active && c.VesselName == e.Subject)) continue;
            if (e.Kind is FlightEventKind.Touchdown or FlightEventKind.Splashdown) record.TouchdownSpeed = e.Magnitude;
            if (e.Kind == FlightEventKind.Destroyed) record.DestroyedAt = Math.Max(e.Magnitude, record.TouchdownSpeed);
            Signal(name, e.Subject, e.Magnitude);
        }
        _incoming.Clear();
        if (t.Condition == HullCondition.Destroyed) record.DestroyedAt ??= Math.Max(t.SurfaceSpeed, record.TouchdownSpeed);
        Derive(f, record, t, session); LookOut(session, before);

        // One mission's consequences may complete or cancel the next.
        foreach (string id in State.Active.Keys.ToArray())
            if (State.Active.ContainsKey(id) && Find(id) is { Root: not null } mission && IsHere(mission)) Advance(mission, f, record);
        Drain(); Settle(); TellTheWorld(session);
    }

    /// <summary>Works out the milestones the session has no event for.</summary>
    private void Derive(FlightFacts f, FlightRecord record, FlightTelemetry t, FlightSession session)
    {
        bool landed = t.Mode == VesselMode.Landed; string at = f.Body.Name;
        if (!record.HasFlown && !landed && t.AltitudeTerrain > 50) record.HasFlown = true;
        if (record.HasFlown && t.Condition != HullCondition.Destroyed) { record.MaxAltitude = Math.Max(record.MaxAltitude, t.AltitudeDatum); record.MaxSpeed = Math.Max(record.MaxSpeed, t.SurfaceSpeed); }
        if (at != _wasAt)
        {
            _wasAt = at; _wasAbove = true; record.Bodies.Add(at);
            if (!f.Body.IsBarycentre && State.Visited.Add(Named(at))) Changed();
            Signal("enteredBody", at);
        }
        bool above = t.AltitudeDatum > f.AtmosphereTop;
        if (above && record.HasFlown && f.AtmosphereTop > 0) SignalOnce("space", at, t.AltitudeDatum);
        if (_wasAbove && !above && t.VerticalSpeed < 0) SignalOnce("reentry", at, t.SurfaceSpeed, "reentry:" + at);
        _wasAbove = above;
        if (t.Mach >= 1) SignalOnce("supersonic", at, t.Mach);
        if (!landed && t.GForce > 6) SignalOnce("highG", at, t.GForce);
        if (!landed && t.FuelCapacityKg > 0 && t.FuelKg < .08 * t.FuelCapacityKg) SignalOnce("lowFuel", at);
        if (!landed && t.AngularVelocityBody.Length > 2) SignalOnce("tumbling", at, t.AngularVelocityBody.Length);
        if (t.Orbit is not null && !landed && !Record.Given.Contains("orbit:" + at) && f.InOrbit) SignalOnce("orbit", at, t.Orbit.PeriapsisAltitude, "orbit:" + at);
        if (t.Orbit is { Eccentricity: >= 1 } && at == f.HomeBody) SignalOnce("escape", at);
        if (landed && !_wasLanded && record.HasFlown && t.Condition != HullCondition.Destroyed) 
        { if (record.Landings.Add(at)) Count("landings"); Signal("landed", at, record.TouchdownSpeed); }
        _wasLanded = landed;
        if (landed && !record.HasFlown && session.Clock.CurrentSeconds - record.ClockAtStart > 45) SignalOnce("waiting", at);
        if (State.PlayedSeconds - State.LastSpoke > 75 && f.InOrbit) { Signal("quiet", at); State.LastSpoke = State.PlayedSeconds; }

        if (Here is null && session.Bodies.Events is { } events)
        {
            if (_phases.Length != events.States.Count) _phases = new ScenarioEventPhase[events.States.Count];
            bool changed = false;
            for (int i = 0; i < _phases.Length; i++)
            {
                var phase = events.States[i].Phase;
                if (phase == _phases[i]) continue;
                _phases[i] = phase; changed = true;
                if (phase == ScenarioEventPhase.Resolved) { State.Flags["seen." + events.States[i].Id] = "true"; Changed(); Signal("worldEvent", events.States[i].Id); }
            }
            if (changed) foreach (string set in CloseEventSets(events.States)) Signal("eventsOver", set);
        }
        if (Craters(session) is var craters && craters != _craters)
        {
            if (craters > _craters) foreach (var body in session.System.Bodies) if (body.Craters.Count > _cratersOn.GetValueOrDefault(body.Name)) Signal("impact", body.Name);
            CountCraters(session);
        }
        if (Here is null && session.Bodies.Generation != _generation)
        {
            _generation = session.Bodies.Generation;
            var now = session.System.Bodies.Select(b => b.Name).ToArray();
            foreach (string gone in _bodies.Except(now)) { Lose(gone); Signal("bodyLost", gone); }
            Find(now); Met(session.Bodies, session.System.Bodies); Strand();
            _bodies = now;
        }
    }

    private ObjectiveProgress[] AttemptFor(Mission mission, string vessel)
    {
        var attempts = State.Active[mission.Id].Attempts; string key = mission.AcrossFlights ? "*" : vessel;
        if (!attempts.TryGetValue(key, out var slots) || slots.Length != mission.Slots) attempts[key] = slots = mission.NewProgress();
        return slots;
    }

    private void Advance(Mission mission, FlightFacts f, FlightRecord record)
    {
        if (record.Given.Contains("failed:" + mission.Id)) return;
        var active = State.Active[mission.Id]; var slots = AttemptFor(mission, record.Vessel);
        ulong before = Mask(mission, slots); int signals = f.Signals.Count;
        var (done, bonusOpen, failed) = mission.Update(f, slots);
        if (failed)
        {
            record.Given.Add("failed:" + mission.Id);
            if (mission.Kind == MissionKind.Contract) Fail(mission);
            else { active.Attempts.Remove(mission.AcrossFlights ? "*" : record.Vessel); Notice(new(NoticeKind.MissionFailed, mission.Title, 0, mission.Id)); Signal("objectiveFailed", mission.TemplateId); }
            return;
        }
        ulong gained = Mask(mission, slots) & ~before;
        for (int i = 0; gained != 0; i++, gained >>= 1)
            if ((gained & 1) != 0) { Notice(new(NoticeKind.ObjectiveMet, Goal(mission, i).Text, 0, mission.Id)); if (!done) Signal("objectiveMet", mission.TemplateId, i); }
        if (!done || active.Fulfilled && bonusOpen) return;
        if (bonusOpen) { active.Fulfilled = true; Signal("objectivesComplete", mission.TemplateId); return; }
        Complete(mission, slots);
    }
    private static Objective Goal(Mission m, int i) => i < m.Objectives.Count ? m.Objectives[i] : m.Bonus[i - m.Objectives.Count].Objective;
    /// <summary>Which latching top-level goals are done, main goals first.</summary>
    private static ulong Mask(Mission m, ObjectiveProgress[] slots)
    {
        ulong mask = 0; int n = Math.Min(64, m.Objectives.Count + m.Bonus.Count);
        for (int i = 0; i < n; i++) if (Goal(m, i) is { Latches: true } o && slots[o.Slot].Done) mask |= 1UL << i;
        return mask;
    }

    /// <summary>Marks a mission's main objectives met on the current flight, for economy tests and debug tools.</summary>
    internal void MarkFulfilled(string missionId)
    {
        var mission = Find(missionId)!; if (mission.Root is null) return;
        AttemptFor(mission, Record.Vessel)[mission.Root.Slot].Done = true; State.Active[missionId].Fulfilled = true;
    }

    /// <summary>Turns this tick's signals into speech.</summary>
    private void Drain()
    {
        var f = _facts; if (f is null) return;
        foreach (var s in f.Signals) Trigger(s.Name, f.Context(s));
        f.Signals.Clear();
    }

    /// <summary>Checklist of a mission, live while a flight is in progress.</summary>
    public IReadOnlyList<ObjectiveView> Checklist(string missionId)
    {
        var mission = Find(missionId) ?? throw new ArgumentException($"Unknown mission \"{missionId}\".", nameof(missionId));
        ObjectiveProgress[]? slots = null; var active = State.Active.GetValueOrDefault(missionId); bool failed = State.Flight?.Given.Contains("failed:" + missionId) == true;
        if (active is not null && !active.Attempts.TryGetValue(mission.AcrossFlights ? "*" : State.Flight?.Vessel ?? "", out slots)) slots = null;
        if (slots?.Length != mission.Slots) slots = null;
        var views = new List<ObjectiveView>();
        void Add(Objective o, bool bonus, int depth, bool current)
        {
            var p = slots?[o.Slot] ?? new(); bool done = p.Done;
            var (fraction, reading) = _facts is { } f && active is not null && current && !failed ? o.Gauge(f, p) : (done ? 1 : 0, "");
            var state = failed ? ObjectiveState.Failed : done ? ObjectiveState.Done : _facts is { } g && active is not null && o.Hopeless(g, p) ? ObjectiveState.Failed : active is not null && current && _facts is not null ? ObjectiveState.Active : ObjectiveState.Waiting;
            views.Add(new(o.Text, state, fraction, reading, bonus, depth));
            bool open = current && !done;
            foreach (var child in o.Children) { Add(child, bonus, depth + 1, open); if (o is SequenceObjective && slots?[child.Slot].Done != true) open = false; }
        }
        foreach (var o in mission.Objectives) Add(o, false, 0, true);
        foreach (var b in mission.Bonus) Add(b.Objective, true, 0, true);
        return views;
    }

    // ---- science ----------------------------------------------------------

    private double Worth(ExperimentDefinition e, string subject, string body, string situation) =>
        Here is not null ? 0 : e.BaseValue * Content.ScienceAt(body, e.Id) * Situations.Value(situation) * Math.Pow(e.Repeat, State.Collected.GetValueOrDefault(subject));

    /// <summary>What can be measured from here.</summary>
    public IReadOnlyList<ExperimentOption> Experiments(FlightSession session)
    {
        var t = session.Telemetry; var body = session.Vessel.Parent; var record = Record; string situation = Situations.Of(t, body);
        var (biome, region) = Situations.Where(Content.Database, body, situation, t.LatitudeDegrees, t.LongitudeDegrees); string name = body.Name;
        // Something a kilometre across going by the window is of more interest than the Sun a long way behind it.
        if (Beside is { } beside) (name, situation, biome, region) = (beside.Stray.Kind.Name, Situations.LowSpace, Situations.Everywhere, Situations.Everywhere);
        return Content.Experiments.Values.Select(e =>
        {
            string where = e.PerBiome ? biome : Situations.Everywhere, subject = $"{e.Id}/{Named(name)}/{situation}/{where}";
            string blocked = t.Condition == HullCondition.Destroyed ? "There is nothing left to measure with."
                : e.NeedsCrew && record.Crew.Length == 0 ? "Needs somebody aboard."
                : Content.Parts.InstrumentsFor(e.Id) is { Count: > 0 } parts && !session.Active.Loadout.Parts.Any(p => parts.Contains(p.Definition.Id)) ? $"Needs {string.Join(" or ", parts.Select(p => Content.Parts.Catalog[p].Name))} aboard."
                : e.Instrument is { } i && Content.Parts.AnyMatch(i) && !session.Active.Loadout.Parts.Any(p => Content.Parts.Matches(p.Definition.Id, i)) ? $"Needs {Content.Parts.Describe(i)} aboard."
                : e.Situations is { } allowed && !allowed.Contains(situation) ? $"Not useful {Situations.Phrase(situation, name)}."
                : record.Data.Any(d => d.Subject == subject) ? "Already aboard." : "";
            return new ExperimentOption(e, situation, where, Worth(e, subject, name, situation), blocked)
            { Region = region, Body = name, Job = blocked == "" ? JobFor(new("", subject, e.Id, name, situation, where, region, 0, 0, "")) : null };
        }).ToArray();
    }

    private string? JobFor(ScienceData reading) => ActiveMissions.Where(IsHere).FirstOrDefault(m => m.Objectives.Concat(m.Bonus.Select(b => b.Objective)).SelectMany(o => o.Tree())
        .OfType<ScienceObjective>().Any(o => o.Accepts(reading) && !Record.Data.Any(o.Accepts) && !Met(m, o)))?.Title;
    private bool Met(Mission mission, Objective o) =>
        State.Active[mission.Id].Attempts.GetValueOrDefault(mission.AcrossFlights ? "*" : Record.Vessel) is { } slots && slots.Length == mission.Slots && slots[o.Slot].Done;

    /// <summary>Runs an experiment; the result stays aboard until transmitted or recovered.</summary>
    public ScienceData PerformScience(FlightSession session, string experimentId)
    {
        var option = Experiments(session).FirstOrDefault(o => o.Experiment.Id == experimentId) ?? throw new ArgumentException($"Unknown experiment \"{experimentId}\".", nameof(experimentId));
        if (option.Blocked != "") throw new InvalidOperationException(option.Blocked);
        string body = option.Body, subject = $"{experimentId}/{Named(body)}/{option.Situation}/{option.Biome}";
        var result = option.Experiment.Results.FirstOrDefault(r => (r.Body is null || string.Equals(r.Body, body, StringComparison.OrdinalIgnoreCase)) && (r.Situation is null || r.Situation == option.Situation) && (r.Biome is null || r.Biome == option.Biome || r.Biome == option.Region));
        string text = result is { Text.Length: > 0 } ? result.Text[(int)Tallies.GetValueOrDefault("experiments") % result.Text.Length] : option.Experiment.Description;
        Count("experiments");
        var data = new ScienceData($"d{(int)Tallies["experiments"]}", subject, experimentId, body, option.Situation, option.Biome, option.Region, option.Value, Present, text);
        Record.Data.Add(data); Attached(session).Signals.Add(new("science", experimentId, data.Value, body));
        return data;
    }
    /// <summary>Lets authored events hear the story flags they wait for.</summary>
    private void TellTheWorld(FlightSession session)
    {
        if (Here is not null || session.Bodies.Events is not { } events) return;
        foreach (string flag in Content.HeededFlags) if (!events.HasFlag(flag) && State.Flag(flag) == "true") session.RaiseStoryFlag(flag);
    }

    /// <summary>An instrument was used in flight: keep the result, or say why there is nothing to keep.</summary>
    private void Measure(FlightSession session, string experiment)
    {
        var option = Experiments(session).FirstOrDefault(e => e.Experiment.Id == experiment);
        if (option is { Blocked: "" }) PerformScience(session, experiment);
        else if (option is not null) Notice(new(NoticeKind.Science, $"{option.Experiment.Name}: {option.Blocked}", 0, experiment));
    }

    private FlightFacts Attached(FlightSession session) { if (!ReferenceEquals(session, _session)) Attach(session); return _facts!; }

    /// <summary>Radios a result home for part of its value. Samples cannot be radioed.</summary>
    public double Transmit(string dataId)
    {
        var data = Record.Data.FirstOrDefault(d => d.Id == dataId) ?? throw new ArgumentException($"No such result: \"{dataId}\".", nameof(dataId));
        double share = Content.Experiments.GetValueOrDefault(data.Experiment)?.Transmit ?? 0;
        if (share <= 0) throw new InvalidOperationException("This has to be carried home.");
        Record.Data.Remove(data); double value = Credit(data, share); Record.ScienceSent += value;
        return value;
    }
    private double Credit(ScienceData data, double share)
    {
        if (!Content.Experiments.TryGetValue(data.Experiment, out var e)) return 0;
        double value = Worth(e, data.Subject, data.Body, data.Situation) * share * (1 + .05 * BestLevel(Record.Crew, CrewRole.Scientist));
        State.Collected[data.Subject] = State.Collected.GetValueOrDefault(data.Subject) + share;
        AddScience(value); return value;
    }

    // ---- after ------------------------------------------------------------

    /// <summary>What would happen if the flight ended now.</summary>
    public EndPreview PreviewEnd(FlightSession session)
    {
        var f = Attached(session); var t = session.Telemetry; var rules = Content.Rules;
        double aboard = Record.Data.Sum(d => Content.Experiments.TryGetValue(d.Experiment, out var e) ? Worth(e, d.Subject, d.Body, d.Situation) : 0);
        if (t.Condition == HullCondition.Destroyed) return new(FlightOutcome.Destroyed, 0, 0, aboard, aboard > 0 ? "The data went with it." : "");
        if (t.Mode == VesselMode.Landed)
        {
            if (!Record.HasFlown) return new(FlightOutcome.Scrubbed, Record.Cost, 1, aboard, "");
            if (!f.IsHome) return new(FlightOutcome.LeftOnSurface, 0, 0, aboard, Record.Crew.Length > 0 ? "The crew stays with the craft." : "");
            double far = Math.Clamp(f.DistanceFromHome / (Math.PI * f.Body.Radius), 0, 1);
            double fraction = Math.Min(.98, rules.RecoveryNear + (rules.RecoveryFar - rules.RecoveryNear) * Math.Sqrt(far) + .015 * BestLevel(Record.Crew, CrewRole.Pilot))
                * Effect(s => s.Recovery) * (t.Condition == HullCondition.Damaged ? rules.DamagedRecovery : 1);
            fraction = Math.Clamp(fraction, 0, 1);
            var craft = session.Active.Loadout; double value = Math.Min(Record.Cost + AttachedTo(Record.Vessel).Sum(v => v.Cost), Content.Parts.CostOf(craft));
            return new(FlightOutcome.Recovered, Math.Round(value * fraction), fraction, aboard, "");
        }
        bool amongMovingWorlds = session.Bodies.NBodyWindows.Count > 0 && Universe.SafePath(session.Vessel, session.Clock.CurrentSeconds) is not null;
        // Slow and far out a path may close on paper and still lead away from here: nothing falls down from there.
        bool passing = t.Orbit is { } path && (path.Eccentricity >= 1 || path.ApoapsisAltitude + f.Body.Radius >= f.Body.SoiRadius) && t.AltitudeDatum > f.AtmosphereTop;
        if (f.InOrbit || amongMovingWorlds || passing || t.Orbit is null && t.AltitudeDatum > f.AtmosphereTop + f.Body.Radius)
            return new(FlightOutcome.LeftInOrbit, 0, 0, aboard, Record.Crew.Length > 0 ? "The crew stays with the craft." : "");
        return new(FlightOutcome.Destroyed, 0, 0, aboard, "It is still falling. Walk away now and it is lost.");
    }

    /// <summary>Closes the flight: recovers or parks the craft, pays out, and settles what became of the crew.</summary>
    public FlightReport EndFlight(FlightSession session) => EndFlight(session, false);
    /// <param name="gone">It leaves for another system. The books say so; until it is taken out of them it is a craft like any other that stays behind.</param>
    private FlightReport EndFlight(FlightSession session, bool gone)
    {
        var f = Attached(session); Regroup(session); var record = Record; var preview = PreviewEnd(session); if (gone) preview = preview with { Outcome = FlightOutcome.Gone }; var t = session.Telemetry;
        var completed = new List<Mission>();
        foreach (var mission in Flown)
        {
            if (!State.Active.TryGetValue(mission.Id, out var active)) continue;
            string key = mission.AcrossFlights ? "*" : record.Vessel; var attempts = active.Attempts;
            if (attempts.TryGetValue(key, out var slots) && slots.Length == mission.Slots && slots[mission.Root!.Slot].Done) { completed.Add(mission); Complete(mission, slots); continue; }
            if (key != "*" && preview.Outcome is not (FlightOutcome.LeftInOrbit or FlightOutcome.LeftOnSurface or FlightOutcome.Gone)) attempts.Remove(key);
        }
        double science = 0;
        if (preview.Outcome == FlightOutcome.Recovered) { foreach (var data in record.Data) science += Credit(data, 1); record.Data.Clear(); }
        if (preview.Refund > 0) { State.Funds += preview.Refund; Notice(new(NoticeKind.Funds, "", preview.Refund)); Changed(); }

        var crew = record.Crew.Select(id => State.Crew.GetValueOrDefault(id)).OfType<CrewMember>().Select(c => SettleCrew(c, record, preview.Outcome, f.HomeBody)).ToList();
        string at = f.Body.Name; double distance = f.DistanceFromHome;
        if (preview.Outcome is FlightOutcome.LeftInOrbit or FlightOutcome.LeftOnSurface or FlightOutcome.Gone) Leave(session, record);
        else science += SettleAttached(record.Vessel, preview.Outcome, record.DestroyedAt, at, crew);
        PutAway(session);
        Best("maxAltitude", record.MaxAltitude); Best("maxSpeed", record.MaxSpeed); CountSitting(session, record);
        if (preview.Outcome == FlightOutcome.Recovered) Count("recoveries");
        double lessons = 0;
        if (preview.Outcome == FlightOutcome.Destroyed)
        {
            // Somebody who is learning to fly by crashing should still be getting somewhere.
            if (record.Completed.Count == 0 && Here is null) lessons = Content.Rules.WreckScience * Math.Pow(Content.Rules.WreckRepeat, State.Statistics.GetValueOrDefault("vesselsLost"));
            if (lessons < .1) lessons = 0; else AddScience(lessons);
            Count("vesselsLost");
        }
        var entry = new FlightLogEntry(record.Vessel, record.LaunchedAt, Present, preview.Outcome, at, record.Crew, record.Cost, preview.Refund, science + record.ScienceSent, record.MaxAltitude, record.MaxSpeed, record.Completed.ToArray());
        Logbook.Add(entry); bool home = Here is null;
        var context = f.Context(new("flightEnded", char.ToLowerInvariant(preview.Outcome.ToString()[0]) + preview.Outcome.ToString()[1..], preview.Fraction, at));
        Detach(); State.Flight = null; State.Session = null; Changed();
        // The office never knew that anybody was flying there.
        if (!home) return new(entry, 0, 0, distance, 0, crew, completed);
        State.QuietMonths = 0; Trigger("flightEnded", context); CatchUp();
        DealContracts(); Settle();
        if (CanRequestRelief) Trigger("fundsLow", TriggerContext.About("", State.Funds));
        return new(entry, preview.Refund, preview.Fraction, distance, science, crew, completed) { Lessons = lessons };
    }

    /// <summary>Time flown is time at the controls. A craft that is taken up again brings the days it waited in its own records.</summary>
    private void CountSitting(FlightSession session, FlightRecord record) => Count("flightSeconds", session.Clock.CurrentSeconds - record.ClockAtStart);

    /// <summary>The player has switched to another of our craft in the same world: its flight goes on, the other one waits.</summary>
    private bool TakeOver(FlightSession session)
    {
        if (!Ours.Remove(session.Active.VesselName, out var next)) return false;
        DropVisit(); var last = Record; Elapse(last.StartedAt + session.Clock.CurrentSeconds - last.ClockAtStart);
        Regroup(session); CountSitting(session, last);
        if (_incoming.LastOrDefault(e => e.Kind == FlightEventKind.Destroyed && e.Subject == last.Vessel) is { } end) last.DestroyedAt = Math.Max(end.Magnitude, last.TouchdownSpeed);
        if (!IsGone(session, last.Vessel)) Leave(session, last);
        else
        {
            foreach (var c in last.Crew.Select(id => State.Crew.GetValueOrDefault(id)).OfType<CrewMember>()) SettleCrew(c, last, FlightOutcome.Destroyed, Content.Home.Body);
            Count("vesselsLost"); Logbook.Add(new(last.Vessel, last.LaunchedAt, Present, FlightOutcome.Destroyed, _wasAt, last.Crew, last.Cost, 0, last.ScienceSent, last.MaxAltitude, last.MaxSpeed, last.Completed.ToArray()));
            SettleAttached(last.Vessel, FlightOutcome.Destroyed, last.DestroyedAt, _wasAt);
        }
        State.Flight = next.Flight with { Crew = next.Crew, StartedAt = Present, ClockAtStart = session.Clock.CurrentSeconds };
        foreach (string id in next.Crew) if (State.Crew.TryGetValue(id, out var c)) c.Status = CrewStatus.Flying;
        foreach (string id in last.Crew) if (State.Crew.TryGetValue(id, out var c) && c.Status == CrewStatus.Flying && !next.Crew.Contains(id)) c.Status = CrewStatus.Away;
        // What else happened in the same tick is still to be entered: the blow that cost us the seat may have cost us another craft too.
        var rest = _incoming.Where(e => e.Subject != last.Vessel).ToArray();
        Attach(session); _incoming.AddRange(rest); Changed(); return true;
    }

    /// <summary>Notes where a craft of ours stays behind.</summary>
    private void Leave(FlightSession session, FlightRecord record)
    {
        var carrier = CarrierOf(session, record.Vessel)!; var line = new VesselRecord(record.Vessel, "", false, 0, 0, null, record.Crew, record.LaunchedAt, Present, record.Cost, record);
        Ours[record.Vessel] = At(line, carrier.Vessel, session.Clock.CurrentSeconds) with { DockedTo = carrier.VesselName == record.Vessel ? null : carrier.VesselName };
    }

    /// <summary>Stores the world until the next launch, without this flight's leavings.</summary>
    private void PutAway(FlightSession session)
    {
        foreach (var craft in session.Crafts.Where(c => Ours.ContainsKey(c.VesselName)))
        {
            // A craft that is not coasting would hold the whole world to physics speed while it catches up,
            // and nobody is there to shut its engines down.
            var vessel = session.VesselOf(craft); vessel.ThrustNewtons = 0; vessel.ControlTorque = Vec3d.Zero;
            for (int i = 0; i < vessel.Thrusters.Count; i++) vessel.SetThrottle(i, 0);
            if (vessel.Mode != VesselMode.Physics) continue;
            try { session.Controller.SetAttitude(vessel, vessel.Orientation, Vec3d.Zero); session.Controller.SwitchToRails(vessel); }
            catch (InvalidOperationException) { }
        }
        Settled(session.Crafts.Where(c => c.Condition != HullCondition.Destroyed).Select(session.VesselOf).ToArray());
        foreach (var line in Ours.Values.ToArray()) if (CarrierOf(session, line.Name) is { } carrier) Ours[line.Name] = At(line, carrier.Vessel, session.Clock.CurrentSeconds);
        string world = Universe.Keep(session.Save(), Ours.Keys); if (Here is { } place) place.World = world; else (State.World, State.WorldAt) = (world, State.TimeSeconds);
    }
}
