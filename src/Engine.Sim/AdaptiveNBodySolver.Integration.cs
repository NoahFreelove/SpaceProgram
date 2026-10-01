using System;
using Engine.Core;

namespace Engine.Sim;

internal sealed partial class AdaptiveNBodySolver
{
    private static readonly double[] C = [0, 1.0 / 5, 3.0 / 10, 4.0 / 5, 8.0 / 9, 1, 1];

    private void Step()
    {
        long units = _step;
        double h = units * (_dt / UnitsPerTick);
        bool finite = Derivative(_end, _state, _k[0]);
        for (int stage = 1; finite && stage < 7; stage++)
        {
            for (int i = 0; i < _state.Length; i++)
            {
                double sum = 0;
                for (int j = 0; j < stage; j++) sum += A[stage][j] * _k[j][i];
                _scratch[i] = _state[i] + h * sum;
            }
            finite = Derivative(_end + units * C[stage], _scratch, _k[stage]);
        }
        double error = finite ? 0 : double.PositiveInfinity;
        if (finite)
        {
            Array.Copy(_scratch, _candidate, _state.Length);
            for (int body = 0; body < _mu.Length; body++)
            {
                double separation = double.PositiveInfinity, relativeSpeed = double.PositiveInfinity;
                for (int other = 0; other < _mu.Length; other++)
                {
                    if (other == body) continue;
                    separation = Math.Min(separation, Math.Min(
                        (Read(_state, body * 6) - Read(_state, other * 6)).Length,
                        (Read(_candidate, body * 6) - Read(_candidate, other * 6)).Length));
                    relativeSpeed = Math.Min(relativeSpeed, Math.Max(1, Math.Max(
                        (Read(_state, body * 6 + 3) - Read(_state, other * 6 + 3)).Length,
                        (Read(_candidate, body * 6 + 3) - Read(_candidate, other * 6 + 3)).Length)));
                }
                for (int component = 0; component < 6; component++)
                {
                    int i = body * 6 + component;
                    double difference = 0;
                    // Difference of the embedded weights avoids subtracting
                    // two large, almost equal position estimates.
                    for (int stage = 0; stage < 7; stage++)
                        difference += ((stage < 6 ? A[6][stage] : 0) - B4[stage]) * _k[stage][i];
                    double absolute = component < 3 ? _options.AbsolutePositionToleranceMeters
                        : _options.AbsoluteVelocityToleranceMetersPerSecond;
                    double scale = Math.Min(Math.Max(Math.Abs(_state[i]), Math.Abs(_candidate[i])),
                        component < 3 ? separation : relativeSpeed);
                    error = Math.Max(error, Math.Abs(h * difference) / (absolute + _options.RelativeTolerance * scale));
                }
            }
        }
        if (!double.IsFinite(error) || error > 1)
        {
            if (units == 1)
                throw new InvalidOperationException("nbody-minimum-step: encounter cannot meet the configured tolerance.");
            _step = units / 2; Rejected++; return;
        }
        _begin = _end; _span = units;
        Array.Copy(_state, _previous, _state.Length);
        for (int i = 0; i < _state.Length; i++)
            for (int power = 0; power < 4; power++)
            {
                double coefficient = 0;
                for (int stage = 0; stage < 7; stage++) coefficient += P[stage][power] * _k[stage][i];
                _dense[i * 4 + power] = coefficient;
            }
        Array.Copy(_candidate, _state, _state.Length);
        _end = checked(_end + units);
        Accepted++;
        Contact? found = FindContact();
        _externalContact?.Invoke(TimeAt(_begin), h, OriginAt(_begin), _originVelocity,
            _previous, _dense, found is { } first ? (first.Units - _begin) / _span : 1,
            _options.AbsolutePositionToleranceMeters);
        if (found is { } hit)
        {
            var atContact = new double[_state.Length];
            EvaluateLocal(hit.Units, atContact);
            _contact = hit; _contactState = atContact;
            _end = checked((long)Math.Ceiling(hit.Units / UnitsPerTick) * UnitsPerTick);
            Array.Copy(atContact, _state, _state.Length);
        }
        _step = error < 1.0 / 64 ? Math.Min(units * 2, 1048576 * UnitsPerTick) : units;
    }

    private bool Derivative(double units, double[] state, double[] output)
    {
        Array.Clear(output);
        for (int i = 0; i < _mu.Length; i++)
        {
            int a = 6 * i;
            output[a] = state[a + 3]; output[a + 1] = state[a + 4]; output[a + 2] = state[a + 5];
            for (int j = i + 1; j < _mu.Length; j++)
            {
                int b = 6 * j;
                Vec3d delta = Read(state, b) - Read(state, a);
                double squared = delta.LengthSquared;
                if (!(squared > 0) || !double.IsFinite(squared)) return false;
                double inverseCube = 1 / (squared * Math.Sqrt(squared));
                Vec3d force = delta * inverseCube;
                Write(output, a + 3, Read(output, a + 3) + force * _mu[j]);
                Write(output, b + 3, Read(output, b + 3) - force * _mu[i]);
            }
        }
        _external?.Invoke(TimeAt(units), state, OriginAt(units), output);
        foreach (double value in output) if (!double.IsFinite(value)) return false;
        return true;
    }
}
