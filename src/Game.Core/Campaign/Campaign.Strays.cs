using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Core.Campaigns;

/// <summary>A stray the craft is passing at this moment, close enough to measure.</summary>
public sealed record StrayBeside(Stray Stray, string Name, double Distance);

/// <summary>What a craft can do about a stray and still get where it is going.</summary>
public enum StrayReach { Spare, NoStop, TooDear }

// Strays: small bodies on orbits of their own that a craft may find on its way from one world to another, and go by way of if it has the fuel.
// The world knows nothing about them. They pull at nothing, nothing can hit them, and a player who never looks loses nothing.
public sealed partial class Campaign
{
    /// <summary>The clock comes down this long before the measuring can begin, seconds.</summary>
    private const double Ahead = 60;
    private StrayWatch? _strays; private StrayBeside? _beside; private string _strayName = "", _strayAbout = "", _straySize = ""; private double _strayCost;
    private StrayPass? _pass; private OrbitalElements? _passOf; private string? _passId; private bool _called;

    /// <summary>Who is looking out for them, and what has been found within reach.</summary>
    public StrayWatch Strays => _strays ??= new(StrayField.All(Content.Database, Content.World.Build(), Content.Home.Body, State.Seed));
    /// <summary>The stray going by right now, or null.</summary>
    public StrayBeside? Beside => _beside;
    /// <summary>The stray the craft is on its way to, by name, and where its present course passes it.</summary>
    public (Stray Stray, string Name, StrayPass? Pass)? Visiting => State.Detour is { } d && Strays.Find(d.Id) is { } stray ? (stray, NameOf(d.Id), _passId == d.Id ? _pass : null) : null;
    private string NameOf(string id) => State.Strays.GetValueOrDefault(id)?.Name ?? "";

    /// <summary>Found and not passed yet.</summary>
    private KeyValuePair<string, string>[] OpenStrays => State.Strays.Where(s => s.Value.PassedAt is null).Select(s => KeyValuePair.Create(s.Key, s.Value.Name)).ToArray();

    /// <summary>What a detour may cost without giving up the stop at the end of the trip, m/s. A craft that could not have stopped anyway may spend it all.</summary>
    public double SpareFor(FlightSession session)
    {
        ArgumentNullException.ThrowIfNull(session); double have = session.Telemetry.TotalDeltaV - TripPlanner.Reserve, stop = Strays.Route?.Stop ?? 0; return Math.Max(0, have >= stop ? have - stop : have);
    }

    public StrayReach ReachOf(FlightSession session, StrayOffer offer)
    {
        ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(offer); double have = session.Telemetry.TotalDeltaV - TripPlanner.Reserve, stop = Strays.Route?.Stop ?? 0;
        return offer.Detour.Cost > have ? StrayReach.TooDear : have >= stop && offer.Detour.Cost > have - stop ? StrayReach.NoStop : StrayReach.Spare;
    }
    /// <summary>The instrument aboard that gets the most out of this kind, by name, or null.</summary>
    public string? FavouredBy(FlightSession session, StrayKind kind)
    {
        ArgumentNullException.ThrowIfNull(session); ArgumentNullException.ThrowIfNull(kind); if (kind.Favours is not { } reading || Content.Parts.InstrumentsFor(reading) is not { Count: > 0 } parts) return null;
        return session.Active.Loadout.Parts.FirstOrDefault(p => parts.Contains(p.Definition.Id))?.Definition.Name;
    }

    /// <summary>Puts the burn that leads past a stray into the flight plan. Returns what is in the way of it, or null.</summary>
    public string? Visit(FlightSession session, string id)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (State.Strays.GetValueOrDefault(id) is not { PassedAt: null } found || Strays.Find(id) is not { } stray) return "Nobody has seen that one lately.";
        if (Strays.BurnFor(session, stray, found.Name, Math.Max(4 * stray.Family.Limit, session.Telemetry.TotalDeltaV)) is not { } burn) return $"{found.Name} is out of reach by now.";
        session.Plan.Clear(); session.Plan.Add(burn.Node); State.Detour = new(id, burn.ArrivalSeconds!.Value); _passId = null; _called = false; return null;
    }
    /// <summary>Thinks better of it. The plan is left to whoever made it.</summary>
    public void DropVisit() { State.Detour = null; _passId = null; }

    /// <summary>After every tick: what has come into view, what is going by, and when the clock has to slow down for it.</summary>
    private void LookOut(FlightSession session, double before)
    {
        _beside = null; string around = session.Vessel.Parent.Name; if (Here is not null) { LookBack(session); return; } if (!Strays.Covers(around)) { if (State.Detour is not null) DropVisit(); session.Appointment = null; return; }
        double now = session.Clock.CurrentSeconds; var watch = Strays; var open = OpenStrays;
        watch.Update(session, watch.Fields.Where(f => CanWatch(session, f.Family)).ToArray(), Effect(s => s.Sight), open);
        Find(session, watch.Seen(now)); GoBy(session, before, now); Appoint(session, now);
    }
    private bool CanWatch(FlightSession session, StrayFamily family) => session.Active.HasControl && (family.Watch is not { } watch || Content.Parts.InstrumentsFor(watch) is not { Count: > 0 } parts
        || session.Active.Loadout.Parts.Any(p => parts.Contains(p.Definition.Id)));

    private void Find(FlightSession session, IReadOnlyList<Sighting> seen)
    {
        Sighting? best = null; bool stop = false; double have = session.Telemetry.TotalDeltaV - TripPlanner.Reserve;
        foreach (var s in seen)
        {
            // Out of reach it may as well not be there, and one that has been passed already is no news.
            if (s.Detour.Cost > have || State.Strays.ContainsKey(s.Stray.Id)) continue;
            bool worth = WorthStopping(session, s); int named = State.Strays.Keys.Count(id => id.StartsWith(s.Stray.Family.Id + "/", StringComparison.Ordinal));
            string name = Strays.FieldOf(s.Stray.Id)!.NameFor(named); State.Strays[s.Stray.Id] = new(name, State.TimeSeconds); State.Count("straysFound"); Strays.Add(new(s.Stray, name, s.Detour));
            if (best is null || worth && !stop) best = s; stop |= worth;
        }
        if (best is null || !stop) return;
        if (session.RequestedWarp > 1 || session.WarpTarget is not null) session.CancelWarp();
        About(best.Stray, best.Detour.Cost); SignalStray("strayFound", best.Stray, best.Detour.Cost); Notice(new(NoticeKind.StrayFound, NameOf(best.Stray.Id), best.Detour.Cost, best.Stray.Id));
    }

    /// <summary>Whether to call the pilot: the craft can spare the fuel, and nothing as good is on offer already.</summary>
    private bool WorthStopping(FlightSession session, Sighting s)
    {
        double spare = SpareFor(session); if (State.Detour is not null || s.Detour.Cost > spare) return false;
        var rivals = Strays.Offers.Where(o => o.Detour.Cost <= spare).ToArray(); return rivals.All(o => o.Stray.Kind != s.Stray.Kind && s.Detour.Cost < 1.5 * o.Detour.Cost || s.Detour.Cost < .6 * o.Detour.Cost);
    }

    private void GoBy(FlightSession session, double before, double now)
    {
        // One that has been passed is still in the window for a while.
        var about = State.Strays.Where(s => s.Value.PassedAt is not { } at || State.TimeSeconds - at < 21600).ToArray(); if (about.Length == 0) return; var own = session.Vessel.ParentRelativeState(now);
        foreach (var (id, found) in about)
        {
            string name = found.Name;
            if (Strays.Find(id) is not { } stray || stray.Family.Around != session.Vessel.Parent.Name) continue;
            var its = stray.At(now); Vec3d gap = its.Position - own.Position, drift = its.Velocity - own.Velocity; double reach = stray.Family.Pass, far = gap.Length;
            if (far <= reach && (_beside is null || far < _beside.Distance)) _beside = new(stray, name, far); if (found.PassedAt is not null) continue;
            if (far - drift.Length * (now - before) > reach) continue;
            // At a few kilometres a second it is over between two looks when time runs fast, so the nearest point is worked out and not waited for.
            double past = Vec3d.Dot(gap, drift) / drift.LengthSquared; if (past < 0 || past > now - before || (gap - drift * past).Length is var near && near > reach) continue;
            State.Strays[id] = State.Strays[id] with { PassedAt = State.TimeSeconds, Distance = near, By = Record.Vessel }; State.Count("straysPassed"); Changed();
            if (State.Detour?.Id == id) DropVisit(); About(stray, 0); SignalStray("strayPassed", stray, near); Notice(new(NoticeKind.StrayPassed, name, near, id));
        }
    }

    private void Appoint(FlightSession session, double now)
    {
        double? next = null;
        if (State.Detour is { } visit && Strays.Find(visit.Id) is { } stray)
        {
            if (now > visit.PassAt + 2 * 21600) DropVisit();   // it went by without us
            else if (session.Telemetry.ThrustNewtons <= 0 && session.Plan.Next is null && session.Telemetry.Orbit?.Elements is { } orbit)
            {
                if (_passId != visit.Id || TripDesk.Moved(_passOf, orbit) || _pass is { } p && p.At - now < 7200 && _passOf != orbit && session.Clock.TickCount % 100 == 0)
                { _pass = StrayWatch.PassOf(session, stray, visit.PassAt); _passOf = orbit; _passId = visit.Id; if (_pass is not null) State.Detour = visit with { PassAt = _pass.At }; }
                if (_pass is { } pass && pass.Distance < stray.Family.Pass)
                {
                    // Once is enough: the pass is worked out again and again on the way in, and moves by a second or two each time.
                    double open = pass.At - Math.Sqrt(stray.Family.Pass * stray.Family.Pass - pass.Distance * pass.Distance) / Math.Max(1, pass.Speed) - Ahead;
                    if (open > now + 600) _called = false; if (!_called) { if (now < open - FlightSession.TickSeconds) next = open; else { _called = true; session.CancelWarp(); } }
                }
            }
        }
        else foreach (var s in Strays.Ahead) if (!State.Strays.ContainsKey(s.Stray.Id) && WorthStopping(session, s)) { next = s.At; break; }
        session.Appointment = next;
    }

    private void About(Stray stray, double cost)
    { _strayName = NameOf(stray.Id); _strayAbout = stray.Kind.About; _straySize = Units.Distance(Math.Round(stray.Radius / 50) * 100); _strayCost = cost; }
    private void SignalStray(string name, Stray stray, double magnitude) => _facts!.Signals.Add(new(name, stray.Kind.Id, magnitude, stray.Kind.Name));
}
