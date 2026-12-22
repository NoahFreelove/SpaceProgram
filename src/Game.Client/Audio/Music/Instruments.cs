using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Client.Audio.Synth;

namespace Game.Client.Audio.Music;

/// <param name="Seconds">How long the note is held; the instrument adds its own ring.</param>
/// <param name="Velocity">Linear level.</param>
internal readonly record struct Note(double Hz, double Seconds, float Velocity, double Brightness, ulong Seed);

/// <summary>A sounding note. Adds itself to the buffers until <see cref="Done"/>.</summary>
internal abstract class NoteVoice(Note note)
{
    protected const int Step = 32;
    protected readonly Note Note = note;
    protected readonly int Held = Math.Max(1, Dsp.Frames(note.Seconds));
    protected int Time;
    internal bool Done { get; private protected set; }
    internal abstract void Render(Span<float> left, Span<float> right);

    /// <summary>Attack, sustain, release with rounded corners; ends the note when the release is over.</summary>
    protected float Swell(double attack, double release)
    {
        double t = (double)Time / Dsp.SampleRate, end = Note.Seconds, a = Math.Min(attack, Math.Max(.01, end));
        if (t >= end + release) { Done = true; return 0; }
        double level = t < a ? .5 - .5 * Math.Cos(Math.PI * t / a) : 1;
        if (t > end) { double r = 1 - (t - end) / release; level *= r * r * (3 - 2 * r); }
        return (float)level;
    }
}

internal static class Instruments
{
    private static readonly Dictionary<string, Func<Note, NoteVoice>> Makers = new(StringComparer.Ordinal)
    {
        ["piano"] = n => new Piano(n),
        ["strings"] = n => new Bowed(n, 5, .0045, 1.1, 1.6, 420, 3.2),
        ["pad"] = n => new Bowed(n, 4, .0035, 2.4, 3.5, 180, 1.4),
        ["horn"] = n => new Horn(n),
        ["reed"] = n => new Reed(n),
        ["glass"] = n => new Glass(n),
        ["pluck"] = n => new Pluck(n),
        ["bass"] = n => new Bass(n),
        ["pulse"] = n => new Pulse(n),
        ["drum"] = n => new Drum(n),
        ["drone"] = n => new Drone(n),
        ["choir"] = n => new Choir(n),
    };
    internal static readonly IReadOnlySet<string> Names = Makers.Keys.ToHashSet(StringComparer.Ordinal);
    internal static NoteVoice Play(string instrument, in Note note) => Makers[instrument](note);

    /// <summary>Felt-damped upright: stretched partials, each with a fast and a slow decay.</summary>
    private sealed class Piano : NoteVoice
    {
        private const int Partials = 9;
        private readonly double[] _re = new double[Partials * 2], _im = new double[Partials * 2], _cos = new double[Partials * 2], _sin = new double[Partials * 2];
        private readonly float[] _left = new float[Partials * 2], _right = new float[Partials * 2];
        private readonly int _count;
        private Filter _felt;
        private SplitMix64 _noise;
        private double _damper = 1;

        internal Piano(Note note) : base(note)
        {
            _noise = new(note.Seed); double b = 1.2e-4 * Math.Pow(note.Hz / 260, 1.4), ring = 10 * Math.Pow(260 / note.Hz, .55), slope = .42 + .38 * note.Brightness;
            for (int p = 1; p <= Partials; p++)
            {
                double hz = p * note.Hz * Math.Sqrt(1 + b * p * p); if (hz > 9000) break;
                // The hammer strikes at an eighth of the string and cannot excite partials with a node there.
                double level = Math.Pow(slope, p - 1) * Math.Abs(Math.Sin(Math.PI * p / 8.2)) * 1.6, phase = _noise.NextInRange(0, 2 * Math.PI);
                for (int s = 0; s < 2; s++)
                {
                    double detuned = hz * (1 + (s == 0 ? -1 : 1) * .00035), decay = (s == 0 ? .35 : 1) * ring / (1 + .55 * (p - 1)), radius = Math.Exp(-Math.Log(1000) / (decay * Dsp.SampleRate)), w = 2 * Math.PI * detuned / Dsp.SampleRate;
                    int k = _count++; _re[k] = Math.Cos(phase) * level * (s == 0 ? .6 : .4); _im[k] = Math.Sin(phase) * level * (s == 0 ? .6 : .4);
                    _cos[k] = Math.Cos(w) * radius; _sin[k] = Math.Sin(w) * radius;
                    double pan = .5 + .22 * Math.Sin(p * 2.1 + s) + .12 * (note.Hz - 300) / 600; pan = Math.Clamp(pan, .15, .85); _left[k] = (float)Math.Sqrt(1 - pan); _right[k] = (float)Math.Sqrt(pan);
                }
            }
            _felt.Set(FilterKind.Bandpass, Math.Min(900, 180 + note.Hz * .6), .7);
        }

        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int n = 0; n < left.Length; n++, Time++)
            {
                double l = 0, r = 0;
                for (int k = 0; k < _count; k++)
                {
                    double re = _re[k] * _cos[k] - _im[k] * _sin[k]; _im[k] = _re[k] * _sin[k] + _im[k] * _cos[k]; _re[k] = re;
                    l += _im[k] * _left[k]; r += _im[k] * _right[k];
                }
                if (Time > Held) _damper *= .99988;
                double t = (double)Time / Dsp.SampleRate, onset = t < .004 ? t / .004 : 1, thump = t < .08 ? _felt.Process(_noise.NextInRange(-1, 1)) * Math.Exp(-t * 90) * .5 : 0, gain = Note.Velocity * onset * _damper * .42;
                left[n] += (float)((l + thump) * gain); right[n] += (float)((r + thump) * gain);
            }
            if (Time > Dsp.Frames(14) || _damper < 1e-4) Done = true;
        }
    }

    /// <summary>A section of slightly disagreeing sawtooths behind a slow filter: strings when bright, pad when dark.</summary>
    private sealed class Bowed(Note note, int players, double spread, double attack, double release, double cutoff, double openness) : NoteVoice(note)
    {
        private readonly double[] _phase = Enumerable.Range(0, players).Select(i => new SplitMix64(note.Seed + (ulong)i).NextUnitDouble()).ToArray(), _step = new double[players];
        private readonly Wander[] _sway = Enumerable.Range(0, players).Select(i => new Wander(.7 + .35 * i, note.Seed * 31 + (ulong)i)).ToArray();
        private readonly double[] _detune = Enumerable.Range(0, players).Select(i => (i - (players - 1) / 2.0) / Math.Max(1, players - 1) * 2 * spread).ToArray();
        private Filter _left, _right, _left2, _right2;
        private float _level;

        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int at = 0; at < left.Length && !Done; at += Step)
            {
                int count = Math.Min(Step, left.Length - at); double t = (double)Time / Dsp.SampleRate; Time += count; float next = Swell(attack, release), slope = (next - _level) / count;
                double vibrato = Math.Sin(2 * Math.PI * 4.9 * t + Note.Seed % 7) * .0022 * Dsp.Smoothstep(.5, 1.8, t) * openness / 3;
                for (int p = 0; p < players; p++) _step[p] = Note.Hz * (1 + _detune[p] + vibrato * (p % 2 == 0 ? 1 : .6) + .0012 * _sway[p].At(Time)) / Dsp.SampleRate;
                double open = Math.Min(9000, cutoff + Note.Hz * openness * (.35 + 1.1 * Note.Brightness) * (.55 + .45 * next) * (1 + .12 * _sway[0].At(Time)));
                _left.Set(FilterKind.Lowpass, open, .6); _right.Set(FilterKind.Lowpass, open, .6); _left2.Set(FilterKind.Lowpass, open * 1.6, .6); _right2.Set(FilterKind.Lowpass, open * 1.6, .6);
                for (int n = 0; n < count; n++)
                {
                    double l = 0, r = 0; _level += slope;
                    for (int p = 0; p < players; p++)
                    {
                        double x = 2 * _phase[p] - 1 - SoundSynth.Blep(_phase[p], _step[p]); if ((_phase[p] += _step[p]) >= 1) _phase[p] -= 1;
                        double pan = players == 1 ? .5 : (double)p / (players - 1); l += x * (1 - .8 * pan); r += x * (.2 + .8 * pan);
                    }
                    double gain = _level * Note.Velocity * .16;
                    left[at + n] += (float)(_left2.Process(_left.Process(l)) * gain); right[at + n] += (float)(_right2.Process(_right.Process(r)) * gain);
                }
            }
        }
    }

    /// <summary>Soft brass: the harder it is blown, the further the harmonics open.</summary>
    private sealed class Horn(Note note) : NoteVoice(note)
    {
        private double _a = .13, _b = .62, _c = .37;
        private Filter _first, _second;
        private float _level;
        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int at = 0; at < left.Length && !Done; at += Step)
            {
                int count = Math.Min(Step, left.Length - at); double t = (double)Time / Dsp.SampleRate; Time += count; float next = Swell(.13, .55), slope = (next - _level) / count;
                // Players start a hair flat and settle; vibrato only arrives on held notes.
                double hz = Note.Hz * (1 - .012 * Math.Exp(-t * 22) + .0025 * Math.Sin(2 * Math.PI * 5.1 * t) * Dsp.Smoothstep(.6, 1.4, t)), step = hz / Dsp.SampleRate;
                double open = Note.Hz * (1.1 + (2.2 + 4.5 * Note.Brightness) * next * (.75 + .25 * Math.Exp(-t * 3))); _first.Set(FilterKind.Lowpass, Math.Min(7000, open), .8); _second.Set(FilterKind.Lowpass, Math.Min(8000, open * 1.7), .6);
                for (int n = 0; n < count; n++)
                {
                    _level += slope; double x = Saw(ref _a, step) + .8 * Saw(ref _b, step * 1.0021) + .8 * Saw(ref _c, step * .9977);
                    float y = (float)(Math.Tanh(_second.Process(_first.Process(x)) * .55) * _level * Note.Velocity * .34); left[at + n] += y; right[at + n] += y;
                }
            }
        }
        private static double Saw(ref double phase, double step) { double x = 2 * phase - 1 - SoundSynth.Blep(phase, step); if ((phase += step) >= 1) phase -= 1; return x; }
    }

    /// <summary>A woody single reed, odd harmonics and a little air: the dry humour of the ensemble.</summary>
    private sealed class Reed(Note note) : NoteVoice(note)
    {
        private double _phase;
        private float _level;
        private SplitMix64 _noise = new(note.Seed);
        private Filter _bore, _air;
        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int at = 0; at < left.Length && !Done; at += Step)
            {
                int count = Math.Min(Step, left.Length - at); double t = (double)Time / Dsp.SampleRate; Time += count; float next = Swell(.035, .12), slope = (next - _level) / count;
                double step = Note.Hz * (1 - .01 * Math.Exp(-t * 35) + .002 * Math.Sin(2 * Math.PI * 5.4 * t) * Dsp.Smoothstep(.35, .9, t)) / Dsp.SampleRate;
                _bore.Set(FilterKind.Lowpass, Note.Hz * (2.2 + 3.5 * Note.Brightness * next), .9); _air.Set(FilterKind.Bandpass, Math.Min(6000, Note.Hz * 4), .8);
                for (int n = 0; n < count; n++)
                {
                    _level += slope; double x = (_phase < .5 ? 1 : -1) + SoundSynth.Blep(_phase, step) - SoundSynth.Blep((_phase + .5) % 1, step); if ((_phase += step) >= 1) _phase -= 1;
                    float y = (float)((_bore.Process(x) * .3 + _air.Process(_noise.NextInRange(-1, 1)) * .045) * _level * Note.Velocity); left[at + n] += y; right[at + n] += y;
                }
            }
        }
    }

    /// <summary>Struck glass: two inharmonic FM pairs with long, uneven rings.</summary>
    private sealed class Glass(Note note) : NoteVoice(note)
    {
        private readonly double _ring = 5.5 * Math.Pow(500 / note.Hz, .35);
        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int n = 0; n < left.Length; n++, Time++)
            {
                double t = (double)Time / Dsp.SampleRate, w = 2 * Math.PI * Note.Hz * t, onset = Math.Min(1, t / .003), index = (.5 + 1.3 * Note.Brightness) * Math.Exp(-t * 5);
                double body = Math.Sin(w + index * Math.Sin(w * 3.51)) * Math.Exp(-6.9 * t / _ring), shimmer = Math.Sin(w * 2.0032 + .4 * index * Math.Sin(w * 5.4)) * Math.Exp(-6.9 * t / (_ring * .55)) * .28, beat = .06 * Math.Sin(2 * Math.PI * .8 * t);
                double gain = onset * Note.Velocity * .3; left[n] += (float)((body * (1 + beat) + shimmer) * gain); right[n] += (float)((body * (1 - beat) + shimmer * .7) * gain);
            }
            if ((double)Time / Dsp.SampleRate > _ring) Done = true;
        }
    }

    private sealed class Pluck : NoteVoice
    {
        private readonly float[] _string;
        private Filter _body;
        internal Pluck(Note note) : base(note)
        {
            double decay = Math.Clamp(1.9 * Math.Pow(300 / note.Hz, .5), .5, 3); _string = new float[Dsp.Frames(Math.Min(decay, note.Seconds + .5))];
            var random = new SplitMix64(note.Seed); SoundSynth.Pluck(_string, note.Hz, decay, ref random, note.Brightness);
            for (int i = 0, fade = Math.Min(_string.Length, 2400); i < fade; i++) _string[^(i + 1)] *= i / (float)fade;
            _body.Set(FilterKind.Bell, 240, 1.2, 5);
        }
        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int n = 0; n < left.Length && Time < _string.Length; n++, Time++) { float y = (float)_body.Process(_string[Time]) * Note.Velocity * .75f; left[n] += y; right[n] += y; }
            if (Time >= _string.Length) Done = true;
        }
    }

    private sealed class Bass(Note note) : NoteVoice(note)
    {
        private double _phase;
        private float _level;
        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int at = 0; at < left.Length && !Done; at += Step)
            {
                int count = Math.Min(Step, left.Length - at); Time += count; float next = Swell(.09, .7), slope = (next - _level) / count; double step = Note.Hz / Dsp.SampleRate, second = .22 + .3 * Note.Brightness;
                for (int n = 0; n < count; n++)
                {
                    _level += slope; double w = 2 * Math.PI * _phase; if ((_phase += step) >= 1) _phase -= 1;
                    float y = (float)(Math.Tanh(1.3 * (Math.Sin(w) + second * Math.Sin(2 * w) + second * .35 * Math.Sin(3 * w))) * _level * Note.Velocity * .4); left[at + n] += y; right[at + n] += y;
                }
            }
        }
    }

    /// <summary>Short filtered blip, the clockwork of the ascent.</summary>
    private sealed class Pulse(Note note) : NoteVoice(note)
    {
        private double _phase;
        private Filter _tone;
        internal override void Render(Span<float> left, Span<float> right)
        {
            double step = Note.Hz / Dsp.SampleRate;
            for (int n = 0; n < left.Length; n++, Time++)
            {
                double t = (double)Time / Dsp.SampleRate; if (Time % 16 == 0) _tone.Set(FilterKind.Lowpass, Note.Hz * 1.2 + (900 + 3600 * Note.Brightness) * Math.Exp(-t * 16), 1.1);
                double x = 4 * Math.Abs(_phase - .5) - 1 + .35 * ((_phase < .5 ? 1 : -1) + SoundSynth.Blep(_phase, step) - SoundSynth.Blep((_phase + .5) % 1, step)); if ((_phase += step) >= 1) _phase -= 1;
                float y = (float)(_tone.Process(x) * Math.Min(1, t / .003) * Math.Exp(-t * 9) * Note.Velocity * .4); left[n] += y; right[n] += y;
            }
            if (Time > Dsp.SampleRate) Done = true;
        }
    }

    /// <summary>Large soft drum, felt more than heard.</summary>
    private sealed class Drum(Note note) : NoteVoice(note)
    {
        private double _phase;
        private Filter _skin;
        private SplitMix64 _noise = new(note.Seed);
        internal override void Render(Span<float> left, Span<float> right)
        {
            if (Time == 0) _skin.Set(FilterKind.Lowpass, 260 + 900 * Note.Brightness, .7);
            for (int n = 0; n < left.Length; n++, Time++)
            {
                double t = (double)Time / Dsp.SampleRate; _phase += Note.Hz * (1 + 1.1 * Math.Exp(-t * 34)) / Dsp.SampleRate;
                double body = Math.Sin(2 * Math.PI * _phase) * Math.Exp(-t * 6.5) + .3 * Math.Sin(2 * Math.PI * _phase * 1.59) * Math.Exp(-t * 13), hit = _skin.Process(_noise.NextInRange(-1, 1)) * Math.Exp(-t * 38);
                float y = (float)(Math.Tanh(1.4 * (body + hit)) * Math.Min(1, t / .0015) * Note.Velocity * .6); left[n] += y; right[n] += y;
            }
            if (Time > Dsp.Frames(1.6)) Done = true;
        }
    }

    /// <summary>Something very large, a long way off: low sines that beat against each other.</summary>
    private sealed class Drone(Note note) : NoteVoice(note)
    {
        private static readonly double[] Ratios = [1, 1.0043, 1.4983, 2.0061, 2.9925, .5];
        private readonly double[] _phase = new double[6];
        private readonly Wander[] _swell = Enumerable.Range(0, 6).Select(i => new Wander(.07 + .03 * i, note.Seed + (ulong)i * 17)).ToArray();
        private float _level;
        internal override void Render(Span<float> left, Span<float> right)
        {
            Span<double> gain = stackalloc double[6];
            for (int at = 0; at < left.Length && !Done; at += Step)
            {
                int count = Math.Min(Step, left.Length - at); Time += count; float next = Swell(5, 6), slope = (next - _level) / count;
                for (int i = 0; i < 6; i++) gain[i] = (.55 + .45 * _swell[i].At(Time)) * (i is 0 or 1 ? .5 : i == 5 ? .45 : .2 * Note.Brightness + .06);
                for (int n = 0; n < count; n++)
                {
                    _level += slope; double l = 0, r = 0;
                    for (int i = 0; i < 6; i++) { double x = Math.Sin(2 * Math.PI * _phase[i]) * gain[i]; if ((_phase[i] += Note.Hz * Ratios[i] / Dsp.SampleRate) >= 1) _phase[i] -= 1; l += x * (i % 2 == 0 ? 1 : .55); r += x * (i % 2 == 0 ? .55 : 1); }
                    left[at + n] += (float)(Math.Tanh(1.8 * l) * _level * Note.Velocity * .4); right[at + n] += (float)(Math.Tanh(1.8 * r) * _level * Note.Velocity * .4);
                }
            }
        }
    }

    /// <summary>Wordless voices: a buzz through two vowel resonances that slowly change.</summary>
    private sealed class Choir(Note note) : NoteVoice(note)
    {
        private readonly double[] _phase = [.1, .43, .77];
        private readonly Wander _vowel = new(.15, note.Seed), _sway = new(.9, note.Seed ^ 3);
        private Filter _low1, _high1, _low2, _high2, _soft1, _soft2;
        private float _level;
        internal override void Render(Span<float> left, Span<float> right)
        {
            for (int at = 0; at < left.Length && !Done; at += Step)
            {
                int count = Math.Min(Step, left.Length - at); Time += count; float next = Swell(2.2, 3), slope = (next - _level) / count;
                double open = .5 + .5 * _vowel.At(Time), first = 360 + 330 * open, second = 820 + 420 * open;
                _low1.Set(FilterKind.Bandpass, first, 3); _low2.Set(FilterKind.Bandpass, first * 1.03, 3); _high1.Set(FilterKind.Bandpass, second, 5); _high2.Set(FilterKind.Bandpass, second * .97, 5); _soft1.Set(FilterKind.Lowpass, 2600); _soft2.Set(FilterKind.Lowpass, 2600);
                double step = Note.Hz * (1 + .003 * _sway.At(Time)) / Dsp.SampleRate;
                for (int n = 0; n < count; n++)
                {
                    _level += slope; double l = 0, r = 0;
                    for (int i = 0; i < 3; i++) { double s = step * (1 + (i - 1) * .0055), x = 2 * _phase[i] - 1 - SoundSynth.Blep(_phase[i], s); if ((_phase[i] += s) >= 1) _phase[i] -= 1; l += x * (1 - .35 * i); r += x * (.3 + .35 * i); }
                    double gain = _level * Note.Velocity * .5;
                    left[at + n] += (float)(_soft1.Process(_low1.Process(l) + .6 * _high1.Process(l)) * gain); right[at + n] += (float)(_soft2.Process(_low2.Process(r) + .6 * _high2.Process(r)) * gain);
                }
            }
        }
    }
}
