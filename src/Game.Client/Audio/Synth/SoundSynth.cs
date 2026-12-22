using System;
using System.Collections.Generic;
using Engine.Core;

namespace Game.Client.Audio.Synth;

/// <summary>Finished audio at <see cref="Dsp.SampleRate"/>, interleaved when stereo.</summary>
internal sealed record SoundClip(short[] Samples, int Channels, bool Loop)
{
    internal int Frames => Samples.Length / Channels;
    internal double Seconds => (double)Frames / Dsp.SampleRate;

    internal static SoundClip From(float[] samples, int channels, bool loop)
    {
        var pcm = new short[samples.Length];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)Math.Clamp(MathF.Round(samples[i] * 32767f), -32767, 32767);
        return new(pcm, channels, loop);
    }
}

/// <summary>Renders <see cref="SoundDefinition"/> recipes. Pure: the same definition and variant always give the same samples.</summary>
internal static class SoundSynth
{
    private const int Control = 16;

    /// <summary>Reuses the equally long work buffers of one render; without it a ten second loop leaves 100 MB of garbage.</summary>
    private sealed class Scratch(int frames)
    {
        private readonly Stack<float[]> _free = new();
        internal float[] Rent() { if (!_free.TryPop(out var buffer)) return new float[frames]; Array.Clear(buffer); return buffer; }
        internal void Return(float[]? buffer) { if (buffer is not null) _free.Push(buffer); }
    }

    internal static SoundClip Render(SoundDefinition sound, int variant = 0)
    {
        int frames = Math.Max(Control, Dsp.Frames(sound.Seconds) / Control * Control), channels = sound.Stereo ? 2 : 1;
        ulong seed = sound.Seed * 7919 + Hash(sound.Id) + (ulong)variant * 0x9E37_79B9UL;
        var mix = new float[channels][]; var scratch = new Scratch(frames);
        for (int c = 0; c < channels; c++) mix[c] = scratch.Rent();
        for (int i = 0; i < sound.Layers.Length; i++) AddLayer(sound, sound.Layers[i], seed + (ulong)i * 104729, frames, mix, scratch);
        // Two passes let every recursive state settle into the loop, so its last sample leads into its first.
        int passes = sound.Loop ? 2 : 1;
        if (sound.Room is { } room) AddRoom(room, mix, passes, scratch);
        var result = new float[frames * channels]; int fade = Math.Min(frames / 4, Dsp.Frames(.006));
        for (int c = 0; c < channels; c++)
        {
            var block = new Filter(); block.Set(FilterKind.Highpass, 16);
            float drive = (float)sound.Drive;
            for (int p = 0; p < passes; p++)
                for (int i = 0; i < frames; i++)
                {
                    double x = drive > 0 ? Math.Tanh(mix[c][i] * (1 + drive)) : mix[c][i];
                    x = block.Process(x);
                    if (p < passes - 1) continue;
                    if (!sound.Loop && i >= frames - fade) x *= .5 + .5 * Math.Cos(Math.PI * (i - frames + fade + 1) / fade);
                    result[i * channels + c] = (float)x;
                }
        }
        Normalize(result, channels, sound.Lufs, sound.PeakDb, sound.Loop);
        return SoundClip.From(result, channels, sound.Loop);
    }

    /// <summary>FNV-1a, so a sound's noise does not depend on load order or on string hashing.</summary>
    internal static ulong Hash(string text)
    {
        ulong hash = 14695981039346656037;
        foreach (char ch in text) hash = (hash ^ ch) * 1099511628211;
        return hash;
    }

    internal static void Normalize(float[] samples, int channels, double lufs, double peakDb, bool wholeClip)
    {
        double peak = 0; foreach (float s in samples) peak = Math.Max(peak, Math.Abs(s));
        if (peak < 1e-9) return;
        double gain = Math.Min(Dsp.Gain(lufs - Loudness.Measure(samples, channels, wholeClip)), Dsp.Gain(peakDb) / peak);
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)(samples[i] * gain);
    }

    private static void AddRoom(RoomDefinition room, float[][] mix, int passes, Scratch scratch)
    {
        var reverb = new Reverb(room.Seconds, room.DampHz, room.Size); float wet = (float)Dsp.Gain(room.MixDb);
        float[] left = mix[0], right = mix[^1], outLeft = scratch.Rent(), outRight = scratch.Rent();
        for (int p = 0; p < passes; p++) { Array.Clear(outLeft); Array.Clear(outRight); reverb.Process(left, right, outLeft, outRight, wet); }
        for (int i = 0; i < left.Length; i++)
            if (mix.Length == 1) left[i] += (outLeft[i] + outRight[i]) * .5f;
            else { left[i] += outLeft[i]; right[i] += outRight[i]; }
    }

    private static void AddLayer(SoundDefinition sound, LayerDefinition layer, ulong seed, int frames, float[][] mix, Scratch scratch)
    {
        bool loop = sound.Loop, noise = layer.Source >= SourceKind.White; int passes = loop ? 2 : 1;
        float[] amplitude = Amplitude(layer, seed, frames, loop, scratch);
        float[]? tone = noise ? null : IsStruck(layer) && !loop ? Strike(layer, seed, frames, scratch) : Tone(layer, seed, frames, loop, scratch), shared = noise && mix.Length > 1 && layer.Width < 1 ? Noise(layer, seed, frames, loop, scratch) : null;
        double gain = Dsp.Gain(layer.GainDb), angle = (Math.Clamp(layer.Pan, -1, 1) + 1) * Math.PI / 4;
        for (int c = 0; c < mix.Length; c++)
        {
            float[] source = tone ?? Noise(layer, seed + 31 * (ulong)(c + 1), frames, loop, scratch);
            if (shared is not null)
            {
                float common = (float)Math.Sqrt(1 - layer.Width), own = (float)Math.Sqrt(layer.Width);
                for (int i = 0; i < frames; i++) source[i] = source[i] * own + shared[i] * common;
            }
            double pan = mix.Length == 1 ? 1 : (c == 0 ? Math.Cos(angle) : Math.Sin(angle)) * Math.Sqrt(2), drive = 1 + layer.Drive;
            var filters = new Filter[layer.Filters.Length]; var target = mix[c];
            for (int p = 0; p < passes; p++)
                for (int i = 0; i < frames; i++)
                {
                    if (i % Control == 0 && (i == 0 && p == 0 || !loop))
                        for (int f = 0; f < filters.Length; f++)
                        { var d = layer.Filters[f]; if (i == 0 || d.Hz.Points.Count > 1) filters[f].Set(d.Type, d.Hz.At((double)i / Dsp.SampleRate, true), d.Q, d.GainDb); }
                    // Struck tones carry their level in; steady sources are shaped after filtering so sweeps cannot thump.
                    double x = source[i];
                    if (layer.Drive > 0) x = Math.Tanh(x * drive);
                    for (int f = 0; f < filters.Length; f++) x = filters[f].Process(x);
                    if (p == passes - 1) target[i] += (float)(x * amplitude[i] * gain * pan);
                }
            if (tone is null) scratch.Return(source);
        }
        scratch.Return(amplitude); scratch.Return(tone); scratch.Return(shared);
    }

    private static List<(int Start, double Level)> Hits(LayerDefinition layer, ulong seed)
    {
        var result = new List<(int, double)>(); var random = new SplitMix64(seed ^ 0xA5A5); double jitter = layer.RepeatJitter;
        for (int r = 0; r < layer.Repeat; r++)
        {
            double level = Dsp.Gain(layer.RepeatDb * r) * (1 - jitter * .6 * random.NextUnitDouble());
            result.Add((Dsp.Frames(layer.Start + layer.Every * (r + (r > 0 ? jitter * random.NextInRange(-.45, .45) : 0))), level));
        }
        return result;
    }

    private static bool IsStruck(LayerDefinition layer) => layer.Source == SourceKind.Sine && layer.Partials is { } p && Array.Exists(p, x => x.Length > 2);

    /// <summary>Struck metal: every hit starts all partials afresh, each fading at its own pace.</summary>
    private static float[] Strike(LayerDefinition layer, ulong seed, int frames, Scratch scratch)
    {
        var result = scratch.Rent(); var random = new SplitMix64(seed ^ 0x1234); double hz = layer.Hz.At(0), attack = Math.Max(1, layer.Attack * Dsp.SampleRate);
        foreach (var (start, level) in Hits(layer, seed))
            foreach (double[] partial in layer.Partials!)
            {
                double w = 2 * Math.PI * Math.Min(hz * partial[0] * random.NextInRange(.997, 1.003), 20000) / Dsp.SampleRate, phase = random.NextInRange(0, 2 * Math.PI), ring = partial.Length > 2 ? partial[2] : layer.Decay, fall = Math.Log(1000) / (Math.Max(.002, ring) * Dsp.SampleRate);
                for (int i = Math.Max(0, start); i < frames; i++)
                {
                    int t = i - start; double fade = Math.Exp(-t * fall); if (fade < 1e-5) break;
                    result[i] += (float)(Math.Sin(phase + w * t) * fade * partial[1] * level * (t < attack ? .5 - .5 * Math.Cos(Math.PI * t / attack) : 1));
                }
            }
        return result;
    }

    private static float[] Amplitude(LayerDefinition layer, ulong seed, int frames, bool loop, Scratch scratch)
    {
        var result = scratch.Rent();
        if (loop || IsStruck(layer)) Array.Fill(result, 1f);
        else
            foreach (var (start, level) in Hits(layer, seed))
            {
                double attack = Math.Max(1, layer.Attack * Dsp.SampleRate), hold = attack + layer.Hold * Dsp.SampleRate, fall = layer.Decay > 0 ? Math.Log(1000) / (layer.Decay * Dsp.SampleRate) : 0;
                for (int i = Math.Max(0, start); i < frames; i++)
                {
                    double t = i - start, a = t < attack ? .5 - .5 * Math.Cos(Math.PI * t / attack) : t < hold ? 1 : Math.Exp(-(t - hold) * fall);
                    if (t > hold && a < 1e-5) break;
                    result[i] = Math.Max(result[i], (float)(a * level));
                }
            }
        var flutter = layer.Flutter > 0 ? new Wander(layer.FlutterHz, seed ^ 0x77, loop ? frames : 0) : null;
        double tremolo = loop ? Snap(layer.TremoloHz, frames) : layer.TremoloHz; float previous = 0, next = 0;
        for (int i = 0; i < frames; i++)
        {
            if (flutter is not null)
            {
                if (i % Control == 0) { previous = i == 0 ? Shape(flutter.At(0)) : next; next = Shape(flutter.At(i + Control)); }
                result[i] *= previous + (next - previous) * (i % Control) / Control;
            }
            if (layer.Tremolo > 0) result[i] *= (float)(1 - layer.Tremolo * (.5 + .5 * Math.Cos(2 * Math.PI * tremolo * i / Dsp.SampleRate)));
            if (layer.Envelope is { } e) result[i] *= (float)e.At((double)i / Dsp.SampleRate);
        }
        return result;
        float Shape(double wander) => (float)Math.Pow(2, 2 * layer.Flutter * wander - layer.Flutter);
    }

    /// <summary>Nearest frequency with a whole number of cycles in the loop.</summary>
    private static double Snap(double hz, int frames) => Math.Max(1, Math.Round(hz * frames / Dsp.SampleRate)) * Dsp.SampleRate / frames;

    private static float[] Tone(LayerDefinition layer, ulong seed, int frames, bool loop, Scratch scratch)
    {
        var result = scratch.Rent(); var random = new SplitMix64(seed ^ 0x1234);
        if (layer.Source == SourceKind.Pluck) { Pluck(result, layer.Hz.At(0), layer.Decay > 0 ? layer.Decay : 1, ref random); return result; }
        var drift = layer.Drift > 0 ? new Wander(layer.DriftHz, seed ^ 0x99, loop ? frames : 0) : null;
        double[][] partials = layer.Source == SourceKind.Sine && layer.Partials is { } list ? list : [[1, 1]];
        foreach (double[] partial in partials)
        {
            double ratio = partial[0], level = partial[1], phase = layer.Partials is null ? 0 : random.NextUnitDouble(), modulator = 0, step = 0, index = 0, wander = 0;
            for (int i = 0; i < frames; i++)
            {
                if (i % Control == 0)
                {
                    double t = (double)i / Dsp.SampleRate, hz = loop ? Snap(layer.Hz.At(0) * ratio, frames) : layer.Hz.At(t, true) * ratio;
                    if (drift is not null) wander = drift.At(i) * layer.Drift;
                    step = hz * (1 + wander) / Dsp.SampleRate; index = layer.FmIndex.At(t);
                }
                double value = layer.Source switch
                {
                    SourceKind.Triangle => 1 - 4 * Math.Abs(phase - .5),
                    SourceKind.Saw => 2 * phase - 1 - Blep(phase, step),
                    SourceKind.Square => (phase < .5 ? 1 : -1) + Blep(phase, step) - Blep((phase + .5) % 1, step),
                    SourceKind.Fm => Math.Sin(2 * Math.PI * phase + index * Math.Sin(2 * Math.PI * modulator)),
                    _ => Math.Sin(2 * Math.PI * phase),
                };
                result[i] += (float)(value * level);
                phase += step; if (phase >= 1) phase -= Math.Floor(phase);
                modulator += step * layer.FmRatio; if (modulator >= 1) modulator -= Math.Floor(modulator);
            }
        }
        return result;
    }

    /// <summary>Polynomial correction that rounds off a waveform step and with it most aliasing.</summary>
    internal static double Blep(double phase, double step)
    {
        if (phase < step) { double t = phase / step; return t + t - t * t - 1; }
        if (phase > 1 - step) { double t = (phase - 1) / step; return t * t + t + t + 1; }
        return 0;
    }

    /// <summary>Karplus-Strong string.</summary>
    internal static void Pluck(Span<float> output, double hz, double decay, ref SplitMix64 random, double brightness = .5)
    {
        double period = Dsp.SampleRate / hz - .5; int length = Math.Max(2, (int)period); float fraction = (float)(period - length);
        var line = new float[length + 1]; float smooth = 0, softness = (float)(.15 + .75 * brightness);
        for (int i = 0; i < line.Length; i++) { smooth += softness * ((float)random.NextInRange(-1, 1) - smooth); line[i] = smooth; }
        float mean = 0; foreach (float v in line) mean += v / line.Length;
        for (int i = 0; i < line.Length; i++) line[i] -= mean;
        float feedback = (float)Math.Pow(10, -3 / (decay * hz)), last = 0; int at = 0;
        for (int i = 0; i < output.Length; i++)
        {
            int next = at + 1 == line.Length ? 0 : at + 1; float read = line[next] + (line[at] - line[next]) * fraction;
            output[i] += read; line[at] = (read + last) * .5f * feedback; last = read; at = next;
        }
    }

    private static float[] Noise(LayerDefinition layer, ulong seed, int frames, bool loop, Scratch scratch)
    {
        var result = scratch.Rent(); var random = new SplitMix64(seed);
        if (layer.Source == SourceKind.Crackle) { Crackle(result, layer, ref random, loop); return result; }
        for (int i = 0; i < frames; i++) result[i] = (float)random.NextInRange(-1, 1);
        if (layer.Source == SourceKind.White) return result;
        double p0 = 0, p1 = 0, p2 = 0, brown = 0; var white = scratch.Rent(); result.CopyTo(white, 0);
        for (int p = 0; p < (loop ? 2 : 1); p++)
            for (int i = 0; i < frames; i++)
                if (layer.Source == SourceKind.Pink)
                {
                    double x = white[i];
                    p0 = .99765 * p0 + x * .0990460; p1 = .96300 * p1 + x * .2965164; p2 = .57000 * p2 + x * 1.0526913;
                    result[i] = (float)((p0 + p1 + p2 + x * .1848) * .28);
                }
                else { brown = .9975 * brown + white[i] * .07; result[i] = (float)brown; }
        scratch.Return(white);
        return result;
    }

    /// <summary>Random shocks with a steep positive front and a longer, weaker suction tail: the
    /// asymmetry is what makes a big jet crackle instead of hiss.</summary>
    private static void Crackle(float[] output, LayerDefinition layer, ref SplitMix64 random, bool loop)
    {
        double time = 0;
        while (true)
        {
            time += -Math.Log(1 - random.NextUnitDouble()) / Math.Max(.01, layer.Rate.At(time));
            int start = Dsp.Frames(time); if (start >= output.Length) return;
            double strength = Math.Min(4, Math.Pow(1 - random.NextUnitDouble(), -.45)) * .3, length = layer.ShockMs * random.NextInRange(.5, 1.8) * Dsp.SampleRate / 1000;
            for (int k = 0; k < length * 6; k++)
            {
                int i = start + k; if (i >= output.Length) { if (!loop) break; i %= output.Length; }
                double t = k / length; output[i] += (float)(strength * (1 - 1.1 * t) * Math.Exp(-1.6 * t) * Math.Min(1, k / 2.0));
            }
        }
    }
}
