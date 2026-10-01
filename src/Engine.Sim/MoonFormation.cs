using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>The analytic outcome of a disk's angular momentum budget.</summary>
public enum DiskOutcome { Ring, Moon, Escape }

/// <summary>A calculation only; callers commit any body/debris changes.</summary>
public readonly record struct DiskResolution(
    DiskOutcome Outcome, double CircularRadiusMeters, double RocheRadiusMeters);

/// <summary>Analytic circularization and fluid Roche-limit calculation.</summary>
public static class MoonFormation
{
    /// <summary>Computes a=(|L|/m)^2/mu and the fluid Roche radius from
    /// positive finite SI inputs. Equality at Roche remains a ring;
    /// equality at SOI is escape. Does not mutate the parent or a disk.</summary>
    public static DiskResolution Resolve(
        CelestialBody parent, double diskMassKg, Vec3d angularMomentum,
        double debrisDensityKgPerCubicMeter)
    {
        ArgumentNullException.ThrowIfNull(parent);
        Positive(diskMassKg, nameof(diskMassKg));
        Positive(debrisDensityKgPerCubicMeter, nameof(debrisDensityKgPerCubicMeter));
        double momentum = angularMomentum.Length;
        Positive(momentum, nameof(angularMomentum));
        double specificMomentum = momentum / diskMassKg;
        double radius = specificMomentum * (specificMomentum / parent.GravitationalParameter);
        double parentDensity = parent.GravitationalParameter /
            DisruptionPlanner.GravitationalConstant /
            ((4.0 / 3.0) * Math.PI * parent.Radius * parent.Radius * parent.Radius);
        double roche = 2.44 * parent.Radius * Math.Cbrt(parentDensity / debrisDensityKgPerCubicMeter);
        Positive(radius, nameof(angularMomentum));
        Positive(roche, nameof(debrisDensityKgPerCubicMeter));
        DiskOutcome outcome = radius >= parent.SoiRadius ? DiskOutcome.Escape
            : radius <= roche ? DiskOutcome.Ring : DiskOutcome.Moon;
        return new DiskResolution(outcome, radius, roche);
    }

    private static void Positive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentOutOfRangeException(name, "A positive finite SI value is required.");
    }
}
