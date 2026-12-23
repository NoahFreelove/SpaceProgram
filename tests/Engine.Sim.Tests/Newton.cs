using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;

namespace Engine.Sim.Tests;

/// <summary>Every body pulls at every other one, step by step: what the rails of a system are compared with.</summary>
/// <remarks>Fourth-order symplectic steps (Forest and Ruth 1990), which keep energy bounded over many thousand turns. Shares no code with the game.</remarks>
internal sealed class Newton
{
    private readonly double[] _mu; private readonly Vec3d[] _at, _speed, _pull;
    internal Newton(IReadOnlyList<(double Mu, OrbitalState State)> bodies)
    { _mu = bodies.Select(b => b.Mu).ToArray(); _at = bodies.Select(b => b.State.Position).ToArray(); _speed = bodies.Select(b => b.State.Velocity).ToArray(); _pull = new Vec3d[_mu.Length]; }

    /// <summary>All bodies with mass, as they stand at a moment. The points between pairs are left out.</summary>
    internal static Newton Of(StarSystem system, double time, out string[] names)
    {
        var bodies = system.Bodies.Where(b => !b.IsBarycentre).ToArray(); names = bodies.Select(b => b.Name).ToArray();
        return new(bodies.Select(b => (b.GravitationalParameter, b.AbsoluteState(time))).ToArray());
    }
    internal Vec3d this[int i] => _at[i];
    internal Vec3d Speed(int i) => _speed[i];

    private static readonly double Theta = 1 / (2 - Math.Cbrt(2));
    internal void Run(double seconds, long steps)
    {
        double h = seconds / steps; double[] drift = [Theta / 2, (1 - Theta) / 2, (1 - Theta) / 2, Theta / 2], kick = [Theta, 1 - 2 * Theta, Theta];
        for (long s = 0; s < steps; s++)
            for (int k = 0; k < 4; k++)
            {
                for (int i = 0; i < _at.Length; i++) _at[i] += _speed[i] * (drift[k] * h);
                if (k == 3) break;
                Pull(); for (int i = 0; i < _at.Length; i++) _speed[i] += _pull[i] * (kick[k] * h);
            }
    }
    private void Pull()
    {
        Array.Clear(_pull);
        for (int i = 0; i < _at.Length; i++) for (int j = i + 1; j < _at.Length; j++)
            { Vec3d to = _at[j] - _at[i]; double square = to.LengthSquared; to /= square * Math.Sqrt(square); _pull[i] += to * _mu[j]; _pull[j] -= to * _mu[i]; }
    }
}
