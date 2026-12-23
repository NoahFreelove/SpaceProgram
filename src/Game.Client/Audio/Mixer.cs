using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Game.Client.Audio.Synth;

namespace Game.Client.Audio;

/// <summary>Volume groups. <see cref="Flight"/> is everything in the world; it fades with pause and time warp.</summary>
internal enum Bus { Flight, Ui, Voice, Music }

/// <summary>
/// One playing clip. The game thread writes the public targets at any time; the audio thread
/// glides towards them, so no change can click.
/// </summary>
internal sealed class Voice(SoundClip clip, Bus bus, float gain = 1, double delaySeconds = 0)
{
    private const int Step = 64;
    internal volatile float Gain = gain, Pan, Rate = 1, Cutoff = 20000, Send;
    /// <summary>Time constants for getting louder and quieter.</summary>
    internal float Rise = .06f, Fall = .12f;
    private volatile bool _release;
    /// <summary>Which flight a world sound belongs to; see <see cref="Mixer.EndFlight"/>.</summary>
    internal int Flight { get; set; }
    private int _delay = Dsp.Frames(delaySeconds);
    private double _position;
    private float _gain, _pan, _rate, _cutoff, _send;
    private bool _started;
    private Filter _left, _right;

    internal Bus Bus => bus;
    internal SoundClip Clip => clip;
    internal bool Finished { get; private set; }
    /// <summary>Fades out and ends.</summary>
    internal void Release() => _release = true;

    /// <summary>Adds this voice to the dry and reverb-send buffers. Audio thread only.</summary>
    internal void Render(Span<float> left, Span<float> right, Span<float> sendLeft, Span<float> sendRight)
    {
        if (Finished) return;
        // Whatever has not begun is not missed.
        if (_release && !_started) { Finished = true; return; }
        int begin = 0;
        if (_delay > 0) { begin = Math.Min(_delay, left.Length); _delay -= begin; if (begin == left.Length) return; }
        if (!_started)
        {
            // Loops fade in from silence; one-shots must keep their attack.
            _gain = clip.Loop ? 0 : Gain; _pan = Pan; _rate = Rate; _cutoff = Cutoff; _send = Send; _started = true;
            if (clip.Loop) _position = 0;
        }
        for (int at = begin; at < left.Length; at += Step)
        {
            int count = Math.Min(Step, left.Length - at); float target = _release ? 0 : Gain;
            float before = _gain, sendBefore = _send, panBefore = _pan;
            _gain += (target - _gain) * Dsp.Approach(target > _gain ? Rise : _release ? Math.Min(Fall, .08f) : Fall, count);
            _send += (Send - _send) * Dsp.Approach(.1, count); _pan += (Pan - _pan) * Dsp.Approach(.05, count);
            _rate += (Rate - _rate) * Dsp.Approach(.08, count); _cutoff *= (float)Math.Pow(Cutoff / _cutoff, Dsp.Approach(.06, count));
            if (_gain < 2e-5f && target == 0) { _gain = 0; if (_release) { Finished = true; return; } if (clip.Loop && before < 2e-5f) continue; }
            _left.Set(FilterKind.Lowpass, _cutoff); if (clip.Channels == 2) _right.Set(FilterKind.Lowpass, _cutoff);
            if (!Mix(left.Slice(at, count), right.Slice(at, count), sendLeft.Slice(at, count), sendRight.Slice(at, count), before, sendBefore, panBefore)) { Finished = true; return; }
        }
    }

    private bool Mix(Span<float> left, Span<float> right, Span<float> sendLeft, Span<float> sendRight, float gain, float send, float pan)
    {
        var samples = clip.Samples; int frames = clip.Frames, channels = clip.Channels; float per = 1f / left.Length;
        float gainStep = (_gain - gain) * per, sendStep = (_send - send) * per;
        var (panLeft, panRight) = Gains(pan); var (endLeft, endRight) = Gains(_pan); float leftStep = (endLeft - panLeft) * per, rightStep = (endRight - panRight) * per;
        for (int n = 0; n < left.Length; n++)
        {
            int whole = (int)_position; float t = (float)(_position - whole);
            if (!clip.Loop && whole >= frames) return false;
            float l = Read(samples, frames, channels, whole, 0, t), r = channels == 2 ? Read(samples, frames, channels, whole, 1, t) : 0;
            l = (float)_left.Process(l); r = channels == 2 ? (float)_right.Process(r) : l;
            gain += gainStep; send += sendStep; panLeft += leftStep; panRight += rightStep;
            l *= gain * panLeft; r *= gain * panRight;
            left[n] += l; right[n] += r; sendLeft[n] += l * send; sendRight[n] += r * send;
            _position += _rate; if (clip.Loop && _position >= frames) _position -= frames;
        }
        return true;
        static (float, float) Gains(float pan) { float a = (Math.Clamp(pan, -1, 1) + 1) * MathF.PI / 4; return (MathF.Cos(a) * 1.41421f, MathF.Sin(a) * 1.41421f); }
    }

    private float Read(short[] samples, int frames, int channels, int at, int channel, float t)
    {
        const float scale = 1 / 32767f;
        if (t == 0) return samples[at * channels + channel] * scale;
        int a = at - 1, c = at + 1, d = at + 2;
        if (clip.Loop) { if (a < 0) a += frames; if (c >= frames) c -= frames; if (d >= frames) d -= frames; }
        float At(int i) => i < 0 || i >= frames ? 0 : samples[i * channels + channel];
        return Dsp.Hermite(At(a), At(at), At(c), At(d), t) * scale;
    }
}

/// <summary>Something that adds its own audio, such as the score.</summary>
internal interface IStreamSource { void Render(Span<float> left, Span<float> right); }

/// <summary>
/// The whole mix in software: voices to buses, ducking, room, limiter. The device only ever
/// receives the finished stereo signal, so an offline render is bit-for-bit what is played.
/// </summary>
internal sealed class Mixer(IStreamSource? music = null)
{
    internal const int MaxBlock = 1024;
    private readonly ConcurrentQueue<Voice> _incoming = new();
    private readonly List<Voice> _voices = [];
    private readonly float[][] _left = Buffers(), _right = Buffers();
    private readonly float[] _sendLeft = new float[MaxBlock], _sendRight = new float[MaxBlock], _outLeft = new float[MaxBlock], _outRight = new float[MaxBlock];
    private readonly float[] _busGain = new float[4];
    private readonly Reverb _outdoors = new(1.9, 2600, 1.6, .045, 60);
    private readonly Limiter _limiter = new(Dsp.Gain(-1));
    private float _master, _musicDuck = 1, _flightDuck = 1;
    private double _flightEnergy, _voiceEnergy, _voiceHold;
    private static float[][] Buffers() { var b = new float[4][]; for (int i = 0; i < 4; i++) b[i] = new float[MaxBlock]; return b; }

    /// <summary>Slider gains, indexed by <see cref="Bus"/>; written by the game thread.</summary>
    internal float[] Volume { get; } = [1, 1, 1, 1];
    internal volatile float Master = 1;
    /// <summary>Extra level of the world sounds: 0 while paused or in non-physical warp.</summary>
    internal volatile float FlightLevel = 1;
    /// <summary>Holds world sounds in place once they have faded, so a pause resumes where it stopped.</summary>
    internal volatile bool FlightFrozen;
    internal float LimiterGain => _limiter.CurrentGain;
    internal int VoiceCount => _voices.Count;

    private volatile int _flights;
    internal void Add(Voice voice) { voice.Flight = _flights; _incoming.Enqueue(voice); }
    /// <summary>Everything in the world that sounds now, or is still on its way through the air, ends. What is added later stays.</summary>
    internal void EndFlight() => _flights++;
    /// <summary>Forgets every voice, for a fresh start. Only while nothing renders.</summary>
    internal void Clear() { _voices.Clear(); _incoming.Clear(); }

    /// <summary>Mixes the next block. Audio thread, or the offline renderer.</summary>
    internal void Render(Span<float> left, Span<float> right)
    {
        for (int at = 0; at < left.Length; at += MaxBlock) { int n = Math.Min(MaxBlock, left.Length - at); Block(left.Slice(at, n), right.Slice(at, n)); }
    }

    private void Block(Span<float> outLeft, Span<float> outRight)
    {
        int n = outLeft.Length; double seconds = (double)n / Dsp.SampleRate;
        while (_incoming.TryDequeue(out var voice)) _voices.Add(voice);
        for (int b = 0; b < 4; b++) { _left[b].AsSpan(0, n).Clear(); _right[b].AsSpan(0, n).Clear(); }
        Span<float> sendLeft = _sendLeft.AsSpan(0, n), sendRight = _sendRight.AsSpan(0, n); sendLeft.Clear(); sendRight.Clear();
        bool frozen = FlightFrozen && _busGain[0] < 1e-4f;
        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            var voice = _voices[i]; int b = (int)voice.Bus;
            if (voice.Bus == Bus.Flight && voice.Flight != _flights)
            {
                // Held back by a pause it has already faded, and would come back only to fade again.
                if (_busGain[0] < 1e-4f) { _voices[i] = _voices[^1]; _voices.RemoveAt(_voices.Count - 1); continue; }
                voice.Release();
            }
            if (frozen && voice.Bus == Bus.Flight) continue;
            voice.Render(_left[b].AsSpan(0, n), _right[b].AsSpan(0, n), sendLeft, sendRight);
            if (voice.Finished) { _voices[i] = _voices[^1]; _voices.RemoveAt(_voices.Count - 1); }
        }
        _outdoors.Process(sendLeft, sendRight, _left[0].AsSpan(0, n), _right[0].AsSpan(0, n));
        music?.Render(_left[3].AsSpan(0, n), _right[3].AsSpan(0, n));
        Duck(n, seconds);
        outLeft.Clear(); outRight.Clear();
        for (int b = 0; b < 4; b++)
        {
            float target = Volume[b] * (b == 0 ? FlightLevel * _flightDuck : b == 3 ? _musicDuck : 1), from = _busGain[b];
            float to = from + (target - from) * Dsp.Approach(b == 0 ? .12 : .05, n), step = (to - from) / n; _busGain[b] = to;
            float[] l = _left[b], r = _right[b];
            for (int i = 0; i < n; i++) { from += step; outLeft[i] += l[i] * from; outRight[i] += r[i] * from; }
        }
        float end = _master + (Master - _master) * Dsp.Approach(.05, n), masterStep = (end - _master) / n;
        for (int i = 0; i < n; i++) { _master += masterStep; outLeft[i] *= _master; outRight[i] *= _master; }
        _master = end;
        _limiter.Process(outLeft, outRight);
    }

    /// <summary>The score steps back for loud engines and for speech; engines step back a little for speech.</summary>
    private void Duck(int n, double seconds)
    {
        static double Energy(float[] l, float[] r, int n) { double e = 0; for (int i = 0; i < n; i++) e += l[i] * l[i] + r[i] * r[i]; return e / (2 * n); }
        _flightEnergy += (Energy(_left[0], _right[0], n) * FlightLevel - _flightEnergy) * Dsp.Approach(.35, n);
        _voiceEnergy += (Energy(_left[2], _right[2], n) - _voiceEnergy) * Dsp.Approach(.04, n);
        _voiceHold = _voiceEnergy > 1e-5 ? .55 : Math.Max(0, _voiceHold - seconds);
        double loud = 10 * Math.Log10(_flightEnergy + 1e-9), music = -Math.Clamp((loud + 32) * .4, 0, 7) - (_voiceHold > 0 ? 6 : 0), flight = _voiceHold > 0 ? -5 : 0;
        float wanted = (float)Dsp.Gain(music), world = (float)Dsp.Gain(flight);
        _musicDuck += (wanted - _musicDuck) * Dsp.Approach(wanted < _musicDuck ? .15 : .9, n); _flightDuck += (world - _flightDuck) * Dsp.Approach(world < _flightDuck ? .1 : .5, n);
    }
}
