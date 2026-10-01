using System;
using Engine.Core;

namespace Engine.Sim;

internal delegate void ExternalNBodyGravity(
    double timeSeconds, double[] localState, Vec3d origin, double[] derivative);
internal delegate void ExternalNBodyContact(double timeSeconds, double duration,
    Vec3d origin, Vec3d originVelocity, double[] previous, double[] dense,
    double maxFraction, double positionTolerance);

internal sealed partial class AdaptiveNBodySolver
{
    // Integer subdivisions allow tight encounters without accumulating time.
    internal const long UnitsPerTick = 1024;
    private readonly double[] _mu;
    private readonly double[] _radii;
    private readonly NBodyWindowOptions _options;
    private readonly ExternalNBodyGravity? _external;
    private readonly ExternalNBodyContact? _externalContact;
    private readonly double _dt;
    private readonly double _epoch;
    private readonly long _startTick;
    private readonly Vec3d _originPosition;
    private readonly Vec3d _originVelocity;
    private readonly double[] _state;
    private readonly double[] _previous;
    private readonly double[] _dense;
    private readonly double[][] _k;
    private readonly double[] _scratch;
    private readonly double[] _candidate;
    private long _end;
    private long _begin;
    private long _span;
    private long _step = 4096 * UnitsPerTick;
    private long _requested;
    private Contact? _contact;
    private double[]? _contactState;

    internal readonly record struct Contact(int First, int Second, double Units);
    internal Contact? FirstContact => _contact;
    internal long RequestedTick => checked(_startTick + _requested / UnitsPerTick);
    internal long? ContactTick => _contact is { } contact
        ? checked(_startTick + (long)Math.Ceiling(contact.Units / UnitsPerTick)) : null;
    internal long SuggestedStepTicks => Math.Max(1, _step / UnitsPerTick);
    internal int Accepted { get; private set; }
    internal int Rejected { get; private set; }

    internal AdaptiveNBodySolver(double[] mu, double[] radii, double[] rootState,
        double fixedDt, double epoch, long startTick, NBodyWindowOptions options,
        ExternalNBodyGravity? external = null, ExternalNBodyContact? externalContact = null)
    {
        if (mu.Length is < 1 or > 32 || radii.Length != mu.Length || rootState.Length != mu.Length * 6)
            throw new ArgumentException("Invalid n-body population or state dimensions.");
        options.Validate(fixedDt);
        _mu = (double[])mu.Clone(); _radii = (double[])radii.Clone();
        _options = options; _external = external; _externalContact = externalContact;
        _dt = fixedDt; _epoch = epoch; _startTick = startTick;
        _originPosition = Read(rootState, 0);
        _originVelocity = Read(rootState, 3);
        _state = new double[rootState.Length];
        for (int i = 0; i < mu.Length; i++)
        {
            if (!double.IsFinite(mu[i]) || mu[i] <= 0 || !double.IsFinite(radii[i]) || radii[i] <= 0)
                throw new ArgumentException("Invalid n-body mass or radius.");
            Write(_state, i * 6, Read(rootState, i * 6) - _originPosition);
            Write(_state, i * 6 + 3, Read(rootState, i * 6 + 3) - _originVelocity);
        }
        RequireFinite(_state);
        _previous = (double[])_state.Clone();
        _dense = new double[_state.Length * 4];
        _scratch = new double[_state.Length]; _candidate = new double[_state.Length];
        _k = new double[7][];
        for (int i = 0; i < 7; i++) _k[i] = new double[_state.Length];
        for (int i = 0; i < mu.Length; i++)
            for (int j = i + 1; j < mu.Length; j++)
                if ((Read(_state, 6 * i) - Read(_state, 6 * j)).Length <= radii[i] + radii[j])
                {
                    _contact = new Contact(i, j, 0);
                    _contactState = (double[])_state.Clone();
                    return;
                }
    }

    // Save the accepted interval, not just the last requested sample. This
    // preserves the trajectory when a checkpoint falls inside a long step.
    internal sealed record Checkpoint(double[] Mu, double[] Radii,
        double[] OriginPosition, double[] OriginVelocity, double[] State,
        double[] Previous, double[] Dense, long End, long Begin, long Span,
        long Step, long Requested, Contact? Contact, double[]? ContactState,
        int Accepted, int Rejected);

    internal Checkpoint Capture() => new((double[])_mu.Clone(), (double[])_radii.Clone(),
        [_originPosition.X, _originPosition.Y, _originPosition.Z],
        [_originVelocity.X, _originVelocity.Y, _originVelocity.Z],
        (double[])_state.Clone(), (double[])_previous.Clone(), (double[])_dense.Clone(),
        _end, _begin, _span, _step, _requested, _contact,
        _contactState is { } contact ? (double[])contact.Clone() : null, Accepted, Rejected);

    private AdaptiveNBodySolver(Checkpoint saved, double fixedDt, double epoch,
        long startTick, NBodyWindowOptions options, ExternalNBodyGravity? external, ExternalNBodyContact? externalContact)
    {
        if (saved.Mu is null || saved.Radii is null || saved.State is null || saved.Previous is null ||
            saved.Dense is null || saved.OriginPosition is null || saved.OriginVelocity is null)
            throw new ArgumentException("Missing n-body checkpoint arrays.");
        int count = saved.Mu.Length, length = count * 6;
        if (count is < 1 or > 32 || saved.Radii.Length != count || saved.State.Length != length ||
            saved.Previous.Length != length || saved.Dense.Length != length * 4 ||
            saved.OriginPosition.Length != 3 || saved.OriginVelocity.Length != 3 ||
            saved.Begin < 0 || saved.End < saved.Begin || saved.Span < 0 ||
            saved.Requested < saved.Begin || saved.Requested > saved.End ||
            saved.Requested % UnitsPerTick != 0 || saved.Step is < 1 or > 1073741824 ||
            (saved.Step & (saved.Step - 1)) != 0 || saved.Accepted < 0 || saved.Rejected < 0)
            throw new ArgumentException("Invalid n-body checkpoint dimensions or timeline.");
        if ((saved.Span == 0 && (saved.Begin != 0 || saved.End != 0)) ||
            (saved.Contact is null && saved.Span != saved.End - saved.Begin) ||
            (saved.Span > 0 && (saved.Span > 1073741824 || (saved.Span & (saved.Span - 1)) != 0)))
            throw new ArgumentException("Invalid n-body accepted interval span.");
        foreach (double[] values in new[] { saved.Mu, saved.Radii, saved.State, saved.Previous,
            saved.Dense, saved.OriginPosition, saved.OriginVelocity }) RequireFinite(values);
        for (int i = 0; i < count; i++)
            if (saved.Mu[i] <= 0 || saved.Radii[i] <= 0) throw new ArgumentException("Invalid n-body checkpoint mass/radius.");
        if (saved.Contact is { } hit)
        {
            if (hit.First < 0 || hit.Second <= hit.First || hit.Second >= count ||
                !double.IsFinite(hit.Units) || hit.Units < saved.Begin || hit.Units > saved.End ||
                saved.ContactState?.Length != length)
                throw new ArgumentException("Invalid n-body checkpoint contact.");
            RequireFinite(saved.ContactState);
        }
        else if (saved.ContactState is not null)
            throw new ArgumentException("A contact state requires a contact.");
        options.Validate(fixedDt);
        _mu = (double[])saved.Mu.Clone(); _radii = (double[])saved.Radii.Clone();
        _originPosition = Read(saved.OriginPosition, 0); _originVelocity = Read(saved.OriginVelocity, 0);
        _state = (double[])saved.State.Clone(); _previous = (double[])saved.Previous.Clone();
        _dense = (double[])saved.Dense.Clone(); _end = saved.End; _begin = saved.Begin;
        _span = saved.Span; _step = saved.Step; _requested = saved.Requested;
        _contact = saved.Contact; _contactState = saved.ContactState is { } state ? (double[])state.Clone() : null;
        Accepted = saved.Accepted; Rejected = saved.Rejected;
        _dt = fixedDt; _epoch = epoch; _startTick = startTick; _options = options; _external = external;
        _externalContact = externalContact;
        _scratch = new double[length]; _candidate = new double[length]; _k = new double[7][];
        for (int i = 0; i < 7; i++) _k[i] = new double[length];
    }

    internal AdaptiveNBodySolver Clone() => Restore(Capture(), _dt, _epoch, _startTick, _options, _external, _externalContact);
    internal static AdaptiveNBodySolver Restore(Checkpoint state, double dt, double epoch,
        long startTick, NBodyWindowOptions options, ExternalNBodyGravity? external = null,
        ExternalNBodyContact? externalContact = null) =>
        new(state, dt, epoch, startTick, options, external, externalContact);

    internal void AdvanceTo(long tick)
    {
        long target = checked((tick - _startTick) * UnitsPerTick);
        if (target < _requested) throw new ArgumentOutOfRangeException(nameof(tick));
        int work = 0;
        while (_end < target && _contact is null)
        {
            if (++work > 65536) throw new InvalidOperationException("nbody-work-limit: request a smaller advance.");
            Step();
        }
        _requested = _contact is { } contact
            ? Math.Min(target, checked((long)Math.Ceiling(contact.Units / UnitsPerTick) * UnitsPerTick))
            : target;
    }

    internal double[] RootStateAt(double tick)
    {
        double units = (tick - _startTick) * UnitsPerTick;
        if (!double.IsFinite(units) || units < _begin || (units > _end && _contact is null))
            throw new ArgumentOutOfRangeException(nameof(tick), "Query lies outside the retained integration interval.");
        var local = new double[_state.Length];
        EvaluateLocal(units, local);
        Vec3d origin = OriginAt(_contact is { } contact ? Math.Min(units, contact.Units) : units);
        for (int i = 0; i < _mu.Length; i++)
        {
            Write(local, i * 6, Read(local, i * 6) + origin);
            Write(local, i * 6 + 3, Read(local, i * 6 + 3) + _originVelocity);
        }
        return local;
    }

    internal double[] SampleRootState(double tick)
    {
        double units = (tick - _startTick) * UnitsPerTick;
        if (units <= _end || _contact is not null) return RootStateAt(tick);
        var prediction = Clone();
        int work = 0;
        while (prediction._end < units && prediction._contact is null)
        {
            if (++work > 65536) throw new InvalidOperationException("nbody-work-limit: prediction exceeds the bounded work budget.");
            prediction.Step();
        }
        // Stop as soon as the fractional query is covered. Rounding it to
        // a whole tick first could discard the desired interval during a
        // tight encounter with several sub-tick accepted steps.
        return prediction.RootStateAt(tick);
    }

    private void EvaluateLocal(double units, double[] result)
    {
        if (_contact is { } contact && units >= contact.Units)
        {
            Array.Copy(_contactState!, result, result.Length); return;
        }
        if (units == _end) { Array.Copy(_state, result, result.Length); return; }
        double x = (units - _begin) / _span;
        double h = _span * (_dt / UnitsPerTick);
        for (int i = 0; i < result.Length; i++)
        {
            int d = i * 4;
            result[i] = _previous[i] + h * x * (_dense[d] + x * (_dense[d + 1] + x * (_dense[d + 2] + x * _dense[d + 3])));
        }
    }

    private Vec3d OriginAt(double units) => _originPosition + _originVelocity * (units * (_dt / UnitsPerTick));
    private double TimeAt(double units) => _epoch + (_startTick + units / UnitsPerTick) * _dt;
    internal static Vec3d Read(double[] values, int offset) => new(values[offset], values[offset + 1], values[offset + 2]);
    internal static void Write(double[] values, int offset, Vec3d value)
    { values[offset] = value.X; values[offset + 1] = value.Y; values[offset + 2] = value.Z; }
    private static void RequireFinite(double[] values)
    {
        foreach (double value in values)
            if (!double.IsFinite(value)) throw new ArgumentException("Nonfinite n-body state.");
    }
}
