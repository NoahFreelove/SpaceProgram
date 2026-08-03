using System;
using Engine.Core;

namespace Engine.Sim;

/// <summary>Gravity-regime impact scaling (addendum A11): R = K·(E/g)^(1/4).
/// Order-of-magnitude physics tuned for legibility, not research fidelity —
/// constants + provenance in PRECISION §43. Game decides whether to call it.</summary>
public static class CraterScaling
{
    // K = 1.0e-1, ruled 2026-08-03: A11 requires the spec §14 reference
    // impactor (m=2.5e15 kg, v=18000 m/s, g=9.81) to land in the
    // "tens-of-km class" -- K=1.0e-2 (the task-4 plan's literal) gave
    // R=4507.6 m instead and was an authoring error against the ratified
    // addendum text. K=1.0e-1 gives R=45076.1 m, satisfying A11.
    public const double RadiusCoefficient = 1.0e-1;   // K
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
