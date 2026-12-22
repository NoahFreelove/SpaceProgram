using System;
using System.Collections.Generic;
using Engine.Core;

namespace Game.Client.Audio.Synth;

internal static class Dsp
{
    /// <summary>The one rate everything is generated and mixed at.</summary>
    internal const int SampleRate = 48000;
    internal static double Gain(double decibels) => Math.Pow(10, decibels / 20);
    internal static double Decibels(double gain) => 20 * Math.Log10(Math.Max(gain, 1e-9));
    internal static int Frames(double seconds) => (int)Math.Round(seconds * SampleRate);
    /// <summary>Per-step factor of a one-pole approach that covers 63% in <paramref name="seconds"/>.</summary>
    internal static float Approach(double seconds, int stepFrames) => seconds <= 0 ? 1 : (float)(1 - Math.Exp(-stepFrames / (seconds * SampleRate)));
    internal static double Smoothstep(double from, double to, double x) { x = Math.Clamp((x - from) / (to - from), 0, 1); return x * x * (3 - 2 * x); }
    internal static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>Cubic Hermite read between b (t = 0) and c (t = 1).</summary>
    internal static float Hermite(float a, float b, float c, float d, float t)
    {
        float c1 = .5f * (c - a), c2 = a - 2.5f * b + 2 * c - .5f * d, c3 = .5f * (d - a) + 1.5f * (b - c);
        return ((c3 * t + c2) * t + c1) * t + b;
    }

    /// <summary>Resamples one interleaved clip to <see cref="SampleRate"/>.</summary>
    internal static float[] Resample(float[] source, int channels, int rate)
    {
        if (rate == SampleRate) return source;
        int frames = source.Length / channels, output = (int)((long)frames * SampleRate / rate); var result = new float[output * channels];
        for (int c = 0; c < channels; c++)
            for (int i = 0; i < output; i++)
            {
                double position = (double)i * rate / SampleRate; int at = (int)position;
                float Read(int k) => source[Math.Clamp(k, 0, frames - 1) * channels + c];
                result[i * channels + c] = Hermite(Read(at - 1), Read(at), Read(at + 1), Read(at + 2), (float)(position - at));
            }
        return result;
    }
}

internal enum FilterKind { Lowpass, Highpass, Bandpass, Notch, Bell, LowShelf, HighShelf }

/// <summary>Two-pole state-variable filter (Simper's trapezoidal form): stays stable and
/// click-free when its cutoff is swept, which a direct-form biquad does not.</summary>
internal struct Filter
{
    private double _a1, _a2, _a3, _m0, _m1, _m2, _s1, _s2;

    internal void Set(FilterKind kind, double hz, double q = .7071, double gainDb = 0)
    {
        double g = Math.Tan(Math.PI * Math.Clamp(hz, 1, Dsp.SampleRate * .49) / Dsp.SampleRate), k = 1 / q, a = Math.Pow(10, gainDb / 40);
        switch (kind)
        {
            case FilterKind.Bell: k = 1 / (q * a); break;
            case FilterKind.LowShelf: g /= Math.Sqrt(a); break;
            case FilterKind.HighShelf: g *= Math.Sqrt(a); break;
        }
        _a1 = 1 / (1 + g * (g + k)); _a2 = g * _a1; _a3 = g * _a2;
        (_m0, _m1, _m2) = kind switch
        {
            FilterKind.Lowpass => (0, 0, 1), FilterKind.Highpass => (1, -k, -1), FilterKind.Bandpass => (0, k, 0),
            FilterKind.Notch => (1, -k, 0), FilterKind.Bell => (1, k * (a * a - 1), 0),
            FilterKind.LowShelf => (1, k * (a - 1), a * a - 1), _ => (a * a, k * (1 - a) * a, 1 - a * a),
        };
    }

    internal double Process(double x)
    {
        double v3 = x - _s2, v1 = _a1 * _s1 + _a2 * v3, v2 = _s2 + _a2 * _s1 + _a3 * v3;
        _s1 = 2 * v1 - _s1; _s2 = 2 * v2 - _s2;
        return _m0 * x + _m1 * v1 + _m2 * v2;
    }
}

/// <summary>Slow random movement in about [-1, 1], built from sinusoids so it can be made to
/// repeat exactly over a loop.</summary>
internal sealed class Wander
{
    private const int Terms = 7;
    private readonly double[] _step = new double[Terms], _phase = new double[Terms];

    /// <param name="loopFrames">Period to repeat over, or 0 for free running.</param>
    internal Wander(double hz, ulong seed, int loopFrames = 0)
    {
        var random = new SplitMix64(seed);
        for (int i = 0; i < Terms; i++)
        {
            double f = hz * random.NextInRange(.35, 1.65);
            if (loopFrames > 0) f = Math.Max(1, Math.Round(f * loopFrames / Dsp.SampleRate)) * Dsp.SampleRate / loopFrames;
            _step[i] = 2 * Math.PI * f / Dsp.SampleRate; _phase[i] = random.NextInRange(0, 2 * Math.PI);
        }
    }
    internal double At(long frame)
    {
        double sum = 0;
        for (int i = 0; i < Terms; i++) sum += Math.Sin(_phase[i] + _step[i] * frame);
        return Math.Clamp(sum / 2.9, -1, 1);
    }
}

/// <summary>Eight-line feedback delay network with diffused input. Adds only the wet signal.</summary>
internal sealed class Reverb
{
    private const int Lines = 8;
    private static readonly int[] Lengths = [1433, 1601, 1867, 2053, 2251, 2399, 2617, 2797];
    private static readonly int[] Diffusers = [142, 107, 379, 277];
    private readonly float[][] _lines = new float[Lines][], _diffuse = new float[8][];
    private readonly int[] _at = new int[Lines], _diffuseAt = new int[8];
    private readonly double[] _feedback = new double[Lines], _damp = new double[Lines];
    private readonly float[] _preLeft, _preRight;
    private readonly double _damping, _modulation;
    private Filter _lowCutLeft, _lowCutRight;
    private int _pre;
    private long _time;

    /// <param name="seconds">Time to decay by 60 dB.</param>
    /// <param name="dampHz">Highs above this die away faster.</param>
    /// <param name="modulation">Slow delay movement in samples; hides ringing on sustained music.</param>
    internal Reverb(double seconds, double dampHz = 5000, double size = 1, double preDelay = .012, double lowCutHz = 90, double modulation = 0)
    {
        for (int i = 0; i < Lines; i++)
        {
            int length = Math.Max(8, (int)(Lengths[i] * size)); _lines[i] = new float[length + 32];
            _feedback[i] = Math.Pow(10, -3.0 * length / (seconds * Dsp.SampleRate));
        }
        for (int i = 0; i < 8; i++) _diffuse[i] = new float[Diffusers[i % 4] + (i >= 4 ? 13 : 0)];
        _damping = 1 - Math.Exp(-2 * Math.PI * dampHz / Dsp.SampleRate); _modulation = modulation;
        int pre = Math.Max(1, Dsp.Frames(preDelay)); _preLeft = new float[pre]; _preRight = new float[pre];
        _lowCutLeft.Set(FilterKind.Highpass, lowCutHz); _lowCutRight.Set(FilterKind.Highpass, lowCutHz);
    }

    private double Diffuse(int stage, double x)
    {
        var line = _diffuse[stage]; ref int at = ref _diffuseAt[stage];
        double delayed = line[at], y = delayed - .62 * x; line[at] = (float)(x + .62 * y);
        if (++at == line.Length) at = 0;
        return y;
    }

    internal void Process(ReadOnlySpan<float> inLeft, ReadOnlySpan<float> inRight, Span<float> outLeft, Span<float> outRight, float wet = 1)
    {
        Span<double> read = stackalloc double[Lines];
        for (int n = 0; n < inLeft.Length; n++)
        {
            // The bias keeps the network out of denormal arithmetic during long silences.
            double left = _preLeft[_pre] + 1e-15, right = _preRight[_pre] + 1e-15;
            _preLeft[_pre] = inLeft[n]; _preRight[_pre] = inRight[n]; if (++_pre == _preLeft.Length) _pre = 0;
            left = _lowCutLeft.Process(left); right = _lowCutRight.Process(right);
            for (int s = 0; s < 4; s++) { left = Diffuse(s, left); right = Diffuse(s + 4, right); }
            double sum = 0;
            for (int i = 0; i < Lines; i++)
            {
                var line = _lines[i]; int length = line.Length - 32; double offset = length;
                if (_modulation > 0 && i < 4) offset += _modulation * Math.Sin(2 * Math.PI * _time * (.31 + .17 * i) / Dsp.SampleRate);
                double position = _at[i] - offset; if (position < 0) position += line.Length;
                int whole = (int)position; float t = (float)(position - whole), a = line[whole], b = line[whole + 1 == line.Length ? 0 : whole + 1];
                _damp[i] += _damping * (a + (b - a) * t - _damp[i]); read[i] = _damp[i] * _feedback[i]; sum += read[i];
            }
            sum *= 2.0 / Lines;
            for (int i = 0; i < Lines; i++)
            {
                _lines[i][_at[i]] = (float)(read[i] - sum + (i % 2 == 0 ? left : right) * .5);
                if (++_at[i] == _lines[i].Length) _at[i] = 0;
            }
            outLeft[n] += wet * (float)(read[0] - read[2] + read[4] - read[6]); outRight[n] += wet * (float)(read[1] - read[3] + read[5] - read[7]);
            _time++;
        }
    }
}

/// <summary>Stereo-linked look-ahead peak limiter: the output never exceeds the ceiling.</summary>
internal sealed class Limiter(double ceiling, double lookAhead = .005, double release = .18)
{
    private readonly int _window = Dsp.Frames(lookAhead);
    private readonly float[] _left = new float[Dsp.Frames(lookAhead)], _right = new float[Dsp.Frames(lookAhead)], _smooth = Filled(Dsp.Frames(lookAhead));
    private readonly (long At, float Gain)[] _minima = new (long, float)[Dsp.Frames(lookAhead) + 2];
    private readonly float _release = Dsp.Approach(release, 1), _ceiling = (float)ceiling;
    private int _head, _count, _at;
    private long _time;
    private float _envelope = 1;
    private double _sum = Dsp.Frames(lookAhead);

    /// <summary>Gain applied to the most recent sample; 1 means the limiter is idle.</summary>
    internal float CurrentGain { get; private set; } = 1;
    private static float[] Filled(int n) { var a = new float[n]; Array.Fill(a, 1f); return a; }

    internal void Process(Span<float> left, Span<float> right)
    {
        for (int n = 0; n < left.Length; n++)
        {
            float l = left[n], r = right[n], peak = Math.Max(Math.Abs(l), Math.Abs(r)), wanted = peak > _ceiling ? _ceiling / peak : 1;
            // Sliding minimum over the look-ahead (monotonic queue), then a box average of the
            // same length: the averaged gain has fully arrived when the peak leaves the delay.
            while (_count > 0 && _minima[(_head + _count - 1) % _minima.Length].Gain >= wanted) _count--;
            _minima[(_head + _count++) % _minima.Length] = (_time, wanted);
            if (_minima[_head].At < _time - _window) { _head = (_head + 1) % _minima.Length; _count--; }
            float floor = _minima[_head].Gain;
            _envelope = floor < _envelope ? floor : _envelope + (floor - _envelope) * _release;
            _sum += _envelope - _smooth[_at]; _smooth[_at] = _envelope;
            CurrentGain = Math.Min(1, (float)(_sum / _window));
            left[n] = Math.Clamp(_left[_at] * CurrentGain, -_ceiling, _ceiling); right[n] = Math.Clamp(_right[_at] * CurrentGain, -_ceiling, _ceiling);
            _left[_at] = l; _right[_at] = r;
            if (++_at == _window) { _at = 0; _sum = 0; foreach (float s in _smooth) _sum += s; }
            _time++;
        }
    }
}

/// <summary>Loudness in LUFS with the ITU-R BS.1770 K-weighting.</summary>
internal static class Loudness
{
    /// <summary>Mean loudness of a loop, or the loudest 400 ms of anything else. Ungated.</summary>
    internal static double Measure(float[] samples, int channels, bool wholeClip)
    {
        int frames = samples.Length / channels, hop = Dsp.SampleRate / 10; var energy = new double[Math.Max(1, (frames + hop - 1) / hop)];
        for (int c = 0; c < channels; c++)
        {
            var shelf = new Filter(); shelf.Set(FilterKind.HighShelf, 1681.97, .7071, 4);
            var cut = new Filter(); cut.Set(FilterKind.Highpass, 38.1, .5);
            for (int i = 0; i < frames; i++) { double x = cut.Process(shelf.Process(samples[i * channels + c])); energy[i / hop] += x * x; }
        }
        // A mono clip is heard from both speakers.
        double scale = channels == 1 ? 2 : 1, best = 0;
        if (wholeClip) { foreach (double e in energy) best += e; best *= scale / frames; }
        else
            for (int i = 0; i < energy.Length; i++)
            {
                double sum = 0; for (int k = i; k < Math.Min(i + 4, energy.Length); k++) sum += energy[k];
                best = Math.Max(best, sum * scale / (4 * hop));
            }
        return -.691 + 10 * Math.Log10(Math.Max(best, 1e-12));
    }
}
