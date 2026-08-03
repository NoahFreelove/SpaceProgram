using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>An analytic crater term composed onto a body's height function
/// (spec §6, addendum A3–A5). Deterministic and pure; the drawn ground and
/// the physics ground read the same composition by construction.</summary>
/// <param name="BodyFixedDirection">Unit vector, center of the crater.</param>
/// <param name="RadiusMeters">Rim-to-rim / 2, measured along the surface
/// (arc distance).</param>
/// <param name="DepthMeters">Floor depth below the undisturbed datum,
/// meters.</param>
/// <param name="RimHeightMeters">Raised rim height above the datum,
/// meters.</param>
public readonly record struct Crater(
    Vec3d BodyFixedDirection, double RadiusMeters,
    double DepthMeters, double RimHeightMeters);

/// <summary>Addendum A3: piecewise-smoothstep radial profile, C1 everywhere,
/// exactly zero at and beyond RadiusMeters. PRECISION §43.</summary>
public static class CraterProfile
{
    /// <summary>Normalized radial fraction at which the profile crosses
    /// from the bowl (rising toward the rim) to the outer rim-to-datum
    /// slope. Bakes in the crest's location, not just its height.</summary>
    public const double RimCrestFraction = 0.6;

    /// <summary>Height contribution of this crater at the given body-fixed
    /// direction, meters, relative to the undisturbed datum. Zero outside
    /// the crater's radius; the caller sums this over every crater on the
    /// body (composition is additive and order-independent outside
    /// overlap).</summary>
    public static double Evaluate(in Crater crater, in Vec3d bodyFixedDirection,
                                  double bodyRadiusMeters)
    {
        // θ via Atan2(|u×v|, u·v): numerically stable at small angles (A3).
        double theta = Math.Atan2(
            Vec3d.Cross(crater.BodyFixedDirection, bodyFixedDirection).Length,
            Vec3d.Dot(crater.BodyFixedDirection, bodyFixedDirection));
        double x = theta * bodyRadiusMeters / crater.RadiusMeters;
        if (x >= 1.0) return 0.0;
        const double c = RimCrestFraction;
        if (x < c)
        {
            double t = x / c;
            double s = t * t * (3.0 - 2.0 * t);
            return -crater.DepthMeters + (crater.DepthMeters + crater.RimHeightMeters) * s;
        }
        else
        {
            double t = (x - c) / (1.0 - c);
            double s = t * t * (3.0 - 2.0 * t);
            return crater.RimHeightMeters * (1.0 - s);
        }
    }
}
