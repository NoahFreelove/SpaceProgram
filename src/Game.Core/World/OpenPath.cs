using System;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.World;

/// <summary>Paths that come from so far away that nothing at the end of them has any pull yet, or go there.</summary>
public static class OpenPath
{
    /// <summary>Where a craft is, and how fast, on its way in.</summary>
    /// <param name="mu">Pull of what it falls towards.</param>
    /// <param name="way">The direction it has been travelling in all this time.</param>
    /// <param name="excess">Its speed out there, m/s.</param>
    /// <param name="lowest">How close it will come, m from the middle, if nobody does anything.</param>
    /// <param name="up">Seen from this side it goes round against the clock. Only the part of it across the way counts.</param>
    /// <param name="distance">How far out it is now, m from the middle.</param>
    public static OrbitalState Inbound(double mu, in Vec3d way, double excess, double lowest, in Vec3d up, double distance)
    {
        if (!(mu > 0) || !(excess > 0) || !(lowest > 0) || !(distance > lowest) || !double.IsFinite(distance)) throw new ArgumentOutOfRangeException(nameof(distance), "An open path needs a pull, a speed, a lowest point and a place further out than that.");
        Vec3d on = way.Normalized(), axis = up - on * Vec3d.Dot(up, on); if (axis.Length < 1e-9 * up.Length || up.Length == 0) throw new ArgumentException("The way leads straight along the axis, so there is no telling which way round is meant.", nameof(up)); axis = axis.Normalized();
        // It has come in along the asymptote of a hyperbola, which lies acos(-1/e) before the lowest point.
        double e = 1 + lowest * excess * excess / mu, p = lowest * (1 + e); Vec3d low = on / e - Vec3d.Cross(axis, on) * Math.Sqrt(1 - 1 / (e * e)), ahead = Vec3d.Cross(axis, low);
        double cos = Math.Clamp((p / distance - 1) / e, -1, 1), sin = -Math.Sqrt(1 - cos * cos), speed = Math.Sqrt(mu / p);
        return new((low * cos + ahead * sin) * distance, (low * -sin + ahead * (e + cos)) * speed);
    }
}
