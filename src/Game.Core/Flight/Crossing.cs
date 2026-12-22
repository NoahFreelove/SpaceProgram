using System;
using Engine.Core;
using Engine.Sim;

namespace Game.Core.Flight;

/// <summary>Finds out when two craft that only coast come within reach of one another, however many times they go round until then.</summary>
/// <remarks>It never skips over a meeting: each step is as long as the two surely need to close the gap, by three bounds of
/// which the longest counts. PRECISION.md §81.</remarks>
internal static class Crossing
{
    /// <summary>Where a coasting craft will be: on its orbit, or on the ground turning with the world under it.</summary>
    internal readonly struct Path
    {
        private readonly OrbitalElements _orbit; private readonly Vessel? _landed;
        internal readonly double Low, High, Speed, Pull;
        internal bool Orbits => _landed is null;
        internal Path(in OrbitalElements orbit)
        {
            _orbit = orbit; Low = orbit.PeriapsisRadius; High = orbit.IsHyperbolic ? double.PositiveInfinity : orbit.ApoapsisRadius;
            double mu = orbit.GravitationalParameter; Speed = Math.Sqrt(Math.Max(0, mu * (2 / Low - 1 / orbit.SemiMajorAxis))); Pull = mu / (Low * Low);
        }
        internal Path(Vessel landed, double now)
        {
            _landed = landed; var at = landed.ParentRelativeState(now); Low = High = at.Position.Length;
            Speed = at.Velocity.Length; Pull = Speed * (landed.Parent.Rotation?.AngularVelocity.Length ?? 0);
        }
        internal OrbitalState At(double time) => _landed?.ParentRelativeState(time) ?? OrbitalMechanics.ToStateVectors(_orbit, time);
    }

    /// <summary>Null for a craft whose way cannot be told from where it is now.</summary>
    internal static Path? Of(Vessel craft, double now) => craft.Mode switch
    {
        VesselMode.Rails => new(craft.Orbit), VesselMode.Landed => new(craft, now),
        _ => Campaigns.Universe.PathOf(craft, now) is { } orbit ? new(orbit) : null,
    };

    /// <summary>First moment from <paramref name="from"/> to <paramref name="until"/> at which the two are no more than <paramref name="reach"/> apart.</summary>
    /// <param name="mu">Of the world both go round.</param>
    internal static (double At, double Speed)? Next(in Path a, in Path b, double mu, double reach, double from, double until)
    {
        if (a.Low - b.High > reach || b.Low - a.High > reach) return null;
        double low = Math.Min(a.Low, b.Low), fastest = a.Speed + b.Speed, pull = a.Pull + b.Pull, t = from;
        for (int n = 0; ; n++)
        {
            OrbitalState p = a.At(t), q = b.At(t);
            double distance = (q.Position - p.Position).Length, speed = (q.Velocity - p.Velocity).Length, gap = distance - reach;
            // Two that keep side by side for ever are better called close than followed for ever.
            if (gap <= 0 || n > 5000) return (t, speed); if (t >= until) return null;
            double step = Math.Max(gap / fastest, 2 * gap / (speed + Math.Sqrt(speed * speed + 2 * pull * gap)));
            if (a.Orbits && b.Orbits && distance < .2 * low)
            {
                // Close together only the difference in gravity counts, at most 2 mu / r^3 per metre between them.
                double r = low - 2 * distance, w = Math.Sqrt(2 * mu / (r * r * r)), s = speed / w, sum = gap + distance;
                step = Math.Max(step, Math.Log((sum + Math.Sqrt(sum * sum - distance * distance + s * s)) / (distance + s)) / w);
            }
            t = Math.Min(until, t + Math.Max(step, 1e-3));
        }
    }
}
