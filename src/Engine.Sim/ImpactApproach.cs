using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Works an impact backwards: where a body must be now to strike a chosen spot at a chosen angle.</summary>
public static class ImpactApproach
{
    /// <summary>State at <paramref name="startAltitude"/> of an airless ballistic path that ends at the datum
    /// above <paramref name="bodyFixedDirection"/>, allowing for the planet turning meanwhile.</summary>
    /// <param name="impactSpeed">Speed relative to the ground at impact, m/s.</param>
    /// <param name="entryAngle">Angle of the path below the horizon at impact, radians, below a right angle.</param>
    /// <param name="heading">Compass direction of travel at impact, radians: 0 north, a quarter turn east.</param>
    /// <returns>Parent-relative inertial state at <paramref name="timeSeconds"/>.</returns>
    /// <exception cref="InvalidOperationException">No such path climbs to the starting altitude.</exception>
    public static OrbitalState StateBefore(CelestialBody body, in Vec3d bodyFixedDirection, double impactSpeed, double entryAngle, double heading, double startAltitude, double timeSeconds)
    {
        ArgumentNullException.ThrowIfNull(body);
        double mu = body.GravitationalParameter, end = body.Radius + startAltitude;
        Vec3d axis = body.Rotation?.SpinAxis ?? Vec3d.UnitY;
        // Everything turns rigidly with the planet, so the flight time can be found for an impact now.
        var (flight, _) = Path(timeSeconds, bodyFixedDirection);
        return Path(timeSeconds + flight, bodyFixedDirection).Start;

        (double Flight, OrbitalState Start) Path(double impactTime, Vec3d site)
        {
            Vec3d up = (body.Rotation?.ToParentRelative(site, impactTime) ?? site).Normalized(), east = Vec3d.Cross(axis, up);
            east = east.LengthSquared > 1e-12 ? east.Normalized() : Vec3d.UnitX; Vec3d north = Vec3d.Cross(up, east), at = up * body.Radius;
            Vec3d travel = (north * Math.Cos(heading) + east * Math.Sin(heading)) * Math.Cos(entryAngle) - up * Math.Sin(entryAngle);
            Vec3d velocity = travel * impactSpeed + (body.Rotation?.SurfaceVelocityAt(at) ?? Vec3d.Zero);
            // The same path flown in reverse leaves the impact point upwards.
            var reversed = OrbitalMechanics.FromStateVectors(at, -velocity, mu, 0);
            if (reversed.ApoapsisRadius <= end) throw new InvalidOperationException($"event-effect-refused: at {impactSpeed} m/s the approach never reaches {startAltitude} m.");
            double turn = reversed.IsHyperbolic ? double.PositiveInfinity : (Math.PI - OrbitalMechanics.Wrap2Pi(reversed.MeanAnomalyAt(0))) / reversed.MeanMotion;
            double before = 0, after = Math.Min(60, turn);   // never past the far point: height only grows until then
            while (OrbitalMechanics.ToStateVectors(reversed, after).Position.Length < end && after < turn) { before = after; after = Math.Min(2 * after, turn); }
            for (int i = 0; i < 60; i++) { double mid = (before + after) / 2; if (OrbitalMechanics.ToStateVectors(reversed, mid).Position.Length < end) before = mid; else after = mid; }
            var start = OrbitalMechanics.ToStateVectors(reversed, after);
            return (after, new(start.Position, -start.Velocity));
        }
    }
}
