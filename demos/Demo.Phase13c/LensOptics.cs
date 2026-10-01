using System;
using Engine.Core;

namespace Demo.Phase13c;

internal static class LensOptics
{
    // Apparent angular disks: continuous circle-overlap area, including an
    // exposed outer annulus. Presentation approximation, not illumination physics.
    internal static double VisibleDiskFraction(Vec3d source, double radius, Vec3d blocker, double blockerRadius)
    {
        double distance = source.Length, blockerDistance = blocker.Length;
        if (blockerDistance >= distance || Vec3d.Dot(source, blocker) <= 0) return 1;
        if (blockerDistance <= blockerRadius) return 0;
        double r = Math.Asin(Math.Clamp(radius / distance, 0, 1));
        double b = Math.Asin(Math.Clamp(blockerRadius / blockerDistance, 0, 1));
        double d = Math.Atan2(Vec3d.Cross(source / distance, blocker / blockerDistance).Length,
            Vec3d.Dot(source / distance, blocker / blockerDistance));
        if (d >= r + b) return 1;
        if (d <= Math.Abs(r - b)) return b >= r ? 0 : 1 - b * b / (r * r);
        double area = r * r * Math.Acos(Math.Clamp((d * d + r * r - b * b) / (2 * d * r), -1, 1))
            + b * b * Math.Acos(Math.Clamp((d * d + b * b - r * r) / (2 * d * b), -1, 1))
            - .5 * Math.Sqrt(Math.Max(0, (-d + r + b) * (d + r - b) * (d - r + b) * (d + r + b)));
        return Math.Clamp(1 - area / (Math.PI * r * r), 0, 1);
    }

    // Start fading away from the optical axis, reaching zero slightly beyond
    // the viewport so a visible halo does not switch off at the screen edge.
    internal static double ViewFalloff(double x, double y) =>
        SmoothStep(1 - Math.Sqrt(x * x + y * y) / 1.2);

    // Fade over the last ~24 degrees before the surface horizon. This
    // removes the point-source occlusion pop without leaking through a body.
    internal static double SurfaceFalloff(double cosine) => SmoothStep(cosine / .4);

    private static double SmoothStep(double value)
    {
        double t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static double ImpactEnvelope(double age) => age < 0 || age >= 12 ? 0 :
        (1.6 * Math.Exp(-age / 1.1) + .65 * Math.Exp(-age / 4)) * Math.Clamp((12 - age) / 4, 0, 1);
}
