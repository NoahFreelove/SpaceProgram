using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>Keeps one trip up to date while the flight goes on. The searching happens on another thread, on a copy of the
/// world; <see cref="Update"/> only starts it and picks up what it found, so it never holds up a frame.</summary>
/// <remarks>Belongs to one thread, the one that owns the flight.</remarks>
public sealed class TripDesk : IDisposable
{
    private sealed class Job(CancellationTokenSource stop) : IProgress<double>
    {
        internal readonly CancellationTokenSource Stop = stop; internal Task? Work; internal TripPlan? Plan; internal PlannedBurn? Burn; private double _done;
        internal double Done => Volatile.Read(ref _done);
        public void Report(double value) => Volatile.Write(ref _done, value);
    }
    /// <summary>What an answer hangs on. While none of it changes, neither does the answer.</summary>
    private readonly record struct Situation(FlightSession Flight, string To, TripArrival Arrival, string Here, bool Grounded, bool Shifting, string? Beside, bool Down, double? Due, string Craft, int Company);

    /// <summary>Frames between answers while air or thrusters keep changing the orbit a little.</summary>
    private const int Patience = 45;
    private Job? _search, _burn; private Situation _asked; private OrbitalElements? _orbit, _others; private bool _again; private int _frames;

    /// <summary>Tests put something here that fails.</summary>
    internal Func<TripStart, string, TripArrival, IProgress<double>?, CancellationToken, TripPlan> Planner { get; set; } = TripPlanner.Plan;

    /// <summary>Where the trip goes, or null.</summary>
    public string? Destination { get; private set; }
    public TripArrival Arrival { get; private set; }
    /// <summary>When the job that asks for this trip has to be done, clock seconds. Matters for things that come by once.</summary>
    public double? Due { get; set; }
    /// <summary>Another star that can be the end of a trip, or null.</summary>
    public FarStar? Beyond { get; set; }
    /// <summary>The flight is in a system that nobody ever comes home from.</summary>
    public bool Abroad { get; set; }
    /// <summary>The latest answer for the present destination; the one before it stays up while a new one is worked out.</summary>
    public TripPlan? Plan { get; private set; }
    public bool Searching => _search is not null;
    /// <summary>How far the search has got, from 0 to 1.</summary>
    public double Progress => _search?.Done ?? 1;
    /// <summary>The engine or the air is changing the orbit, so <see cref="Plan"/> is about to be replaced.</summary>
    public bool Outdated { get; private set; }
    /// <summary>A burn has been accepted and is being worked out.</summary>
    public bool Preparing => _burn is not null;
    /// <summary>The burn this desk last put into the flight plan.</summary>
    public PlannedBurn? Placed { get; private set; }
    /// <summary>What went wrong with the last thing asked for, in words for the pilot.</summary>
    public string? Problem { get; private set; }
    /// <summary>Raised when an accepted burn has been put into the flight plan.</summary>
    public event Action<PlannedBurn>? BurnPlaced;

    /// <summary>Raised when working something out has failed in a way nobody planned for. The pilot reads <see cref="Problem"/>.</summary>
    public event Action<Exception>? Failed;

    public void Go(string? destination, TripArrival arrival = TripArrival.Orbit)
    {
        if (Destination == destination && Arrival == arrival) return;
        if (Destination != destination) Plan = null;
        Destination = destination; Arrival = arrival; Due = null; Placed = null; Problem = null; Halt(ref _search); Halt(ref _burn); _again = true;
    }

    /// <summary>Asks again, even though nothing seems to have changed.</summary>
    public void Refresh() => _again = true;

    /// <summary>Call every frame.</summary>
    public void Update(FlightSession flight)
    {
        ArgumentNullException.ThrowIfNull(flight); Collect(flight);
        if (Destination is null) return;
        var other = MeetingTarget.Of(flight, Destination);
        var now = new Situation(flight, Destination, Arrival, flight.Vessel.Parent.Name, flight.Vessel.Mode == VesselMode.Landed, flight.Bodies.NBodyWindows.Count > 0, other?.Body, other is { Orbit: null }, Due, flight.Active.VesselName, flight.Crafts.Count);
        if (now.Shifting) { Halt(ref _search); Halt(ref _burn); Plan = null; Problem = "Worlds are pulling at each other. No course can be told until it is over."; _asked = now; return; }
        // Under thrust every frame brings another orbit; the answer can wait until the engine stops. In thin air it is the same, but nobody
        // can say for how long, so a search is allowed to finish on the orbit it was given and the next one follows after a while.
        _frames++; bool moved = Moved(_orbit, flight.Telemetry.Orbit?.Elements) || Moved(_others, other?.Orbit), drifting = now == _asked && moved && (Searching || _frames < Patience);
        bool busy = flight.Telemetry.ThrustNewtons > 0 || drifting, changed = now != _asked || moved || Overtaken(flight.Clock.CurrentSeconds);
        Outdated = busy && changed; if (!_again && (busy || !changed) || _again && busy && Plan is not null) return;
        if (now != _asked) { Problem = null; if (now.Flight != _asked.Flight) Placed = null; }
        _again = false; _frames = 0; _asked = now; _orbit = flight.Telemetry.Orbit?.Elements; _others = other?.Orbit; Halt(ref _search); Halt(ref _burn);
        if (TripStart.Of(flight, Destination, Due, Beyond) is not { } start) return; start = start with { Abroad = Abroad };
        string to = Destination; var arrival = Arrival; _search = Begin(job => job.Plan = Planner(start, to, arrival, job, job.Stop.Token));
    }

    /// <summary>Works out the burn for one of the plan's options and puts it into the flight plan when it is ready.</summary>
    public void Accept(FlightSession flight, TripOption? option = null)
    {
        ArgumentNullException.ThrowIfNull(flight); if (Plan is not { } plan || Preparing || Outdated) return;
        Problem = null;
        // A date can be a hundred turns away, and then an orbit that has changed ever so little is somewhere else by that time: such a burn is worked out again.
        if ((option?.Burn ?? plan.Burn) is { } ready && (option?.Window is null || flight.Telemetry.Orbit?.Elements == _orbit)) { Place(flight, ready); return; }
        if (option is null || TripStart.Of(flight, due: Due, beyond: Beyond) is not { } start) return; start = start with { Abroad = Abroad };
        _burn = Begin(job => job.Burn = TripPlanner.Leave(start, plan, option));
    }

    /// <summary>Waits for whatever is being worked out. For tests and scripted scenes, which have no frames to pass the time.</summary>
    public void Finish(FlightSession flight)
    {
        _frames = Patience; Update(flight); for (int i = 0; i < 4 && (_search ?? _burn) is { } job; i++) { job.Work!.Wait(); Update(flight); }
    }

    private static Job Begin(Action<Job> work)
    {
        var job = new Job(new());
        job.Work = Task.Run(() => { try { work(job); } catch (OperationCanceledException) { } });
        return job;
    }
    private static void Halt(ref Job? job) { job?.Stop.Cancel(); job = null; }

    private void Collect(FlightSession flight)
    {
        if (_search is { Work.IsCompleted: true } done)
        {
            _search = null; Excuse(done);
            if (done.Plan is not null) Plan = done.Plan;
        }
        if (_burn is not { Work.IsCompleted: true } solved) return;
        _burn = null; if (Excuse(solved)) return;
        if (solved.Burn is { } burn) Place(flight, burn); else Problem = "No clean way out was found on that date: a moon may be in the way. Try another.";
    }
    /// <returns>True when the job came to nothing.</returns>
    private bool Excuse(Job job)
    {
        if (job.Work!.Exception is not { } error) return false;
        Problem = Unclear; Failed?.Invoke(error.InnerException ?? error); return true;
    }
    // A course on the edge between coming back and not has no numbers. A map that says so is better than a game that stops.
    private const string Unclear = "This course is too close to call. Give it a moment, or change it a little.";

    private void Place(FlightSession flight, PlannedBurn burn)
    {
        if (burn.Node.Tick <= flight.Clock.TickCount) { Problem = "That moment has just gone by. Looking again."; _again = true; return; }
        flight.Plan.Clear(); flight.Plan.Add(burn.Node); Placed = burn; BurnPlaced?.Invoke(burn);
    }

    /// <summary>Whether the orbit is another one than the answer was worked out for. The integrator's own small change does not count.</summary>
    internal static bool Moved(OrbitalElements? before, OrbitalElements? after)
    {
        if (after is not { } b || before is not { } a) return after is null != before is null;
        if (a == b) return false;
        double t = Math.Max(a.EpochSeconds, b.EpochSeconds); var p = OrbitalMechanics.ToStateVectors(a, t); var q = OrbitalMechanics.ToStateVectors(b, t);
        return (p.Velocity - q.Velocity).Length > .02 + 1e-5 * p.Velocity.Length || (p.Position - q.Position).Length > 1e-3 * p.Position.Length;
    }
    /// <summary>Whether time has run past the first date on offer.</summary>
    private bool Overtaken(double now) => _search is null && Plan is { } plan && (plan.Burn is { } burn ? burn.AtSeconds < now : plan.Step switch
    {
        // Next to another craft distances matter more than orbits, and asking costs nothing.
        TripStep.Approach or TripStep.Arrived when plan.Meeting is not null => _frames > Patience,
        TripStep.Leave when plan.Meeting is not null => plan.Options.Any(o => o.DepartureSeconds < now),
        TripStep.Leave or TripStep.Launch => plan.Options is [var first, ..] && first.DepartureSeconds < now - 3600, TripStep.Coast => plan.NextSeconds < now, _ => false,
    });

    public void Dispose() { Halt(ref _search); Halt(ref _burn); }
}
