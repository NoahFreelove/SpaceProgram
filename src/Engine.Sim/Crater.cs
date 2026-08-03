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

/// <summary>
/// The single refusal predicate for one crater against the body it would be
/// added to (13b hygiene, addendum B4/B6): both
/// <see cref="BodyStateController.AddCrater"/> and <see cref="SaveGame"/>'s
/// load-time re-validation call this — the two used to duplicate all five
/// original checks verbatim (a ledgered dedup debt), which is what let the
/// two-check-vs-five-check drift the addendum's B4 note warns about. Checks
/// run in a FIXED order and the first violation wins, so a multi-fault
/// crater always reports the same one at both call sites.
/// </summary>
/// <remarks>
/// Deliberately body-name- and index-agnostic: it takes no body name and no
/// crater index, because <see cref="BodyStateController.AddCrater"/> and
/// <see cref="SaveGame"/>'s load path name the offending crater completely
/// differently (a bare body name vs. <c>body 'X' crater[i]</c>) — each
/// caller wraps the returned description in its own site's identity rather
/// than this shared helper guessing at a one-size-fits-all shape.
/// </remarks>
internal static class CraterValidation
{
    /// <summary>
    /// Null when <paramref name="c"/> is legal against a body of
    /// <paramref name="bodyRadius"/>, <paramref name="physicsAltitude"/>, and
    /// <paramref name="terrainAmplitude"/>; otherwise a description of the
    /// first violated rule, meant to be embedded in a caller-specific
    /// message (see the type doc).
    /// </summary>
    /// <remarks>
    /// The first five checks are original (unchanged logic, extracted
    /// verbatim from <see cref="BodyStateController.AddCrater"/>). The last
    /// two are addendum B4's ratified bounds (2026-08-03), added at the end
    /// so no existing crater's refusal reason changes:
    /// <c>DepthMeters &lt; bodyRadius</c> (a crater cannot out-dig the body
    /// it is carved into) and
    /// <c>RimHeightMeters + terrainAmplitude &lt; physicsAltitude</c> (a rim
    /// reaching into the physics-forcing band would leave rails unable to
    /// represent touchdown there — B4's "loud over-refusal": a surface rails
    /// cannot be forced down onto must not exist).
    /// </remarks>
    /// <param name="c">The candidate crater.</param>
    /// <param name="bodyRadius">The body's <see cref="CelestialBody.Radius"/>.</param>
    /// <param name="physicsAltitude">The body's <see cref="CelestialBody.PhysicsAltitude"/>.</param>
    /// <param name="terrainAmplitude">The body's
    /// <see cref="TerrainModel.AmplitudeMeters"/>, or 0.0 for a body with no
    /// terrain — callers pass <c>body.Terrain?.AmplitudeMeters ?? 0.0</c>.</param>
    internal static string? FirstViolation(
        in Crater c, double bodyRadius, double physicsAltitude, double terrainAmplitude)
    {
        double directionLengthSquared = c.BodyFixedDirection.LengthSquared;
        // !IsFinite must lead: Math.Abs(NaN - 1.0) is NaN, and NaN > 1e-12 is
        // false, so a bare band check fails OPEN on a NaN component (the
        // original AddCrater review finding this preserves verbatim).
        if (!double.IsFinite(directionLengthSquared) || Math.Abs(directionLengthSquared - 1.0) > 1e-12)
            return $"direction has ‖d‖² = {directionLengthSquared:R}, not unit " +
                "length (band |‖d‖²−1| ≤ 1e-12)";
        if (!double.IsFinite(c.RadiusMeters) || c.RadiusMeters <= 0.0)
            return $"radius {c.RadiusMeters} m must be finite and > 0";
        double maxRadius = Math.PI * bodyRadius;
        if (c.RadiusMeters >= maxRadius)
            return $"radius {c.RadiusMeters} m reaches or exceeds the body's hemisphere arc " +
                $"(π·radius = {maxRadius:R} m)";
        if (!double.IsFinite(c.DepthMeters) || c.DepthMeters < 0.0)
            return $"depth {c.DepthMeters} m must be finite and >= 0";
        if (!double.IsFinite(c.RimHeightMeters) || c.RimHeightMeters < 0.0)
            return $"rim height {c.RimHeightMeters} m must be finite and >= 0";

        // ---- B4: the two new bounds, ratified 2026-08-03 ------------------
        if (!(c.DepthMeters < bodyRadius))
            return $"depth {c.DepthMeters} m must stay below the body's radius " +
                $"({bodyRadius:R} m) — a crater cannot out-dig the body it is carved into";
        double combinedRelief = c.RimHeightMeters + terrainAmplitude;
        if (!(combinedRelief < physicsAltitude))
            return $"rim height {c.RimHeightMeters} m plus terrain amplitude " +
                $"{terrainAmplitude:R} m ({combinedRelief:R} m combined) must stay below the " +
                $"body's physics altitude ({physicsAltitude:R} m) — a rim reaching the " +
                "physics-forcing band would leave rails unable to represent touchdown there";
        return null;
    }
}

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
