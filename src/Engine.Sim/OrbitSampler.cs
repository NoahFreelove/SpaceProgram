using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Generates parent-relative polyline points along an orbit for rendering
/// (Phase 3). Sampling is uniform in ECCENTRIC anomaly — the contract's
/// "adaptive point density near periapsis" in closed form: relative to the
/// naive uniform-TIME sampling it concentrates vertices ~(1/(1−e))× at
/// periapsis (15× at e = 0.95, where a time-uniform orbit line visibly
/// polygonalizes), and it keeps chord sagitta bounded everywhere on the
/// ellipse, so no heuristic subdivision is needed (analysis in
/// PRECISION.md §14). Note chords at the periapsis and apoapsis vertices are
/// EQUAL under uniform E — an ellipse curves identically at both vertices;
/// periapsis is special dynamically (the focus and the vessel speed live
/// there), not as a curve.
/// </summary>
/// <remarks>
/// Points are PARENT-RELATIVE (Invariant 3) and time-free: elements are
/// immutable on rails, so a sampled orbit is cached for the lifetime of the
/// elements and only the parent's absolute position moves per frame.
/// </remarks>
public static class OrbitSampler
{
    private const double TwoPi = 2.0 * Math.PI;

    /// <summary>
    /// Samples an orbit as parent-relative positions.
    /// Elliptic: a closed loop of <paramref name="pointCount"/> vertices
    /// uniform in E over [0, 2π), starting at periapsis — render with a
    /// closed polyline. Hyperbolic: an open arc of vertices uniform in H,
    /// symmetric about periapsis, clamped to radius
    /// <paramref name="maxRadius"/> (required finite for e &gt; 1).
    /// </summary>
    public static Vec3d[] SamplePositions(
        in OrbitalElements elements, int pointCount, double maxRadius = double.PositiveInfinity)
    {
        elements.Validate();
        if (pointCount < 8)
            throw new ArgumentOutOfRangeException(nameof(pointCount), pointCount, "Need >= 8 points.");

        var points = new Vec3d[pointCount];
        if (!elements.IsHyperbolic)
        {
            for (int i = 0; i < pointCount; i++)
                points[i] = OrbitalMechanics.PositionAtEccentricAnomaly(
                    elements, 2.0 * Math.PI * i / pointCount);
            return points;
        }

        if (!double.IsFinite(maxRadius) || maxRadius <= elements.PeriapsisRadius)
            throw new ArgumentOutOfRangeException(nameof(maxRadius), maxRadius,
                "Hyperbolic sampling needs a finite maxRadius beyond periapsis.");

        // r = a(1 − e·coshH) = maxRadius  ⇒  coshH = (1 − maxRadius/a)/e
        double coshMax = (1.0 - maxRadius / elements.SemiMajorAxis) / elements.Eccentricity;
        double hMax = Math.Acosh(Math.Max(1.0, coshMax));
        for (int i = 0; i < pointCount; i++)
        {
            double h = -hMax + 2.0 * hMax * i / (pointCount - 1);
            points[i] = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, h);
        }
        return points;
    }

    /// <summary>
    /// UAT-1 fix: at close zoom the cached loop's chord midpoint sits up to
    /// a·(ΔE)²/8 off the true conic (611.778 m measured at the e = 0.95
    /// acceptance periapsis, 1024 points) — visibly off the object riding
    /// the conic. This returns <paramref name="uniformLoop"/> (a closed
    /// elliptic loop from <see cref="SamplePositions"/>) with the vertices
    /// around <paramref name="focusEccentricAnomaly"/> replaced by a denser
    /// uniform-E arc that passes EXACTLY through the conic point at the
    /// focus anomaly and keeps chord sagitta at or below
    /// <paramref name="maxSagittaMeters"/> (step from the bound
    /// s ≤ a·h²/8 — PRECISION.md §21). The arc spans the loop segment
    /// containing the focus plus one full segment each side, so the splice
    /// junctions land on loop-vertex anomalies. Result is a closed loop;
    /// callers re-evaluate it per frame while zoomed close (the focus
    /// anomaly moves), and points stay parent-relative doubles
    /// (Invariants 2, 3).
    /// </summary>
    public static Vec3d[] SamplePositionsWithLocalArc(
        in OrbitalElements elements, ReadOnlySpan<Vec3d> uniformLoop,
        double focusEccentricAnomaly, double maxSagittaMeters)
    {
        elements.Validate();
        if (elements.IsHyperbolic)
            throw new ArgumentException(
                "Local-arc splicing is elliptic-only (UAT-1 scope).", nameof(elements));
        if (uniformLoop.Length < 8)
            throw new ArgumentOutOfRangeException(
                nameof(uniformLoop), uniformLoop.Length, "Need a loop of >= 8 points.");
        if (!(maxSagittaMeters > 0.0) || !double.IsFinite(maxSagittaMeters))
            throw new ArgumentOutOfRangeException(
                nameof(maxSagittaMeters), maxSagittaMeters, "Need a positive sagitta budget.");
        if (!double.IsFinite(focusEccentricAnomaly))
            throw new ArgumentOutOfRangeException(nameof(focusEccentricAnomaly));
        // Reject a loop this method's index math does not describe:
        // SamplePositions loops start at periapsis, uniform in E. Radius
        // catches wrong elements; radius alone false-accepts a ROLLED
        // near-circular loop (roll changes radii by only ~e·a·ΔE²), so
        // vertex 0 must also point along the periapsis direction to within
        // a quarter of the loop's own anomaly step.
        int n = uniformLoop.Length;
        double segment = TwoPi / n;
        Vec3d periapsis = OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0.0);
        if (Math.Abs(uniformLoop[0].Length - elements.PeriapsisRadius) >
                1e-6 * elements.PeriapsisRadius ||
            Vec3d.Dot(uniformLoop[0].Normalized(), periapsis.Normalized()) <
                Math.Cos(0.25 * segment))
            throw new ArgumentException(
                "Loop must come from SamplePositions (periapsis-first, uniform E).",
                nameof(uniformLoop));
        double focus = focusEccentricAnomaly % TwoPi;
        if (focus < 0.0)
            focus += TwoPi;
        if (focus >= TwoPi)
            focus = 0.0;
        int j = Math.Min((int)(focus / segment), n - 1);

        // Arc anomaly range: the focus segment plus one full segment each
        // side. Anomalies may leave [0, 2π) — trig wraps them.
        double start = (j - 1) * segment;
        double end = (j + 2) * segment;

        // Uniform-E step from the sagitta bound, never coarser than the loop
        // itself. The per-half vertex count cap is an allocation backstop —
        // it binds only when the quarter-pixel budget implies a camera
        // closer than ~1 km to the line of an AU-scale orbit; the focus
        // vertex stays exact there, so the on-screen line still passes
        // through the object (the capped-step sagitta sits mid-chord,
        // ~half a megameter of arc away — off-screen at such zooms).
        double step = Math.Min(
            Math.Sqrt(8.0 * maxSagittaMeters / elements.SemiMajorAxis), segment);
        int left = SegmentsFor(focus - start, step);
        int right = SegmentsFor(end - focus, step);

        var points = new Vec3d[left + right + 1 + n - 4];
        int w = 0;
        for (int i = 0; i < left; i++)
            points[w++] = OrbitalMechanics.PositionAtEccentricAnomaly(
                elements, start + (focus - start) * i / left);
        points[w++] = OrbitalMechanics.PositionAtEccentricAnomaly(elements, focus);
        for (int i = 1; i <= right; i++)
            points[w++] = OrbitalMechanics.PositionAtEccentricAnomaly(
                elements, i == right ? end : focus + (end - focus) * i / right);
        // The rest of the loop, in order, skipping the four replaced
        // vertices j−1 … j+2 (the arc endpoints re-evaluate the outer two).
        for (int m = 0; m < n - 4; m++)
            points[w++] = uniformLoop[(j + 3 + m) % n];
        return points;

        static int SegmentsFor(double span, double step) =>
            (int)Math.Clamp(Math.Ceiling(span / step), 1.0, 16384.0);
    }

    /// <summary>
    /// Hyperbolic counterpart of the elliptic splice (Phase 6, completing
    /// the UAT-1 fix class): returns <paramref name="uniformArc"/> (an OPEN
    /// strip from <see cref="SamplePositions"/> with the same
    /// <paramref name="maxRadius"/>) with the vertices around
    /// <paramref name="focusHyperbolicAnomaly"/> replaced by a denser
    /// uniform-H arc passing exactly through the focus anomaly. The local
    /// step comes from the sagitta bound s ≤ M·h²/8 with
    /// M = |P″(H)| evaluated at the span's outermost |H| (the hyperbola's
    /// curvature grows outward, unlike the ellipse's bounded a). A focus
    /// outside the strip's anomaly range returns the input unchanged —
    /// the vessel is beyond the drawn line's clip radius. No wraparound:
    /// the splice clamps at the strip ends. Render with closeLoop=false,
    /// exactly like the input.
    /// </summary>
    public static Vec3d[] SamplePositionsWithLocalArc(
        in OrbitalElements elements, ReadOnlySpan<Vec3d> uniformArc,
        double focusHyperbolicAnomaly, double maxSagittaMeters, double maxRadius)
    {
        elements.Validate();
        if (!elements.IsHyperbolic)
            throw new ArgumentException(
                "This overload splices HYPERBOLIC open arcs; use the loop overload for e < 1.",
                nameof(elements));
        if (uniformArc.Length < 8)
            throw new ArgumentOutOfRangeException(
                nameof(uniformArc), uniformArc.Length, "Need an arc of >= 8 points.");
        if (!(maxSagittaMeters > 0.0) || !double.IsFinite(maxSagittaMeters))
            throw new ArgumentOutOfRangeException(
                nameof(maxSagittaMeters), maxSagittaMeters, "Need a positive sagitta budget.");
        if (!double.IsFinite(focusHyperbolicAnomaly))
            throw new ArgumentOutOfRangeException(nameof(focusHyperbolicAnomaly));
        if (!double.IsFinite(maxRadius) || maxRadius <= elements.PeriapsisRadius)
            throw new ArgumentOutOfRangeException(nameof(maxRadius), maxRadius,
                "Hyperbolic splicing needs the arc's finite maxRadius beyond periapsis.");
        // Reject an arc this method's index math does not describe:
        // SamplePositions strips are symmetric with periapsis-distance ends.
        if (Math.Abs(uniformArc[0].Length - maxRadius) > 1e-6 * maxRadius ||
            Math.Abs(uniformArc[^1].Length - maxRadius) > 1e-6 * maxRadius)
            throw new ArgumentException(
                "Arc must come from SamplePositions with the same maxRadius.",
                nameof(uniformArc));

        int n = uniformArc.Length;
        double coshMax = (1.0 - maxRadius / elements.SemiMajorAxis) / elements.Eccentricity;
        double hMax = Math.Acosh(Math.Max(1.0, coshMax));
        double segment = 2.0 * hMax / (n - 1);
        double focus = focusHyperbolicAnomaly;
        if (focus <= -hMax || focus >= hMax)
            return uniformArc.ToArray();   // beyond the drawn strip

        // Segment containing the focus, ±1 segment margin, clamped to the
        // strip: junction vertices land on existing sample anomalies.
        int j = Math.Min((int)((focus + hMax) / segment), n - 2);
        int startIndex = Math.Max(0, j - 1);
        int endIndex = Math.Min(n - 1, j + 2);
        double start = -hMax + startIndex * segment;
        double end = -hMax + endIndex * segment;

        // Local curvature bound: |P''(H)|² = a²cosh²H + a²(e²−1)sinh²H,
        // maximized at the span's outermost |H|.
        double hOuter = Math.Max(Math.Abs(start), Math.Abs(end));
        double a = Math.Abs(elements.SemiMajorAxis);
        double e = elements.Eccentricity;
        double cosh = Math.Cosh(hOuter);
        double sinh = Math.Sinh(hOuter);
        double curvatureBound = a * Math.Sqrt(cosh * cosh + (e * e - 1.0) * sinh * sinh);
        double step = Math.Min(
            Math.Sqrt(8.0 * maxSagittaMeters / curvatureBound), segment);
        int left = (int)Math.Clamp(Math.Ceiling((focus - start) / step), 1.0, 16384.0);
        int right = (int)Math.Clamp(Math.Ceiling((end - focus) / step), 1.0, 16384.0);

        var points = new Vec3d[startIndex + (left + right + 1) + (n - 1 - endIndex)];
        int w = 0;
        for (int i = 0; i < startIndex; i++)
            points[w++] = uniformArc[i];
        for (int i = 0; i < left; i++)
            points[w++] = OrbitalMechanics.PositionAtHyperbolicAnomaly(
                elements, start + (focus - start) * i / left);
        points[w++] = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, focus);
        for (int i = 1; i <= right; i++)
            points[w++] = OrbitalMechanics.PositionAtHyperbolicAnomaly(
                elements, i == right ? end : focus + (end - focus) * i / right);
        for (int i = endIndex + 1; i < n; i++)
            points[w++] = uniformArc[i];
        return points;
    }
}
