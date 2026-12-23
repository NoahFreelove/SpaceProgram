using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Engine.Sim;
using Game.Core.Flight;

namespace Game.Core.World;

/// <summary>A stray that has been found and can be passed from here.</summary>
public sealed record StrayOffer(Stray Stray, string Name, Detour Detour);

/// <summary>How near the present path comes to a stray.</summary>
public sealed record StrayPass(double At, double Distance, double Speed);

/// <summary>Looks out for strays while a craft is on its way. One search per course finds everything that will come into view along it;
/// after that it is a matter of waiting for the day. The searching happens on another thread, on a copy of the world.</summary>
/// <remarks>Belongs to one thread, the one that owns the flight. What comes into view when follows from the course alone, so warp and
/// frame rate change nothing about it.</remarks>
public sealed class StrayWatch(IReadOnlyList<StrayField> fields) : IDisposable
{
    private sealed class Job { internal readonly CancellationTokenSource Stop = new(); internal Task? Work; internal StrayRoute? Route; internal List<Sighting>? Ahead; internal StrayOffer[] Offers = []; }
    /// <summary>What a search hangs on besides the course itself.</summary>
    private readonly record struct Course(FlightSession Flight, string Craft, string Around, string? Target, double Eyes, int Watched);

    /// <summary>Prices are worked out again after this much of what was left of the way when they were.</summary>
    private const double Stale = .02;
    private Job? _job; private Course _course; private OrbitalElements? _orbit; private double _asked = double.NaN; private int _known = -1; private List<Sighting> _ahead = [];

    public IReadOnlyList<StrayField> Fields => fields;
    /// <summary>Found, and within reach from here, the cheapest first.</summary>
    public IReadOnlyList<StrayOffer> Offers { get; private set; } = [];
    /// <summary>The way the craft is on, or null while it is not on one that leads past strays.</summary>
    public StrayRoute? Route { get; private set; }
    public bool Searching => _job is not null;
    /// <summary>Works everything out on the spot, for tests and scripted scenes.</summary>
    internal bool AtOnce { get; set; }
    /// <summary>Raised when a search has failed in a way nobody planned for. There are no strays that day, and the flight goes on.</summary>
    public event Action<Exception>? Failed;

    public Stray? Find(string id) { foreach (var f in fields) if (f.Find(id) is { } stray) return stray; return null; }
    internal StrayField? FieldOf(string id) => fields.FirstOrDefault(f => f.Find(id) is not null);
    public bool Covers(string body) { foreach (var f in fields) if (f.Family.Around == body) return true; return false; }

    /// <summary>Still to come into view on this course, soonest first. For planning ahead, not for telling the pilot.</summary>
    internal IReadOnlyList<Sighting> Ahead => _ahead;

    /// <summary>Call after every tick.</summary>
    /// <param name="watched">The families something aboard can look out for.</param>
    /// <param name="eyes">How far this craft sees, 1 as a rule.</param>
    /// <param name="known">Found already and not passed yet, by id, with their names.</param>
    internal void Update(FlightSession flight, IReadOnlyList<StrayField> watched, double eyes, IReadOnlyCollection<KeyValuePair<string, string>> known)
    {
        Collect(); var t = flight.Telemetry;
        if (!Covers(flight.Vessel.Parent.Name) || flight.Vessel.Mode == VesselMode.Landed || t.Orbit?.Elements is not { } orbit || flight.Bodies.NBodyWindows.Count > 0) { Clear(); return; }
        var course = new Course(flight, flight.Active.VesselName, flight.Vessel.Parent.Name, flight.Target, eyes, watched.Count); bool other = course != _course || TripDesk.Moved(_orbit, orbit); double now = flight.Clock.CurrentSeconds;
        if (!other && _job is not null) return;
        // Every frame under thrust brings another course. The answer can wait until the engine stops.
        if (other && t.ThrustNewtons > 0) { if (_job is not null) { _job.Stop.Cancel(); _job = null; } if (_ahead.Count > 0) _ahead = []; return; }
        bool stale = known.Count != _known || known.Count > 0 && Math.Abs(now - _asked) > Math.Max(3600, Stale * ((Route?.ArriveAt ?? now) - now)); if (!other && !stale) return;
        if (TripStart.Of(flight) is not { } start) return;
        _job?.Stop.Cancel(); _course = course; _orbit = orbit; _asked = now; _known = known.Count; if (other) { _ahead = []; Offers = []; Route = null; }
        var names = known.ToArray(); var job = _job = new(); bool whole = other;
        void Search()
        {
            if ((job.Route = StrayRoute.Of(start, course.Target)) is not { } route) return; var stop = job.Stop.Token;
            job.Offers = names.Select(k => (k.Key, Name: k.Value, Stray: Find(k.Key))).Where(k => k.Stray?.Family.Around == route.Centre.Name)
                .Select(k => Detours.Best(route, k.Stray!.Orbit, now + Detours.Lead, k.Stray.Family.Limit) is { } way ? new StrayOffer(k.Stray, k.Name, way) : null).OfType<StrayOffer>().OrderBy(o => o.Detour.Cost).ToArray();
            var ids = names.Select(k => k.Key).ToHashSet(StringComparer.Ordinal); if (whole) job.Ahead = Detours.Along(route, watched, now, eyes, ids.Contains, stop);
        }
        if (AtOnce) { Search(); job.Work = Task.CompletedTask; Collect(); } else job.Work = Task.Run(() => { try { Search(); } catch (OperationCanceledException) { } });
    }

    /// <summary>Waits for the answer that is being worked out, for scripted scenes.</summary>
    public void Finish() { _job?.Work?.Wait(); Collect(); }

    private void Collect()
    {
        if (_job is not { Work.IsCompleted: true } done) return; _job = null;
        if (done.Work!.Exception is { } error) { Failed?.Invoke(error.InnerException ?? error); return; }
        Route = done.Route; Offers = done.Offers; if (done.Ahead is { } ahead) _ahead = ahead;
    }
    private void Clear()
    {
        if (_job is not null) { _job.Stop.Cancel(); _job = null; }
        if (_orbit is null && Route is null) return; _orbit = null; _course = default; Route = null; Offers = []; _ahead = []; _known = -1;
    }

    /// <summary>Takes out what has come into view by now.</summary>
    internal IReadOnlyList<Sighting> Seen(double now)
    {
        if (_ahead.Count == 0 || _ahead[0].At > now) return []; int n = _ahead.TakeWhile(s => s.At <= now).Count(); var seen = _ahead.GetRange(0, n); _ahead.RemoveRange(0, n); return seen;
    }
    /// <summary>Puts something just found on the list without waiting for the next search.</summary>
    internal void Add(StrayOffer offer) { Offers = Offers.Where(o => o.Stray.Id != offer.Stray.Id).Append(offer).OrderBy(o => o.Detour.Cost).ToArray(); _known++; }

    /// <summary>The burn that leads to a stray from the course the craft is on now, or null when it is out of reach.</summary>
    /// <param name="limit">Dearer than this is out of reach, m/s.</param>
    public PlannedBurn? BurnFor(FlightSession flight, Stray stray, string name, double limit)
    {
        ArgumentNullException.ThrowIfNull(flight); ArgumentNullException.ThrowIfNull(stray); if (TripStart.Of(flight) is not { } start || StrayRoute.Of(start, flight.Target) is not { } route) return null;
        return Detours.Best(route, stray.Orbit, flight.Clock.CurrentSeconds + Detours.Lead, limit) is { } way ? Detours.Burn(route, flight.Clock, stray, name, way) : null;
    }

    /// <summary>Where the present course passes a stray, or null while it has none.</summary>
    /// <param name="around">About when that ought to be, clock seconds; the nearest pass on the way is taken unless given.</param>
    public static StrayPass? PassOf(FlightSession flight, Stray stray, double? around = null)
    {
        ArgumentNullException.ThrowIfNull(flight); ArgumentNullException.ThrowIfNull(stray);
        if (flight.Vessel.Parent.Name != stray.Family.Around || flight.Telemetry.Orbit?.Elements is not { } orbit) return null; double now = flight.Clock.CurrentSeconds, until = around is { } t ? now + 1.5 * Math.Max(3600, t - now) : now + Math.Min(9.2e6, orbit.Period);
        var near = TrajectoryPlan.Closest(flight.Vessel.Parent, orbit, stray.At, now, until); return new(near.TimeSeconds, near.Distance, near.RelativeSpeed);
    }

    public void Dispose() { _job?.Stop.Cancel(); _job = null; }
}
