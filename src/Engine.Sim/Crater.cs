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

    /// <summary>
    /// The same B4 bounds as <see cref="FirstViolation"/>, applied by CLAMPING
    /// instead of refusing — the mid-step crater path (Phase 13b Task 11,
    /// design record §9.6: a debris particle striking a body). Null when no
    /// legal crater exists at all, in which case the caller adds nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Post-ratification decision (Task 11), flagged for the record.</b>
    /// B4 ruled these bounds a "loud over-refusal": a surface rails cannot be
    /// forced down onto must not exist, so
    /// <see cref="BodyStateController.AddCrater"/> throws. That is exactly
    /// right for a game-side caller, which can hear the throw, fix its
    /// numbers and retry. It is exactly wrong mid-step: the "caller" is a
    /// rock, the throw would come out of an unrelated
    /// <see cref="SimulationModeController.Advance"/> call, and the only
    /// alternatives to clamping are dropping the crater silently (a
    /// planet-scale impact that leaves no mark) or aborting the step (one
    /// oversized impactor kills the session). Clamping keeps the ruled
    /// INVARIANT — no crater on the body ever violates B4, which is what the
    /// bounds exist to guarantee — while letting the impact still register.
    /// The clamped result is fed straight back through
    /// <see cref="FirstViolation"/> by the Task 11 tests, so "the clamp always
    /// produces something the validator accepts" is pinned, not asserted.
    /// </para>
    /// <para>
    /// <b>Strictness is preserved with <see cref="Math.BitDecrement"/></b>,
    /// not with a fudge fraction: every B4 bound is a STRICT inequality, and
    /// the largest double strictly below a limit is exactly what
    /// <c>BitDecrement</c> returns. A percentage-of-limit clamp would be an
    /// invented constant (Invariant 10) and would still need a proof that the
    /// product lands strictly below.
    /// </para>
    /// <para>
    /// The DIRECTION is never clamped — a non-unit or non-finite direction is
    /// not an oversized crater, it is a nonsensical one, and there is no
    /// defensible value to snap it to. Those return null.
    /// </para>
    /// </remarks>
    internal static Crater? ClampToBounds(
        in Crater c, double bodyRadius, double physicsAltitude, double terrainAmplitude)
    {
        double directionLengthSquared = c.BodyFixedDirection.LengthSquared;
        if (!double.IsFinite(directionLengthSquared) ||
            Math.Abs(directionLengthSquared - 1.0) > 1e-12)
            return null;
        if (!double.IsFinite(c.RadiusMeters) || c.RadiusMeters <= 0.0 ||
            !double.IsFinite(c.DepthMeters) || c.DepthMeters < 0.0 ||
            !double.IsFinite(c.RimHeightMeters) || c.RimHeightMeters < 0.0)
            return null;

        // radius < π·bodyRadius, depth < bodyRadius, rim + amplitude < physAlt.
        double radius = Math.Min(c.RadiusMeters, Math.BitDecrement(Math.PI * bodyRadius));
        double depth = Math.Min(c.DepthMeters, Math.BitDecrement(bodyRadius));
        double rim = Math.Min(
            c.RimHeightMeters, Math.BitDecrement(physicsAltitude - terrainAmplitude));
        // A body whose terrain already fills its physics altitude leaves no
        // room for ANY rim, not even zero — no legal crater exists there, so
        // the impact leaves no mark rather than an illegal one.
        if (rim < 0.0)
            return null;

        var clamped = new Crater(c.BodyFixedDirection, radius, depth, rim);
        // Verified against THE predicate rather than trusted: the rim ceiling
        // is a subtraction, and re-adding terrainAmplitude to it can round
        // back onto the bound when the two are wildly different magnitudes.
        // Asking FirstViolation is both exact and drift-proof — the clamp can
        // never disagree with the validator about what "legal" means.
        return FirstViolation(clamped, bodyRadius, physicsAltitude, terrainAmplitude) is null
            ? clamped
            : null;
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
