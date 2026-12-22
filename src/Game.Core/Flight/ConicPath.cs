using System;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>An orbit as a curve: cheap positions by anomaly, and conversion between anomaly
/// and time. Drawing, picking and marker placement all use this one parametrization.</summary>
/// <remarks>Ellipse: centre + A·cos E + B·sin E. Hyperbola: centre + A·cosh H + B·sinh H.
/// Elliptic anomalies are unwrapped, so a later time always has a larger anomaly.</remarks>
public readonly record struct ConicPath
{
    public OrbitalElements Elements { get; }
    public Vec3d Center { get; }
    public Vec3d A { get; }
    public Vec3d B { get; }
    public bool IsOpen => Elements.IsHyperbolic;

    public ConicPath(in OrbitalElements elements)
    {
        Elements = elements; double a = elements.SemiMajorAxis, e = elements.Eccentricity;
        if (!elements.IsHyperbolic)
        {
            Vec3d along = OrbitalMechanics.PositionAtEccentricAnomaly(elements, 0).Normalized();
            Center = along * (-a * e); A = along * a; B = OrbitalMechanics.PositionAtEccentricAnomaly(elements, Math.PI / 2) - Center;
        }
        else
        {
            Vec3d along = OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, 0).Normalized();
            Center = along * (-a * e); A = along * a; B = (OrbitalMechanics.PositionAtHyperbolicAnomaly(elements, 1) - Center - A * Math.Cosh(1)) / Math.Sinh(1);
        }
    }

    /// <summary>Parent-relative position.</summary>
    public Vec3d At(double anomaly) => IsOpen ? Center + A * Math.Cosh(anomaly) + B * Math.Sinh(anomaly) : Center + A * Math.Cos(anomaly) + B * Math.Sin(anomaly);

    public double AnomalyAt(double timeSeconds)
    {
        double mean = Elements.MeanAnomalyAt(timeSeconds);
        return IsOpen ? KeplerSolver.SolveHyperbolicAnomaly(mean, Elements.Eccentricity)
            : KeplerSolver.SolveEccentricAnomaly(mean, Elements.Eccentricity) + (mean - Math.IEEERemainder(mean, 2 * Math.PI));
    }

    public double TimeAt(double anomaly)
    {
        double e = Elements.Eccentricity, mean = IsOpen ? e * Math.Sinh(anomaly) - anomaly : anomaly - e * Math.Sin(anomaly);
        return Elements.EpochSeconds + (mean - Elements.MeanAnomalyAtEpoch) / Elements.MeanMotion;
    }

    /// <summary>First time at or after <paramref name="notBefore"/> with this anomaly; null once an open orbit has passed it.</summary>
    public double? NextTimeAt(double anomaly, double notBefore)
    {
        double time = TimeAt(anomaly); if (IsOpen) return time >= notBefore ? time : null;
        return time + Math.Ceiling((notBefore - time) / Elements.Period) * Elements.Period;
    }

    /// <summary>Anomaly at which the orbit leaves the given radius outbound, or null if it never does.</summary>
    public double? AnomalyAtRadius(double radius)
    {
        double a = Elements.SemiMajorAxis, c = (1 - radius / a) / Elements.Eccentricity;
        return IsOpen ? c >= 1 ? Math.Acosh(c) : null : Elements.Eccentricity > 1e-9 && c is >= -1 and <= 1 ? Math.Acos(c) : null;
    }

    /// <summary>Anomalies where the orbit crosses a plane through the parent's centre: rising along
    /// <paramref name="planeNormal"/>, then falling. Null where there is no such crossing.</summary>
    public (double? Ascending, double? Descending) PlaneCrossings(in Vec3d planeNormal)
    {
        double c = Vec3d.Dot(Center, planeNormal), p = Vec3d.Dot(A, planeNormal), q = Vec3d.Dot(B, planeNormal); double? up = null, down = null;
        void Keep(double x, double slope) { if (slope > 0) up = x; else down = x; }
        if (!IsOpen)
        {
            double size = Math.Sqrt(p * p + q * q); if (size < 1e-9 * Elements.SemiMajorAxis || Math.Abs(c) > size) return (null, null);
            double middle = Math.Atan2(q, p), spread = Math.Acos(-c / size);
            foreach (double x in new[] { middle + spread, middle - spread }) Keep(OrbitalMechanics.Wrap2Pi(x), q * Math.Cos(x) - p * Math.Sin(x));
            return (up, down);
        }
        // c + p cosh H + q sinh H = 0 is quadratic in u = exp(H).
        double k = p + q, m = p - q, root = c * c - k * m; if (root < 0 || Math.Abs(k) + Math.Abs(m) < 1e-9 * Math.Abs(Elements.SemiMajorAxis)) return (null, null);
        foreach (double u in Math.Abs(k) < 1e-12 * Math.Abs(m) ? [-m / (2 * c)] : new[] { (-c + Math.Sqrt(root)) / k, (-c - Math.Sqrt(root)) / k })
            if (u > 0) { double x = Math.Log(u); Keep(x, p * Math.Sinh(x) + q * Math.Cosh(x)); }
        return (up, down);
    }
}
