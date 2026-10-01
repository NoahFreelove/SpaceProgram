using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Engine.Core;
using Engine.Sim;

// Prototype only: no engine state or APIs change. Dormand-Prince 5(4)
// tableau independently transcribed from Drake's RungeKutta5Integrator:
// https://drake.mit.edu/doxygen_cxx/classdrake_1_1systems_1_1_runge_kutta5_integrator.html
internal static class Program
{
    private static void Main(string[] args)
    {
        var results = new List<object>();
        // The 0.99/1.01 cases pass within 100 km: they exercise adaptive
        // refinement near periapsis rather than only sparse orbital motion.
        foreach (double eccentricity in new[] { 0.0, 0.7, 0.99, 1.01, 1.5 })
        {
            double[] mu = [1e14, 1e12];
            double sum = mu[0] + mu[1];
            double a = eccentricity < 1 ? 1e7 : -1e7;
            var orbit = new OrbitalElements(a, eccentricity, 0, 0, 0,
                eccentricity < 1 ? .3 : -1, 0, sum);
            OrbitalState initial = OrbitalMechanics.ToStateVectors(orbit, 0);
            var y = new double[12];
            Write(y, 0, initial, -mu[1] / sum);
            Write(y, 1, initial, mu[0] / sum);
            double initialEnergy = Energy(y, mu);
            var solver = new AdaptiveNBodyPrototype(mu, y);
            long target = eccentricity < 1 ? (long)(orbit.Period / .02) : 500000;
            long start = Stopwatch.GetTimestamp();
            solver.AdvanceTo(target);
            double wall = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var expected = OrbitalMechanics.ToStateVectors(orbit, target * .02);
            var measured = new Vec3d(solver.State[6] - solver.State[0], solver.State[7] - solver.State[1], solver.State[8] - solver.State[2]);
            double positionError = (measured - expected.Position).Length / expected.Position.Length;
            double energyError = Math.Abs((Energy(solver.State, mu) - initialEnergy) / initialEnergy);
            if (positionError > 1e-7 || energyError > 1e-7) throw new InvalidOperationException("Prototype exceeded reference tolerance.");
            var partitioned = new AdaptiveNBodyPrototype(mu, y);
            for (long tick = 1; tick <= target; tick++) partitioned.AdvanceTo(tick);
            for (int i = 0; i < y.Length; i++)
                if (BitConverter.DoubleToInt64Bits(solver.State[i]) != BitConverter.DoubleToInt64Bits(partitioned.State[i]))
                    throw new InvalidOperationException("Request partition changed the trajectory.");
            var interrupted = new AdaptiveNBodyPrototype(mu, y);
            interrupted.AdvanceTo(target / 2 + 1);
            string checkpoint = interrupted.Save();
            var restored = AdaptiveNBodyPrototype.Load(checkpoint);
            if (checkpoint != restored.Save()) throw new InvalidOperationException("Checkpoint round-trip differs.");
            restored.AdvanceTo(target);
            for (int i = 0; i < y.Length; i++)
                if (BitConverter.DoubleToInt64Bits(solver.State[i]) != BitConverter.DoubleToInt64Bits(restored.State[i]))
                    throw new InvalidOperationException("Checkpoint changed continuation.");
            results.Add(new { checkpointBitExact = true, partitionBitExact = true, eccentricity,
                periapsisMeters = Math.Abs(a * (1 - eccentricity)), ticks = target,
                positionError, energyError, wallMs = wall, solver.Accepted, solver.Rejected });
        }
        {
            var mu = new double[32]; var y = new double[192]; mu[0] = 1e20;
            for (int i = 1; i < 32; i++)
            {
                mu[i] = 1e10;
                double radius = 1e9 + i * 1e8;
                double phase = i * 2.399963229728653;
                y[6 * i] = radius * Math.Cos(phase); y[6 * i + 1] = radius * Math.Sin(phase);
                double speed = Math.Sqrt(mu[0] / radius);
                y[6 * i + 3] = -speed * Math.Sin(phase); y[6 * i + 4] = speed * Math.Cos(phase);
            }
            var solver = new AdaptiveNBodyPrototype(mu, y);
            double energy = Energy(y, mu);
            long start = Stopwatch.GetTimestamp();
            solver.AdvanceTo(5000000);
            double wall = Stopwatch.GetElapsedTime(start).TotalSeconds;
            double energyError = Math.Abs((Energy(solver.State, mu) - energy) / energy);
            if (!double.IsFinite(energyError) || energyError > 1e-7)
                throw new InvalidOperationException("32-body energy error exceeded reference tolerance.");
            results.Add(new { bodies = 32, simulatedSeconds = 100000, wallSeconds = wall,
                throughput = 100000 / wall, energyError, solver.Accepted, solver.Rejected });
        }
        string json = JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(args.Length == 0 ? "nbody-prototype.json" : args[0], json);
        Console.WriteLine(json);
    }

    private static void Write(double[] y, int body, OrbitalState state, double scale)
    {
        int k = 6 * body;
        y[k] = state.Position.X * scale; y[k + 1] = state.Position.Y * scale; y[k + 2] = state.Position.Z * scale;
        y[k + 3] = state.Velocity.X * scale; y[k + 4] = state.Velocity.Y * scale; y[k + 5] = state.Velocity.Z * scale;
    }

    private static double Energy(double[] y, double[] mu)
    {
        double energy = 0;
        for (int i = 0; i < mu.Length; i++)
        {
            int a = i * 6;
            energy += .5 * mu[i] * (y[a + 3] * y[a + 3] + y[a + 4] * y[a + 4] + y[a + 5] * y[a + 5]);
            for (int j = i + 1; j < mu.Length; j++)
            {
                int b = j * 6; double x = y[b] - y[a], z = y[b + 2] - y[a + 2], v = y[b + 1] - y[a + 1];
                energy -= mu[i] * mu[j] / Math.Sqrt(x * x + z * z + v * v);
            }
        }
        return energy;
    }
}

internal sealed class AdaptiveNBodyPrototype
{
    // Shampine quartic continuous extension, rational coefficients recorded
    // in SciPy RK45 (no SciPy runtime or dependency):
    // https://github.com/scipy/scipy/blob/main/scipy/integrate/_ivp/rk.py
    private static readonly double[][] P =
    [
        [1, -8048581381.0/2820520608, 8663915743.0/2820520608, -12715105075.0/11282082432],
        [0, 0, 0, 0],
        [0, 131558114200.0/32700410799, -68118460800.0/10900136933, 87487479700.0/32700410799],
        [0, -1754552775.0/470086768, 14199869525.0/1410260304, -10690763975.0/1880347072],
        [0, 127303824393.0/49829197408, -318862633887.0/49829197408, 701980252875.0/199316789632],
        [0, -282668133.0/205662961, 2019193451.0/616988883, -1453857185.0/822651844],
        [0, 40617522.0/29380423, -110615467.0/29380423, 69997945.0/29380423]
    ];
    private static readonly double[][] A =
    [
        [], [1.0/5], [3.0/40, 9.0/40], [44.0/45, -56.0/15, 32.0/9],
        [19372.0/6561, -25360.0/2187, 64448.0/6561, -212.0/729],
        [9017.0/3168, -355.0/33, 46732.0/5247, 49.0/176, -5103.0/18656],
        [35.0/384, 0, 500.0/1113, 125.0/192, -2187.0/6784, 11.0/84]
    ];
    private static readonly double[] B4 = [5179.0/57600, 0, 7571.0/16695, 393.0/640, -92097.0/339200, 187.0/2100, 1.0/40];
    private readonly double[] _mu;
    private readonly double[][] _k;
    private readonly double[] _scratch;
    private readonly double[] _candidate;
    private long _tick;
    private long _step = 4096;
    private readonly double[] _state;
    private readonly double[] _previous;
    private readonly double[] _dense;
    private long _previousTick;
    private long _requestedTick;
    internal double[] State { get; }
    internal int Accepted { get; private set; }
    internal int Rejected { get; private set; }

    internal AdaptiveNBodyPrototype(double[] mu, double[] state)
    {
        _mu = (double[])mu.Clone(); State = (double[])state.Clone();
        _state = (double[])state.Clone(); _previous = new double[state.Length];
        _dense = new double[state.Length * 4];
        _scratch = new double[state.Length]; _candidate = new double[state.Length];
        _k = new double[7][];
        for (int i = 0; i < 7; i++) _k[i] = new double[state.Length];
    }

    internal sealed record Checkpoint(double[] Mu, double[] State, double[] Integrated,
        double[] Previous, double[] Dense, long Tick, long PreviousTick, long RequestedTick,
        long Step, int Accepted, int Rejected);

    internal string Save() => JsonSerializer.Serialize(new Checkpoint(_mu, State, _state,
        _previous, _dense, _tick, _previousTick, _requestedTick, _step, Accepted, Rejected));

    internal static AdaptiveNBodyPrototype Load(string json)
    {
        var c = JsonSerializer.Deserialize<Checkpoint>(json)!;
        var result = new AdaptiveNBodyPrototype(c.Mu, c.State);
        Array.Copy(c.Integrated, result._state, c.Integrated.Length);
        Array.Copy(c.Previous, result._previous, c.Previous.Length);
        Array.Copy(c.Dense, result._dense, c.Dense.Length);
        result._tick = c.Tick; result._previousTick = c.PreviousTick;
        result._requestedTick = c.RequestedTick; result._step = c.Step;
        result.Accepted = c.Accepted; result.Rejected = c.Rejected;
        return result;
    }

    internal void AdvanceTo(long target)
    {
        if (target < _requestedTick) throw new ArgumentOutOfRangeException(nameof(target));
        while (_tick < target)
        {
            long ticks = _step;
            double h = ticks * .02;
            Derivative(_state, _k[0]);
            for (int stage = 1; stage < 7; stage++)
            {
                for (int i = 0; i < _state.Length; i++)
                {
                    double sum = 0;
                    for (int j = 0; j < stage; j++) sum += A[stage][j] * _k[j][i];
                    _scratch[i] = _state[i] + h * sum;
                }
                Derivative(_scratch, _k[stage]);
            }
            double error = 0;
            for (int i = 0; i < _state.Length; i++)
            {
                _candidate[i] = _scratch[i];
                double low = 0;
                for (int stage = 0; stage < 7; stage++) low += B4[stage] * _k[stage][i];
                double difference = Math.Abs(_candidate[i] - (_state[i] + h * low));
                double absoluteTolerance = i % 6 < 3 ? 1e-3 : 1e-6;
                double scale = absoluteTolerance + 1e-10 * Math.Max(Math.Abs(_state[i]), Math.Abs(_candidate[i]));
                error = Math.Max(error, difference / scale);
            }
            if (!double.IsFinite(error)) throw new InvalidOperationException("Nonfinite integration error.");
            if (error > 1)
            {
                if (ticks == 1) throw new InvalidOperationException("Minimum tick cannot satisfy tolerance.");
                _step = ticks / 2; Rejected++; continue;
            }
            _previousTick = _tick;
            Array.Copy(_state, _previous, _state.Length);
            for (int i = 0; i < _state.Length; i++)
                for (int power = 0; power < 4; power++)
                {
                    double coefficient = 0;
                    for (int stage = 0; stage < 7; stage++) coefficient += P[stage][power] * _k[stage][i];
                    _dense[i * 4 + power] = coefficient;
                }
            Array.Copy(_candidate, _state, _state.Length);
            _tick += ticks; Accepted++;
            _step = error < 1.0/64 ? Math.Min(ticks * 2, 1048576) : ticks;
        }
        _requestedTick = target;
        if (target == _tick) Array.Copy(_state, State, _state.Length);
        else
        {
            double x = (target - _previousTick) / (double)(_tick - _previousTick);
            double h = (_tick - _previousTick) * .02;
            for (int i = 0; i < _state.Length; i++)
            {
                int d = i * 4;
                State[i] = _previous[i] + h * x * (_dense[d] + x * (_dense[d + 1] + x * (_dense[d + 2] + x * _dense[d + 3])));
            }
        }
    }

    private void Derivative(double[] state, double[] output)
    {
        Array.Clear(output);
        for (int i = 0; i < _mu.Length; i++)
        {
            int a = 6 * i;
            output[a] = state[a + 3]; output[a + 1] = state[a + 4]; output[a + 2] = state[a + 5];
            for (int j = i + 1; j < _mu.Length; j++)
            {
                int b = 6 * j;
                double x = state[b] - state[a], y = state[b + 1] - state[a + 1], z = state[b + 2] - state[a + 2];
                double squared = x*x + y*y + z*z;
                if (!(squared > 0)) throw new InvalidOperationException("Point masses coincide; collision resolution required.");
                double inverseCube = 1 / (squared * Math.Sqrt(squared));
                output[a + 3] += _mu[j] * x * inverseCube; output[a + 4] += _mu[j] * y * inverseCube; output[a + 5] += _mu[j] * z * inverseCube;
                output[b + 3] -= _mu[i] * x * inverseCube; output[b + 4] -= _mu[i] * y * inverseCube; output[b + 5] -= _mu[i] * z * inverseCube;
            }
        }
    }
}
