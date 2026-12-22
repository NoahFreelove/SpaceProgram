using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;

namespace Engine.Sim;

public sealed partial class ScenarioEventController
{
    private readonly List<(int Event, int Trigger, long Tick)> _predicted = [];
    private readonly List<(int Event, int Trigger, Vessel Vessel, CelestialBody Target, Vec3d Relative, double Radius)> _segments = [];
    internal long PlanStep(long requested)
    {
        _predicted.Clear(); _segments.Clear();
        long end = checked(_clock.TickCount + requested);
        if (_bodies.NBodyWindows.Count != 0) end = Math.Min(end, _bodies.NBodyWindows[0].DeadlineTick);
        // Integrated vessel proximity is tested on each settled fixed-tick
        // segment. Analytic celestial/rails paths use conservative subdivision.
        if (_states.Any(s => s.Phase == ScenarioEventPhase.Armed) && _vessels.Vessels.Any(v => v.Mode == VesselMode.Physics)) end = Math.Min(end, _clock.TickCount + 1);
        for (int i = 0; i < _states.Length; i++)
        {
            if (_states[i].Phase != ScenarioEventPhase.Armed) continue;
            for (int t = 0; t < _latched[i].Length; t++)
            {
                if (_latched[i][t] is not null) continue;
                var trigger = Scenario.Definitions[i].Triggers[t]; string type = EventScenario.Text(trigger, "type");
                long? due = null;
                if (type == "atTime") due = ToTick(EventScenario.Number(trigger, "seconds"));
                if (type == "afterEvent")
                {
                    var previous = _states.First(s => s.Id == EventScenario.Text(trigger, "eventId"));
                    if (previous.Phase == ScenarioEventPhase.Resolved) due = checked(previous.FinishedTick!.Value.Ticks + DelayTicks(EventScenario.Number(trigger, "delaySeconds")));
                }
                if (type == "onProximity")
                {
                    var a = BodyOrNull(EventScenario.Text(trigger, "bodyA")); var b = BodyOrNull(EventScenario.Text(trigger, "bodyB"));
                    if (a is not null && b is not null && (InWindow(a) || InWindow(b)))
                    {
                        double bend = AccelerationBound(a) + AccelerationBound(b), distance = EventScenario.Number(trigger, "distanceMeters");
                        due = EntryTick(time => a.AbsolutePosition(time) - b.AbsolutePosition(time), 0, distance, end, (time, half) =>
                        {
                            OrbitalState p = a.AbsoluteState(time), q = b.AbsoluteState(time);
                            return (p.Position - q.Position).Length - (p.Velocity - q.Velocity).Length * half - bend * half * half / 2 > distance;
                        });
                    }
                    else if (a is not null && b is not null)
                        due = EntryTick(time => a.AbsolutePosition(time) - b.AbsolutePosition(time),
                            SpeedBound(a, end) + SpeedBound(b, end), EventScenario.Number(trigger, "distanceMeters"), end);
                }
                if (type == "onVesselProximity" && BodyOrNull(EventScenario.Text(trigger, "target")) is { } target)
                    foreach (var vessel in _vessels.Vessels)
                    {
                        double radius = EventScenario.Number(trigger, "distanceMeters");
                        if (vessel.Mode == VesselMode.Physics)
                        { _segments.Add((i, t, vessel, target, vessel.AbsolutePosition(_clock.CurrentSeconds) - target.AbsolutePosition(_clock.CurrentSeconds), radius)); continue; }
                        double localSpeed = vessel.Mode == VesselMode.Landed
                            ? (vessel.Parent.Rotation?.AngularVelocity.Length ?? 0) * vessel.LandedBodyFixedPosition.Length : OrbitSpeed(vessel.Orbit);
                        long? entry = EntryTick(time => vessel.AbsolutePosition(time) - target.AbsolutePosition(time),
                            localSpeed + SpeedBound(vessel.Parent, end) + SpeedBound(target, end), radius, end);
                        if (entry is not null) due = due is null ? entry : Math.Min(due.Value, entry.Value);
                    }
                if (due > _clock.TickCount && due <= end) { end = due.Value; _predicted.Add((i, t, due.Value)); }
            }
        }
        return Math.Max(1, end - _clock.TickCount);
    }
    private void LatchPredictions()
    {
        foreach (var predicted in _predicted)
            if (predicted.Tick <= _clock.TickCount) _latched[predicted.Event][predicted.Trigger] ??= predicted.Tick;
        _predicted.Clear();
        foreach (var segment in _segments)
        {
            Vec3d end = segment.Vessel.AbsolutePosition(_clock.CurrentSeconds) - segment.Target.AbsolutePosition(_clock.CurrentSeconds);
            Vec3d delta = end - segment.Relative;
            double fraction = delta.LengthSquared > 0 ? Math.Clamp(-Vec3d.Dot(segment.Relative, delta) / delta.LengthSquared, 0, 1) : 0;
            if ((segment.Relative + delta * fraction).Length <= segment.Radius) _latched[segment.Event][segment.Trigger] ??= _clock.TickCount;
        }
        _segments.Clear();
    }
    private bool InWindow(CelestialBody body) => _bodies.NBodyWindows.Any(w => w.Contains(body));
    /// <summary>No path of this body can curve harder than this. Inside a window the speed alone is a useless
    /// bound: allowing for the worst acceleration over hours, it says anything could be anywhere.</summary>
    private double AccelerationBound(CelestialBody body)
    {
        if (body.Parent is null) return 0;
        if (!InWindow(body)) { double nearest = body.Orbit!.Value.PeriapsisRadius; return body.Parent.GravitationalParameter / nearest / nearest + AccelerationBound(body.Parent); }
        double sum = 0;
        foreach (var other in _system.Bodies)
            if (!ReferenceEquals(body, other)) { double contact = body.Radius + other.Radius; sum += other.GravitationalParameter / contact / contact; }
        return sum;
    }
    private double SpeedBound(CelestialBody body, long end)
    {
        if (body.Parent is null) return 0;
        if (_bodies.NBodyWindows.Any(w => w.Contains(body)))
        {
            double acceleration = 0;
            foreach (var other in _system.Bodies)
                if (!ReferenceEquals(body, other))
                { double distance = body.Radius + other.Radius; acceleration += other.GravitationalParameter / distance / distance; }
            return body.AbsoluteState(_clock.CurrentSeconds).Velocity.Length + acceleration * (end - _clock.TickCount) * _clock.FixedDeltaTime;
        }
        return OrbitSpeed(body.Orbit!.Value) + SpeedBound(body.Parent, end);
    }
    private static double OrbitSpeed(OrbitalElements orbit) => Math.Sqrt(orbit.GravitationalParameter * (2 / orbit.PeriapsisRadius - 1 / orbit.SemiMajorAxis));
    private long? EntryTick(Func<double, Vec3d> relative, double speed, double radius, long end, Func<double, double, bool>? outOfReach = null)
    {
        int work = 0;
        long? best = null;
        Search(_clock.CurrentSeconds, _clock.ToSeconds(new SimTime(end)), 0);
        return best;
        void Search(double lo, double hi, int depth)
        {
            if (best is { } known && ToTick(lo) >= known) return;
            if (++work > 65536 || depth > 60) throw new InvalidOperationException("event-proximity-work-limit: uncertain interval requires smaller advance.");
            double mid = lo + (hi - lo) * .5;
            if (outOfReach is not null ? outOfReach(mid, (hi - lo) * .5) : relative(mid).Length - speed * (hi - lo) * .5 > radius) return;
            Sample(lo); Sample(mid); Sample(hi);
            void Sample(double time)
            {
                if (relative(time).Length > radius) return;
                long tick = Math.Max(_clock.TickCount + 1, ToTick(time));
                best = best is null ? tick : Math.Min(best.Value, tick);
            }
            if (best is { } bound && Math.Max(_clock.TickCount + 1, ToTick(lo)) >= bound) return;
            if (mid == lo || mid == hi)
                throw new InvalidOperationException("event-proximity-work-limit: unresolved grazing contact; interval was not discarded.");
            Search(lo, mid, depth + 1); Search(mid, hi, depth + 1);
        }
    }
}
