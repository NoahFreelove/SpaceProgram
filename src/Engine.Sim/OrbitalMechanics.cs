using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>
/// Elements ↔ state-vector conversions, both regimes, both directions
/// (Phase 2). All positions/velocities are PARENT-RELATIVE (Invariant 3) in
/// the world frame (Y-up); the classical orbital formulas run in the
/// conventional Z-up frame and are mapped at the boundary
/// (PRECISION.md §11): orbital (x, y, z) → world (x, z, −y).
/// </summary>
public static class OrbitalMechanics
{
    private const double TwoPi = 2.0 * Math.PI;

    // A short-lived, immutable evaluator for repeated position-only queries
    // over one conic. Preserve ToStateVectors' expression order exactly; only
    // validation, the fixed basis, mean motion and shape factor are hoisted.
    internal readonly struct PositionEvaluator
    {
        private readonly OrbitalElements _elements;
        private readonly Vec3d _p, _q;
        private readonly double _meanMotion, _shape;

        internal PositionEvaluator(in OrbitalElements elements)
        {
            elements.Validate();
            _elements = elements;
            (_p, _q) = PerifocalBasis(elements);
            _meanMotion = elements.MeanMotion;
            double e = elements.Eccentricity;
            _shape = Math.Sqrt(elements.IsHyperbolic ? e * e - 1.0 : 1.0 - e * e);
        }

        internal Vec3d At(double timeSeconds)
        {
            double a = _elements.SemiMajorAxis, e = _elements.Eccentricity;
            double mean = _elements.MeanAnomalyAtEpoch + _meanMotion * (timeSeconds - _elements.EpochSeconds);
            double x, y;
            if (!_elements.IsHyperbolic)
            {
                double anomaly = KeplerSolver.SolveEccentricAnomaly(mean, e);
                x = a * (Math.Cos(anomaly) - e);
                y = a * _shape * Math.Sin(anomaly);
            }
            else
            {
                double anomaly = KeplerSolver.SolveHyperbolicAnomaly(mean, e);
                x = a * (Math.Cosh(anomaly) - e);
                y = -a * _shape * Math.Sinh(anomaly);
            }
            return OrbitalToWorld(x * _p.X + y * _q.X, x * _p.Y + y * _q.Y, x * _p.Z + y * _q.Z);
        }
    }

    /// <summary>|e| below which the orbit is treated as circular and ω is
    /// pinned to 0 by convention (PRECISION.md §11).</summary>
    public const double CircularThreshold = 1e-12;

    /// <summary>|sin i| scale below which the orbit is treated as equatorial
    /// and Ω is pinned to 0 by convention (PRECISION.md §11).</summary>
    public const double EquatorialThreshold = 1e-12;

    /// <summary>
    /// Evaluates parent-relative position and velocity at absolute time
    /// <paramref name="timeSeconds"/>. Pure function of (elements, t): this
    /// IS rails propagation, so it cannot drift and is valid at any warp.
    /// </summary>
    public static OrbitalState ToStateVectors(in OrbitalElements elements, double timeSeconds)
    {
        elements.Validate();
        double a = elements.SemiMajorAxis;
        double e = elements.Eccentricity;
        double mu = elements.GravitationalParameter;
        double meanAnomaly = elements.MeanAnomalyAt(timeSeconds);

        // Perifocal coordinates: x toward periapsis, y along motion at periapsis.
        double xPeri, yPeri, vxPeri, vyPeri;
        if (!elements.IsHyperbolic)
        {
            double ecc = KeplerSolver.SolveEccentricAnomaly(meanAnomaly, e);
            double cosE = Math.Cos(ecc);
            double sinE = Math.Sin(ecc);
            double r = a * (1.0 - e * cosE);
            double k = Math.Sqrt(mu * a) / r;
            double rootOneMinusESq = Math.Sqrt(1.0 - e * e);
            xPeri = a * (cosE - e);
            yPeri = a * rootOneMinusESq * sinE;
            vxPeri = -k * sinE;
            vyPeri = k * rootOneMinusESq * cosE;
        }
        else
        {
            double hyp = KeplerSolver.SolveHyperbolicAnomaly(meanAnomaly, e);
            double coshH = Math.Cosh(hyp);
            double sinhH = Math.Sinh(hyp);
            double r = a * (1.0 - e * coshH);              // a < 0 ⇒ r > 0
            double k = Math.Sqrt(-mu * a) / r;
            double rootESqMinusOne = Math.Sqrt(e * e - 1.0);
            xPeri = a * (coshH - e);
            yPeri = -a * rootESqMinusOne * sinhH;
            vxPeri = -k * sinhH;
            vyPeri = k * rootESqMinusOne * coshH;
        }

        (Vec3d p, Vec3d q) = PerifocalBasis(elements);
        return new OrbitalState(
            OrbitalToWorld(xPeri * p.X + yPeri * q.X, xPeri * p.Y + yPeri * q.Y, xPeri * p.Z + yPeri * q.Z),
            OrbitalToWorld(vxPeri * p.X + vyPeri * q.X, vxPeri * p.Y + vyPeri * q.Y, vxPeri * p.Z + vyPeri * q.Z));
    }

    /// <summary>
    /// Parent-relative position at a given eccentric anomaly (elliptic
    /// regime). Geometry only — no time involved; this is what orbit-line
    /// sampling evaluates (Phase 3).
    /// </summary>
    public static Vec3d PositionAtEccentricAnomaly(in OrbitalElements elements, double eccentricAnomaly)
    {
        elements.Validate();
        if (elements.IsHyperbolic)
            throw new ArgumentException("Use PositionAtHyperbolicAnomaly for e > 1.", nameof(elements));
        double a = elements.SemiMajorAxis;
        double e = elements.Eccentricity;
        double xPeri = a * (Math.Cos(eccentricAnomaly) - e);
        double yPeri = a * Math.Sqrt(1.0 - e * e) * Math.Sin(eccentricAnomaly);
        (Vec3d p, Vec3d q) = PerifocalBasis(elements);
        return OrbitalToWorld(
            xPeri * p.X + yPeri * q.X, xPeri * p.Y + yPeri * q.Y, xPeri * p.Z + yPeri * q.Z);
    }

    /// <summary>
    /// Parent-relative position at a given hyperbolic anomaly (e &gt; 1).
    /// Geometry only, for orbit-line sampling (Phase 3).
    /// </summary>
    public static Vec3d PositionAtHyperbolicAnomaly(in OrbitalElements elements, double hyperbolicAnomaly)
    {
        elements.Validate();
        if (!elements.IsHyperbolic)
            throw new ArgumentException("Use PositionAtEccentricAnomaly for e < 1.", nameof(elements));
        double a = elements.SemiMajorAxis;
        double e = elements.Eccentricity;
        double xPeri = a * (Math.Cosh(hyperbolicAnomaly) - e);
        double yPeri = -a * Math.Sqrt(e * e - 1.0) * Math.Sinh(hyperbolicAnomaly);
        (Vec3d p, Vec3d q) = PerifocalBasis(elements);
        return OrbitalToWorld(
            xPeri * p.X + yPeri * q.X, xPeri * p.Y + yPeri * q.Y, xPeri * p.Z + yPeri * q.Z);
    }

    /// <summary>Unit vectors P̂ (toward periapsis) and Q̂ (90° ahead in the
    /// direction of motion), in the orbital Z-up frame — the standard 3-1-3
    /// rotation, spelled out.</summary>
    private static (Vec3d P, Vec3d Q) PerifocalBasis(in OrbitalElements elements)
    {
        double cosRaan = Math.Cos(elements.LongitudeOfAscendingNode);
        double sinRaan = Math.Sin(elements.LongitudeOfAscendingNode);
        double cosInc = Math.Cos(elements.Inclination);
        double sinInc = Math.Sin(elements.Inclination);
        double cosArg = Math.Cos(elements.ArgumentOfPeriapsis);
        double sinArg = Math.Sin(elements.ArgumentOfPeriapsis);

        var p = new Vec3d(
            cosRaan * cosArg - sinRaan * sinArg * cosInc,
            sinRaan * cosArg + cosRaan * sinArg * cosInc,
            sinArg * sinInc);
        var q = new Vec3d(
            -cosRaan * sinArg - sinRaan * cosArg * cosInc,
            -sinRaan * sinArg + cosRaan * cosArg * cosInc,
            cosArg * sinInc);
        return (p, q);
    }

    /// <summary>
    /// Recovers elements from a parent-relative state at absolute time
    /// <paramref name="timeSeconds"/> (which becomes the epoch, with M₀ the
    /// mean anomaly there). Degenerate-geometry conventions (circular →
    /// ω = 0, equatorial → Ω = 0) and the unsupported parabolic band are
    /// documented in PRECISION.md §11. Radial (h = 0) trajectories throw.
    /// </summary>
    public static OrbitalElements FromStateVectors(
        in Vec3d position, in Vec3d velocity, double gravitationalParameter, double timeSeconds)
    {
        if (gravitationalParameter <= 0.0 || !double.IsFinite(gravitationalParameter))
            throw new ArgumentOutOfRangeException(nameof(gravitationalParameter));

        double mu = gravitationalParameter;
        Vec3d r = WorldToOrbital(position);
        Vec3d v = WorldToOrbital(velocity);
        double rMag = r.Length;
        if (rMag <= 0.0)
            throw new ArgumentException("Position at the parent's center.", nameof(position));

        Vec3d h = Vec3d.Cross(r, v);
        double hMag = h.Length;
        if (hMag <= 0.0)
            throw new ArgumentException("Radial trajectory (h = 0) has no orbital plane.", nameof(velocity));

        Vec3d eVec = Vec3d.Cross(v, h) / mu - r / rMag;
        double e = eVec.Length;
        double energy = v.LengthSquared / 2.0 - mu / rMag;
        if (Math.Abs(e - 1.0) < 1e-9)
            throw new InvalidOperationException(
                $"State is in the unsupported parabolic band (e = {e}, PRECISION.md §11).");
        double a = -mu / (2.0 * energy);

        double inclination = Math.Acos(Math.Clamp(h.Z / hMag, -1.0, 1.0));
        var node = new Vec3d(-h.Y, h.X, 0.0);              // ẑ × h
        double nodeMag = node.Length;
        bool equatorial = nodeMag <= EquatorialThreshold * hMag;
        bool circular = e <= CircularThreshold;

        double raan;
        Vec3d nodeDir;
        if (equatorial)
        {
            raan = 0.0;                                     // convention: node = +x̂
            nodeDir = new Vec3d(1.0, 0.0, 0.0);
        }
        else
        {
            raan = Wrap2Pi(Math.Atan2(node.Y, node.X));
            nodeDir = node / nodeMag;
        }

        double argPe;
        double trueAnomaly;
        if (circular)
        {
            argPe = 0.0;                                    // convention: ν measured from the node
            double cosNu = Math.Clamp(Vec3d.Dot(nodeDir, r) / rMag, -1.0, 1.0);
            trueAnomaly = Math.Acos(cosNu);
            // ν advances ALONG THE MOTION: past the half-orbit the acos
            // branch must flip. Inclined: below the plane ⇒ past the
            // descending node. Equatorial: CCW for prograde (h.Z > 0), CW
            // for retrograde — the prograde-only r.Y < 0 flip mirrored
            // retrograde orbits (review wf_b247eb41-ec7).
            bool pastHalfOrbit = equatorial
                ? (h.Z >= 0.0 ? r.Y < 0.0 : r.Y > 0.0)
                : r.Z < 0.0;
            if (pastHalfOrbit)
                trueAnomaly = TwoPi - trueAnomaly;
        }
        else
        {
            Vec3d eDir = eVec / e;
            if (equatorial)
            {
                // Periapsis longitude measured along the motion: CCW when
                // prograde, CW when retrograde (same review finding).
                argPe = Wrap2Pi(h.Z >= 0.0
                    ? Math.Atan2(eVec.Y, eVec.X)
                    : Math.Atan2(-eVec.Y, eVec.X));
            }
            else
            {
                argPe = Math.Acos(Math.Clamp(Vec3d.Dot(nodeDir, eDir), -1.0, 1.0));
                if (eVec.Z < 0.0)
                    argPe = TwoPi - argPe;
            }
            trueAnomaly = Math.Acos(Math.Clamp(Vec3d.Dot(eDir, r) / rMag, -1.0, 1.0));
            if (Vec3d.Dot(r, v) < 0.0)
                trueAnomaly = TwoPi - trueAnomaly;
        }

        double meanAnomaly;
        if (e < 1.0)
        {
            double half = trueAnomaly / 2.0;
            double ecc = 2.0 * Math.Atan2(
                Math.Sqrt(1.0 - e) * Math.Sin(half),
                Math.Sqrt(1.0 + e) * Math.Cos(half));
            meanAnomaly = ecc - e * Math.Sin(ecc);
        }
        else
        {
            // Hyperbolic ν lives inside the asymptote cone; fold to (−π, π].
            double nu = trueAnomaly > Math.PI ? trueAnomaly - TwoPi : trueAnomaly;
            double hyp = 2.0 * Math.Atanh(
                Math.Sqrt((e - 1.0) / (e + 1.0)) * Math.Tan(nu / 2.0));
            meanAnomaly = e * Math.Sinh(hyp) - hyp;
        }

        var elements = new OrbitalElements(
            a, e, inclination, raan, argPe, meanAnomaly, timeSeconds, mu);
        elements.Validate();
        return elements;
    }

    /// <summary>Wraps an angle to [0, 2π).</summary>
    public static double Wrap2Pi(double angleRadians)
    {
        double wrapped = Math.IEEERemainder(angleRadians, TwoPi);
        return wrapped < 0.0 ? wrapped + TwoPi : wrapped;
    }

    private static Vec3d OrbitalToWorld(double x, double y, double z) => new(x, z, -y);

    private static Vec3d WorldToOrbital(in Vec3d w) => new(w.X, -w.Z, w.Y);
}
