using System;
using Engine.Core;

namespace Engine.Sim;

internal sealed partial class NBodyForceModel
{
    internal void ValidateContactScope(double time, double[] rootState, double tolerance)
    {
        FillPositions(time, rootState, Vec3d.Zero);
        for (int i = 0; i < _bodies.Length; i++)
            for (int j = 0; _promoted[i] >= 0 && j < _bodies.Length; j++)
                if (_promoted[j] < 0 && (_positions[i] - _positions[j]).Length <=
                    _bodies[i].Radius + _bodies[j].Radius + 2 * tolerance)
                    Refuse(i, j);
    }

    internal void CheckExternalContacts(double time, double duration, Vec3d origin,
        Vec3d originVelocity, double[] previous, double[] dense, double maxFraction, double tolerance)
    {
        // A velocity bound on the dense polynomial plus the GLOBAL Kepler
        // periapsis-speed bound gives a Lipschitz bound on separation. This
        // rejects empty intervals conservatively, including fast passes
        // between RK stages; it does not approximate the rails path by a line.
        var speed = new double[_bodies.Length];
        for (int i = 0; i < speed.Length; i++)
        {
            if (_promoted[i] is >= 0 and var promoted)
            {
                Vec3d bound = Vec3d.Zero;
                double[] components = new double[3];
                for (int axis = 0; axis < 3; axis++)
                    for (int power = 0; power < 4; power++)
                        components[axis] += (power + 1) * Math.Abs(dense[(promoted * 6 + axis) * 4 + power]);
                bound = new Vec3d(components[0], components[1], components[2]);
                speed[i] = bound.Length + originVelocity.Length;
            }
            else if (_parent[i] >= 0)
            {
                OrbitalElements orbit = _orbits[i]!.Value;
                speed[i] = speed[_parent[i]] + Math.Sqrt(orbit.GravitationalParameter *
                    (1 + orbit.Eccentricity) / orbit.PeriapsisRadius);
            }
        }
        var local = new double[previous.Length];
        for (int i = 0; i < _bodies.Length; i++)
            for (int j = 0; _promoted[i] >= 0 && j < _bodies.Length; j++)
            {
                if (_promoted[j] >= 0) continue;
                double radius = _bodies[i].Radius + _bodies[j].Radius + 2 * tolerance;
                double velocityBound = speed[i] + speed[j];
                int work = 0;
                Search(0, maxFraction, 0);

                void Search(double low, double high, int depth)
                {
                    if (++work > 65536 || depth > 60)
                        throw new InvalidOperationException("nbody-contact-resolution-limit: reduce the requested window advance.");
                    double mid = (low + high) * .5;
                    for (int k = 0; k < local.Length; k++)
                    {
                        int d = k * 4;
                        local[k] = previous[k] + duration * mid * (dense[d] + mid *
                            (dense[d + 1] + mid * (dense[d + 2] + mid * dense[d + 3])));
                    }
                    FillPositions(time + duration * mid, local, origin + originVelocity * (duration * mid));
                    double distance = (_positions[i] - _positions[j]).Length;
                    double reach = velocityBound * duration * (high - low) * .5;
                    if (distance > radius + reach) return;
                    if (distance <= radius || reach <= tolerance) Refuse(i, j);
                    Search(low, mid, depth + 1);
                    Search(mid, high, depth + 1);
                }
            }
    }

    private void Refuse(int promoted, int other) => throw new InvalidOperationException(
        $"nbody-unpromoted-contact: '{_bodies[promoted].Name}' reaches '{_bodies[other].Name}'; " +
        "all collision participants must belong to the authored window. The fixed root cannot be a participant.");
}
