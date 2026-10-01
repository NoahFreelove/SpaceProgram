using System;
using Engine.Core;

namespace Engine.Sim;

internal sealed class NBodyGravityFrame(OrbitalState[] states, Vec3d[] accelerations, double[] mu)
{
    internal OrbitalState State(int body) => states[body];
    internal Vec3d BodyAcceleration(int body) => accelerations[body];
    internal Vec3d Gravity(Vec3d position)
    {
        Vec3d result = Vec3d.Zero;
        for (int i = 0; i < states.Length; i++)
        {
            Vec3d delta = states[i].Position - position;
            double squared = delta.LengthSquared;
            if (!(squared > 0)) throw new InvalidOperationException("Test particle reached an attractor's centre.");
            result += delta * (mu[i] / (squared * Math.Sqrt(squared)));
        }
        return result;
    }
}

// The RK4 cadence asks only at 0, 1/2, and 1. Shared immutable frames avoid
// re-propagating every massive body for every particle and RK stage.
internal sealed class NBodyGravityContext(NBodyGravityFrame[] frames, int parent, bool rootCoordinates)
{
    internal bool RootCoordinates => rootCoordinates;
    private NBodyGravityFrame Frame(double fraction) => frames[fraction == 0 ? 0 : fraction == 1 ? 2 : 1];
    internal OrbitalState ParentState(double fraction) => Frame(fraction).State(parent);
    internal Vec3d Acceleration(Vec3d position, double fraction)
    {
        var frame = Frame(fraction);
        return rootCoordinates ? frame.Gravity(position)
            : frame.Gravity(frame.State(parent).Position + position) - frame.BodyAcceleration(parent);
    }
}

internal sealed partial class NBodyForceModel
{
    internal int IndexOf(CelestialBody body) => _indices[body];
    internal NBodyGravityFrame CaptureGravity(double time, double[] root)
    {
        var states = new OrbitalState[_bodies.Length];
        var local = new OrbitalState[_bodies.Length];
        for (int i = 0; i < states.Length; i++)
        {
            if (_promoted[i] is >= 0 and var promoted)
                states[i] = new OrbitalState(AdaptiveNBodySolver.Read(root, promoted * 6), AdaptiveNBodySolver.Read(root, promoted * 6 + 3));
            else if (_parent[i] >= 0)
            {
                local[i] = OrbitalMechanics.ToStateVectors(_orbits[i]!.Value, time);
                var parent = states[_parent[i]];
                states[i] = new OrbitalState(parent.Position + local[i].Position, parent.Velocity + local[i].Velocity);
            }
        }
        var accelerations = new Vec3d[states.Length];
        for (int i = 0; i < states.Length; i++)
        {
            if (_promoted[i] >= 0)
            {
                for (int j = 0; j < states.Length; j++)
                {
                    if (i == j) continue;
                    Vec3d delta = states[j].Position - states[i].Position;
                    double squared = delta.LengthSquared;
                    accelerations[i] += delta * (_mu[j] / (squared * Math.Sqrt(squared)));
                }
            }
            else if (_parent[i] >= 0)
            {
                double radius = local[i].Position.Length;
                accelerations[i] = accelerations[_parent[i]] + local[i].Position * (-_mu[_parent[i]] / (radius * radius * radius));
            }
        }
        return new NBodyGravityFrame(states, accelerations, _mu);
    }
}
