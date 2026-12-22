using System;
using System.Collections.Generic;
using Engine.Core;

namespace Engine.Sim;

// A deterministic pre-order snapshot of the rails hierarchy. Evaluating an
// external moon composes its conic against the CURRENT RK stage of a promoted
// parent; it never queries a window recursively or advances authoritative state.
internal sealed partial class NBodyForceModel
{
    private readonly CelestialBody[] _bodies;
    private readonly int[] _parent;
    private readonly int[] _promoted;
    private readonly double[] _mu;
    private readonly OrbitalElements?[] _orbits;
    private readonly Vec3d[] _positions;
    private readonly Dictionary<CelestialBody, int> _indices = [];

    internal NBodyForceModel(StarSystem system, IReadOnlyList<CelestialBody> promoted)
    {
        var bodies = new List<CelestialBody>();
        Visit(system.Root);
        _bodies = bodies.ToArray();
        _parent = new int[bodies.Count]; _promoted = new int[bodies.Count];
        _mu = new double[bodies.Count]; _orbits = new OrbitalElements?[bodies.Count];
        _positions = new Vec3d[bodies.Count];
        for (int i = 0; i < bodies.Count; i++)
        {
            CelestialBody body = bodies[i];
            _indices.Add(body, i);
            _parent[i] = body.Parent is { } parent ? _indices[parent] : -1;
            _promoted[i] = -1;
            for (int j = 0; j < promoted.Count; j++)
                if (ReferenceEquals(body, promoted[j])) { _promoted[i] = j; break; }
            _mu[i] = body.GravitationalParameter; _orbits[i] = body.Orbit;
        }
        void Visit(CelestialBody body)
        {
            bodies.Add(body);
            foreach (CelestialBody child in body.Children) Visit(child);
        }
    }

    internal void AddExternalGravity(double time, double[] local, Vec3d origin, double[] derivative)
    {
        FillPositions(time, local, origin);
        for (int i = 0; i < _bodies.Length; i++)
        {
            int promoted = _promoted[i];
            if (promoted < 0) continue;
            Vec3d acceleration = Vec3d.Zero;
            for (int j = 0; j < _bodies.Length; j++)
            {
                if (_promoted[j] >= 0) continue; // Mutual pairs are summed by the solver.
                Vec3d delta = _positions[j] - _positions[i];
                double squared = delta.LengthSquared;
                if (!(squared > 0))
                {
                    derivative[promoted * 6 + 3] = double.NaN;
                    return; // Reject/refine an attempted stage through a singular centre.
                }
                acceleration += delta * (_mu[j] / (squared * Math.Sqrt(squared)));
            }
            int offset = promoted * 6 + 3;
            AdaptiveNBodySolver.Write(derivative, offset,
                AdaptiveNBodySolver.Read(derivative, offset) + acceleration);
        }
    }

    // One tick asks for the same instant again and again: a Hill radius for each promoted body,
    // the last gravity frame, and then the first frame of the next tick.
    private readonly (double Time, OrbitalState[] States)[] _solved = new (double, OrbitalState[])[4];
    private int _oldest;

    /// <summary>Parent-relative states of the bodies still on rails; zero for all others.</summary>
    private OrbitalState[] RailsAt(double time)
    {
        foreach (var known in _solved) if (known.States is not null && known.Time == time) return known.States;
        var states = _solved[_oldest].States ?? new OrbitalState[_bodies.Length];
        for (int i = 0; i < states.Length; i++)
            if (_promoted[i] < 0 && _parent[i] >= 0) states[i] = OrbitalMechanics.ToStateVectors(_orbits[i]!.Value, time);
        _solved[_oldest] = (time, states); _oldest = (_oldest + 1) % _solved.Length;
        return states;
    }

    private void FillPositions(double time, double[] local, Vec3d origin)
    {
        var rails = RailsAt(time);
        for (int i = 0; i < _bodies.Length; i++)
            _positions[i] = _promoted[i] >= 0 ? AdaptiveNBodySolver.Read(local, _promoted[i] * 6)
                : _parent[i] < 0 ? -origin
                : _positions[_parent[i]] + rails[i].Position;
    }

    internal double HillRadius(CelestialBody body, double time, double[] rootState)
    {
        FillPositions(time, rootState, Vec3d.Zero);
        int index = _indices[body];
        double strongest = 0, separation = 0, dominantMu = 0;
        for (int i = 0; i < _bodies.Length; i++)
        {
            if (i == index) continue;
            double distance = (_positions[i] - _positions[index]).Length;
            double acceleration = _mu[i] / (distance * distance);
            if (acceleration > strongest)
            { strongest = acceleration; separation = distance; dominantMu = _mu[i]; }
        }
        double radius = separation * Math.Cbrt(body.GravitationalParameter / (3 * dominantMu));
        if (!double.IsFinite(radius) || radius <= 0)
            throw new InvalidOperationException("nbody-invalid-hill-sphere: dominant attractor has no finite separation.");
        return radius;
    }
}
