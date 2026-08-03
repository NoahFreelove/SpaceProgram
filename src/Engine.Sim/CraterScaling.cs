using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Gravity-regime impact scaling (addendum A11): R = K·(E/g)^(1/4).
/// Order-of-magnitude physics tuned for legibility, not research fidelity —
/// constants + provenance in PRECISION §43. Game decides whether to call it.</summary>
public static class CraterScaling
{
    public const double RadiusCoefficient = 1.0e-2;   // K
    public const double DepthToRadiusRatio = 0.2;     // depth = R/5
    public const double RimToDepthRatio = 0.25;       // rim = depth/4

    public static Crater FromImpact(in Vec3d bodyFixedDirection,
        double impactorMassKg, double impactSpeed, double surfaceGravity)
    {
        double energy = 0.5 * impactorMassKg * impactSpeed * impactSpeed;
        double radius = RadiusCoefficient * Math.Pow(energy / surfaceGravity, 0.25);
        double depth = radius * DepthToRadiusRatio;
        return new Crater(bodyFixedDirection, radius, depth, depth * RimToDepthRatio);
    }
}
