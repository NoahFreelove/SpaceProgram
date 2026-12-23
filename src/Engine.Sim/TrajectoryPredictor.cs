using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

/// <summary>How a predicted trajectory leg ends.</summary>
public enum TrajectoryTransition
{
    /// <summary>No transition inside the horizon — the leg is open-ended.</summary>
    None,

    /// <summary>Leaves the parent's sphere of influence (to the grandparent).</summary>
    SoiExit,

    /// <summary>Enters a child body's sphere of influence.</summary>
    SoiEntry,
}

/// <summary>
/// Patched-conics trajectory prediction (Phase 5): given elements around a
/// body, find the SOI transitions ahead and the conic legs between them.
/// Pure functions of (elements, timeline) — the prediction the engine
/// serves to the game's (later, game-side) maneuver UI, and the same code
/// the mode controller uses to schedule rails SOI transitions as
/// exact-tick events.
/// </summary>
/// <remarks>
/// Transition ticks are resolved to THE first tick strictly inside the new
/// sphere (integer bisection over ticks after a coarse analytic/scan pass),
/// so a prediction and the controller's scheduled handoff land on the
/// identical tick by construction. Horizon and scan resolution notes in
/// PRECISION.md §18.
/// </remarks>
public static class TrajectoryPredictor
{
    /// <summary>One conic leg of a predicted trajectory.</summary>
    /// <param name="Body">The SOI parent for this leg.</param>
    /// <param name="Elements">The conic around <paramref name="Body"/>.</param>
    /// <param name="StartTick">First tick of the leg.</param>
    /// <param name="TransitionTick">Tick the leg ends (first tick inside the
    /// next sphere / outside this one), or null if open.</param>
    /// <param name="Transition">How the leg ends.</param>
    /// <param name="NextBody">The next leg's SOI parent, or null.</param>
    public sealed record Leg(
        CelestialBody Body,
        OrbitalElements Elements,
        SimTime StartTick,
        SimTime? TransitionTick,
        TrajectoryTransition Transition,
        CelestialBody? NextBody);

    /// <summary>
    /// Predicts up to <paramref name="maxLegs"/> conic legs starting from
    /// <paramref name="elements"/> around <paramref name="parent"/> at
    /// <paramref name="startTick"/>.
    /// </summary>
    /// <param name="horizonSeconds">How far past each leg's start to search
    /// for transitions. Default: two orbital periods (elliptic) — bounded
    /// for hyperbolic legs by the analytic exit time.</param>
    public static IReadOnlyList<Leg> Predict(
        CelestialBody parent, in OrbitalElements elements, SimClock clock,
        SimTime startTick, int maxLegs = 3, double horizonSeconds = 0.0)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(clock);
        if (maxLegs < 1)
            throw new ArgumentOutOfRangeException(nameof(maxLegs));

        var legs = new List<Leg>();
        CelestialBody body = parent;
        OrbitalElements current = elements;
        SimTime tick = startTick;

        for (int i = 0; i < maxLegs; i++)
        {
            SimTime? transitionTick = NextSoiTransition(
                body, current, clock, tick, out CelestialBody? next, horizonSeconds);
            if (transitionTick is not { } tt || next is null)
            {
                legs.Add(new Leg(body, current, tick, null, TrajectoryTransition.None, null));
                return legs;
            }

            TrajectoryTransition kind = next == body.Parent
                ? TrajectoryTransition.SoiExit
                : TrajectoryTransition.SoiEntry;
            legs.Add(new Leg(body, current, tick, tt, kind, next));

            // Hand off exactly the way the controller will: conserve the
            // absolute state at the transition tick.
            double t = clock.ToSeconds(tt);
            OrbitalState vesselAbs = Compose(body, current, t);
            OrbitalState nextAbs = next.AbsoluteState(t);
            current = OrbitalMechanics.FromStateVectors(
                vesselAbs.Position - nextAbs.Position,
                vesselAbs.Velocity - nextAbs.Velocity,
                next.GravitationalParameter, t);
            body = next;
            tick = tt;
        }
        return legs;
    }

    /// <summary>
    /// Finds the first SOI transition after <paramref name="startTick"/>:
    /// analytic solve for exiting the parent's sphere, coarse scan +
    /// tick-bisection for entering a child's. Returns null when nothing
    /// happens inside the horizon. <paramref name="newParent"/> is the body
    /// taken over (grandparent on exit, child on entry).
    /// </summary>
    public static SimTime? NextSoiTransition(
        CelestialBody parent, in OrbitalElements elements, SimClock clock,
        SimTime startTick, out CelestialBody? newParent, double horizonSeconds = 0.0)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(clock);
        elements.Validate();
        newParent = null;

        double startSeconds = clock.ToSeconds(startTick);
        double exitSeconds = ExitTimeSeconds(parent, elements, startSeconds);
        double horizon = horizonSeconds > 0.0
            ? horizonSeconds
            : elements.IsHyperbolic
                ? double.PositiveInfinity
                : 2.0 * elements.Period;
        double scanEnd = Math.Min(startSeconds + horizon, exitSeconds);

        // Earliest child-SOI entry inside [start, scanEnd].
        double bestEntry = double.PositiveInfinity;
        CelestialBody? bestChild = null;
        foreach (CelestialBody child in parent.Children)
        {
            double entry = FindEntrySeconds(child, elements, startSeconds, scanEnd);
            if (entry < bestEntry)
            {
                bestEntry = entry;
                bestChild = child;
            }
        }

        OrbitalElements captured = elements;   // locals are capturable; in-params are not
        if (bestChild is not null && bestEntry <= exitSeconds)
        {
            newParent = bestChild;
            return BisectFirstTickInside(
                t => (OrbitalMechanics.ToStateVectors(captured, t).Position
                      - bestChild.ParentRelativeState(t).Position).Length < bestChild.SoiRadius,
                bestEntry, clock);
        }
        if (double.IsFinite(exitSeconds) && exitSeconds <= startSeconds + horizon && parent.Parent is not null)
        {
            newParent = parent.Parent;
            CelestialBody p = parent;
            return BisectFirstTickInside(
                t => OrbitalMechanics.ToStateVectors(captured, t).Position.Length > p.SoiRadius,
                exitSeconds, clock);
        }
        return null;
    }

    /// <summary>
    /// First tick strictly inside the parent's atmosphere (r &lt;
    /// <see cref="CelestialBody.AtmosphereTopRadius"/>) at or after
    /// <paramref name="startTick"/>, or null when the orbit never dips in
    /// (Phase 7). Rails propagation cannot represent drag, so the mode
    /// controller schedules this as an exact-tick forced rails→physics
    /// event — the same machinery as SOI transitions. Analytic inbound
    /// crossing (the mirror of the outbound SOI-exit solve) seeds an
    /// integer tick bisection; a state already inside returns
    /// <paramref name="startTick"/> immediately.
    /// </summary>
    public static SimTime? NextAtmosphereEntry(
        CelestialBody parent, in OrbitalElements elements, SimClock clock, SimTime startTick)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(clock);
        elements.Validate();   // argument checks do not depend on having air
        return parent.Atmosphere is null
            ? null
            : NextRadiusCrossing(parent, elements, clock, startTick, parent.AtmosphereTopRadius);
    }

    /// <summary>
    /// First tick strictly inside <paramref name="radius"/> at or after
    /// <paramref name="startTick"/>, or null when the orbit never dips that
    /// low. The generalization of <see cref="NextAtmosphereEntry"/> (round 7):
    /// the mode controller schedules the same exact-tick forced rails→physics
    /// event against a body's PHYSICS altitude, which for an airless body is
    /// the only such boundary there is.
    /// </summary>
    /// <remarks>
    /// Analytic inbound crossing seeding an integer-tick bisection, so the
    /// answer is a tick index and not a continuous-valued time — that is
    /// what makes it survive 1e6× warp. The FP-boundary guards below were bought with a
    /// prior review (wf_c4f034e1-cf8) and are unchanged; only the radius they
    /// solve against is now a parameter.
    /// </remarks>
    public static SimTime? NextRadiusCrossing(
        CelestialBody parent, in OrbitalElements elements, SimClock clock, SimTime startTick,
        double radius)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(clock);
        elements.Validate();
        if (!double.IsFinite(radius) || radius <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(radius), radius,
                "Crossing radius must be finite and > 0.");

        double rTop = radius;
        if (elements.PeriapsisRadius >= rTop)
            return null;

        double startSeconds = clock.ToSeconds(startTick);
        if (OrbitalMechanics.ToStateVectors(elements, startSeconds).Position.Length < rTop)
            return startTick;

        double a = elements.SemiMajorAxis;
        double e = elements.Eccentricity;
        double coarse;
        if (!elements.IsHyperbolic)
        {
            if (elements.ApoapsisRadius <= rTop)
                return startTick;   // whole orbit inside — enter immediately
            // r = a(1 − e·cosE) = rTop; the INBOUND crossing is E = −E*
            // (approaching periapsis), i.e. mean anomaly −M*.
            double cosE = (1.0 - rTop / a) / e;
            double eAtTop = Math.Acos(Math.Clamp(cosE, -1.0, 1.0));
            double meanAtTop = eAtTop - e * Math.Sin(eAtTop);
            double n = elements.MeanMotion;
            double mAfter = elements.MeanAnomalyAt(startSeconds);
            double k = Math.Ceiling((mAfter - (-meanAtTop)) / (2.0 * Math.PI));
            coarse = elements.EpochSeconds +
                (-meanAtTop + k * 2.0 * Math.PI - elements.MeanAnomalyAtEpoch) / n;
            // Boundary FP (adversarial review wf_c4f034e1-cf8): with the
            // vessel ~1 ULP outside the crossing, mAfter rounds a hair past
            // −M* and the ceiling overcounts k — deferring the forced entry
            // by a WHOLE ORBIT. A legitimate future crossing is always at
            // least the atmosphere-transit time short of a full period, so
            // anything within a tick of one period away means the crossing
            // is NOW; same for a sub-ULP undershoot below start.
            if (coarse - startSeconds >= elements.Period - clock.FixedDeltaTime)
                coarse = startSeconds;
            coarse = Math.Max(coarse, startSeconds);
        }
        else
        {
            // Inbound branch H = −H*: M = e·sinh(−H*) − (−H*) = −M*.
            double coshH = (1.0 - rTop / a) / e;
            if (coshH < 1.0)
                return startTick;
            double hAtTop = Math.Acosh(coshH);
            double meanAtTop = e * Math.Sinh(hAtTop) - hAtTop;
            coarse = elements.EpochSeconds +
                (-meanAtTop - elements.MeanAnomalyAtEpoch) / elements.MeanMotion;
            // Genuinely-past crossings (outbound beyond the top) sit whole
            // seconds in the past — those have no future entry. A sub-tick
            // undershoot is the same FP-on-the-boundary case as above
            // (review wf_c4f034e1-cf8): the crossing is NOW, not missed.
            if (coarse < startSeconds - clock.FixedDeltaTime)
                return null;   // the single periapsis pass is behind us
            coarse = Math.Max(coarse, startSeconds);
        }

        OrbitalElements captured = elements;
        return BisectFirstTickInside(
            t => OrbitalMechanics.ToStateVectors(captured, t).Position.Length < rTop,
            coarse, clock);
    }

    /// <summary>Analytic time the orbit's radius reaches the parent's SOI
    /// radius outbound, or +∞ (bound orbit staying inside / root parent).</summary>
    private static double ExitTimeSeconds(CelestialBody parent, in OrbitalElements elements, double after)
    {
        if (double.IsPositiveInfinity(parent.SoiRadius))
            return double.PositiveInfinity;

        double a = elements.SemiMajorAxis;
        double e = elements.Eccentricity;
        double soi = parent.SoiRadius;

        if (!elements.IsHyperbolic)
        {
            if (elements.ApoapsisRadius <= soi)
                return double.PositiveInfinity;
            // r = a(1 − e·cosE) = soi, outbound branch E ∈ (0, π).
            double cosE = (1.0 - soi / a) / e;
            double eAtSoi = Math.Acos(Math.Clamp(cosE, -1.0, 1.0));
            double meanAtSoi = eAtSoi - e * Math.Sin(eAtSoi);
            // First outbound crossing at or after `after` (period-wrapped).
            double n = elements.MeanMotion;
            double mAfter = elements.MeanAnomalyAt(after);
            double period = elements.Period;
            double k = Math.Ceiling((mAfter - meanAtSoi) / (2.0 * Math.PI));
            double tCross = elements.EpochSeconds + (meanAtSoi + k * 2.0 * Math.PI - elements.MeanAnomalyAtEpoch) / n;
            if (tCross < after)
                tCross += period;
            return tCross;
        }
        else
        {
            // coshH = (1 − soi/a)/e — a < 0 makes this ≥ 1 for soi ≥ periapsis.
            double coshH = (1.0 - soi / a) / e;
            if (coshH < 1.0)
                return after;   // already outside somehow: exit immediately
            double hAtSoi = Math.Acosh(coshH);
            double meanAtSoi = e * Math.Sinh(hAtSoi) - hAtSoi;   // outbound (positive) branch
            double t = elements.EpochSeconds + (meanAtSoi - elements.MeanAnomalyAtEpoch) / elements.MeanMotion;
            return Math.Max(t, after);
        }
    }

    /// <summary>Coarse scan for the first time the vessel is inside the
    /// child's SOI. Step: SOI radius over a conservative relative-speed
    /// bound, so a sphere cannot be stepped over (PRECISION.md §18).</summary>
    private static double FindEntrySeconds(
        CelestialBody child, in OrbitalElements elements, double start, double end)
    {
        if (end <= start)
            return double.PositiveInfinity;

        if (RadialRangesDisjoint(child, elements))
            return double.PositiveInfinity;

        double vVesselMax = MaxSpeed(elements);
        double childOrbitSpeed = MaxSpeed(child.Orbit!.Value);
        double step = child.SoiRadius / (2.0 * (vVesselMax + childOrbitSpeed));
        step = Math.Max(step, 1.0);   // never busier than 1 Hz scanning

        var vesselPositions = new OrbitalMechanics.PositionEvaluator(elements);
        // A promoted child's live state is not its stored rails conic.
        bool childOnRails = child.WindowInternal is null;
        var childPositions = childOnRails
            ? new OrbitalMechanics.PositionEvaluator(child.Orbit!.Value) : default;
        double relativeSpeedBound = (vVesselMax + childOrbitSpeed) * (1.0 + 1e-12);

        foreach ((double from, double to) in PassesWithinReach(child, elements, start, end))
        for ((double t, bool boundSamples) = (from, CanBoundScan(child, elements, from, to, out double allowance)); t <= to; t += step)
        {
            double distance = (vesselPositions.At(t)
                               - (childOnRails ? childPositions.At(t) : child.ParentRelativeState(t).Position)).Length;
            if (distance < child.SoiRadius)
                return t;

            if (boundSamples)
            {
                // Distance can shrink by at most the sum of the two maximum
                // orbital speeds. Retain every original t += step operation:
                // jumping by k*step would change the scan's rounding/grid.
                double anchor = t;
                double clearance = distance - child.SoiRadius;
                while (true)
                {
                    double next = t + step;
                    if (!(next > t && next <= to &&
                        relativeSpeedBound * (next - anchor) + allowance < clearance))
                        break;
                    t = next;
                }
            }
        }
        return double.PositiveInfinity;

        static double MaxSpeed(in OrbitalElements el) =>
            Math.Sqrt(el.GravitationalParameter * (2.0 / el.PeriapsisRadius - 1.0 / el.SemiMajorAxis));
    }

    // An open or very long orbit spends nearly all of its time further out than
    // the child ever goes. Scanning that emptiness never ended for a craft
    // leaving the root for good (the horizon is infinite) and took minutes just
    // short of escape, so only the passes through the child's reach are scanned.
    // Rounder orbits keep the one unbroken grid they have always had.
    private static IEnumerable<(double From, double To)> PassesWithinReach(
        CelestialBody child, OrbitalElements elements, double start, double end)
    {
        if (child.WindowInternal is not null || child.Orbit is not { IsHyperbolic: false } orbit)
        {
            // Nothing bounds where this child goes. It is an intruder in transit,
            // so an endless search is cut at a time by which it has left.
            yield return (start, double.IsFinite(end) ? end : start + OpenChildSearchSeconds);
            yield break;
        }
        double e = elements.Eccentricity, a = elements.SemiMajorAxis;
        double reach = (orbit.ApoapsisRadius + child.SoiRadius) * (1.0 + 1e-9);
        if (e <= .9 || elements.ApoapsisRadius <= reach)
        {
            yield return (start, end);
            yield break;
        }
        double c = (1.0 - reach / a) / e, n = elements.MeanMotion;   // cos E or cosh H at the reach
        double periapsis = elements.EpochSeconds - elements.MeanAnomalyAtEpoch / n;
        if (elements.IsHyperbolic)
        {
            if (c < 1.0)
                yield break;
            double anomaly = Math.Acosh(c), half = (e * Math.Sinh(anomaly) - anomaly) / n;
            if (periapsis + half >= start && periapsis - half <= end)
                yield return (Math.Max(start, periapsis - half), Math.Min(end, periapsis + half));
            yield break;
        }
        if (c >= 1.0)
            yield break;
        double angle = Math.Acos(Math.Max(c, -1.0)), span = (angle - e * Math.Sin(angle)) / n, period = elements.Period;
        for (double at = periapsis + Math.Ceiling((start - span - periapsis) / period) * period; at - span <= end; at += period)
            yield return (Math.Max(start, at - span), Math.Min(end, at + span));
    }

    private const double OpenChildSearchSeconds = 1e9;

    // Restrict the speed proof to well-conditioned rails conics over a finite
    // time. Live n-body states, near-parabolic orbits, huge phase arguments
    // and extreme numeric scales retain the original position evaluations.
    // An error in the mean anomaly grows by up to 1 / |1 - e| on its way into
    // the position, so the allowance does as well (PRECISION.md §82).
    private static bool CanBoundScan(CelestialBody child, in OrbitalElements elements,
        double start, double end, out double allowance)
    {
        allowance = 0;
        if (child.WindowInternal is not null || child.Orbit is not { } orbit ||
            Math.Abs(elements.Eccentricity - 1) < .01 || orbit.Eccentricity > .99 ||
            !double.IsFinite(start) || !double.IsFinite(end))
            return false;
        // An open orbit is furthest out at one end of the time looked at.
        double size = !elements.IsHyperbolic ? elements.SemiMajorAxis : Math.Max(
            OrbitalMechanics.ToStateVectors(elements, start).Position.Length,
            OrbitalMechanics.ToStateVectors(elements, end).Position.Length) - elements.SemiMajorAxis * elements.Eccentricity;
        double scale = size + orbit.SemiMajorAxis + child.SoiRadius;
        if (!double.IsFinite(scale) || scale < 1e-100 || scale > 1e100 ||
            !BoundedPhase(elements, start, end) || !BoundedPhase(orbit, start, end))
            return false;
        allowance = 1e-9 * scale * Math.Max(1, .1 / Math.Min(Math.Abs(1 - elements.Eccentricity), 1 - orbit.Eccentricity));
        return true;

        static bool BoundedPhase(in OrbitalElements el, double start, double end) =>
            Math.Abs(el.MeanAnomalyAtEpoch) <= 1e4 &&
            Math.Abs(el.MeanMotion * (start - el.EpochSeconds)) <= 1e4 &&
            Math.Abs(el.MeanMotion * (end - el.EpochSeconds)) <= 1e4;
    }

    // Reverse triangle inequality: separated radial shells cannot intersect
    // the child's SOI, regardless of phase or orientation. Only prune bounded
    // rails ellipses. Near a boundary, retain the original scan with a generous
    // rounding allowance scaled by a (not periapsis, which can be tiny).
    private static bool RadialRangesDisjoint(CelestialBody child, in OrbitalElements elements)
    {
        if (child.WindowInternal is not null || child.Orbit is not { } orbit ||
            elements.IsHyperbolic || orbit.IsHyperbolic)
            return false;
        double scale = elements.SemiMajorAxis + orbit.SemiMajorAxis + child.SoiRadius;
        // Extreme/overflowing inputs use the old path; no reject on NaN.
        if (!double.IsFinite(scale) || scale < 1e-100 || scale > 1e100)
            return false;
        double gap = Math.Max(orbit.PeriapsisRadius - elements.ApoapsisRadius,
            elements.PeriapsisRadius - orbit.ApoapsisRadius);
        return gap > child.SoiRadius + 1e-12 * scale;
    }

    /// <summary>Integer bisection to THE first tick where
    /// <paramref name="inside"/> is true, seeded by a coarse hit time.</summary>
    /// <summary>
    /// Ticks the seed-correction walk may advance before giving up. The
    /// analytic seed lands within a hair of the crossing, so a few ticks is
    /// generous — but the walk was UNBOUNDED, and a dip shallower than the
    /// sampling interval has no tick inside it at all: measured, a 100 nm dip
    /// below a threshold scanned 3.36 million ticks (1 s of wall clock) before
    /// a tick happened to land inside, 19 orbits later (review wf_a03022bb).
    /// Round 7 made that reachable on every body, not just those with air.
    /// </summary>
    private const long SeedCorrectionTickBudget = 4096;

    private static SimTime? BisectFirstTickInside(
        Func<double, bool> inside, double coarseHitSeconds, SimClock clock)
    {
        long hi = (long)Math.Ceiling(coarseHitSeconds / clock.FixedDeltaTime);
        long budget = SeedCorrectionTickBudget;
        while (!inside(clock.ToSeconds(new SimTime(hi))))
        {
            if (--budget < 0)
                return null;   // the dip is shorter than a tick: no tick is inside it
            hi++;                                     // coarse pass can land a hair early
        }
        long lo = hi - 1;
        while (lo > 0 && inside(clock.ToSeconds(new SimTime(lo))))
        {
            hi = lo;
            lo = Math.Max(0, lo - 256);               // walk back to bracket
        }
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (inside(clock.ToSeconds(new SimTime(mid))))
                hi = mid;
            else
                lo = mid;
        }
        return new SimTime(hi);
    }

    private static OrbitalState Compose(CelestialBody body, in OrbitalElements elements, double t)
    {
        OrbitalState bodyAbs = body.AbsoluteState(t);
        OrbitalState local = OrbitalMechanics.ToStateVectors(elements, t);
        return new OrbitalState(bodyAbs.Position + local.Position, bodyAbs.Velocity + local.Velocity);
    }
}
