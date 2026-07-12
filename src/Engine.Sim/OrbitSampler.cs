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
}
