using System;
using System.Collections.Generic;
using Engine.Core;

namespace Game.Client.Audio.Synth;

/// <summary>
/// Radio murmurs: a buzzing source through three moving formants, one syllable per vowel group
/// of the text. It keeps the rhythm, pauses and question marks of the line but no words, so it
/// reads as a person talking under the subtitles.
/// </summary>
internal static class SpeechSynth
{
    internal const double MaxSeconds = 9;
    private enum Onset { Soft, Stop, Hiss }
    private readonly record struct Syllable(double Start, double Length, double F1, double F2, double F3, double Semitones, double Stress, Onset Onset);

    private static (double, double, double) Vowel(char c) => c switch
    {
        'a' => (740, 1250, 2500), 'e' => (520, 1780, 2500), 'i' => (330, 2150, 2850), 'o' => (500, 930, 2400), 'u' => (370, 1050, 2300), _ => (400, 1950, 2600),
    };

    private static List<Syllable> Plan(string text, SpeakerDefinition who, ref SplitMix64 random, out double seconds)
    {
        var result = new List<Syllable>(); double time = 0, pace = 1 / who.SyllablesPerSecond; int sentence = 0; var onset = Onset.Soft; bool wordStart = true;
        void EndSentence(char mark)
        {
            // Declination over the sentence, then the last syllables carry the punctuation.
            int count = result.Count - sentence;
            for (int i = 0; i < count; i++)
            {
                double along = count == 1 ? 1 : (double)i / (count - 1), bend = mark == '?' ? 5 * Math.Pow(along, 6) : -1.5 * Math.Pow(along, 5);
                double lift = mark == '!' ? 1.5 : 0;
                result[sentence + i] = result[sentence + i] with { Semitones = result[sentence + i].Semitones + who.Fall * (.5 - along) + bend + lift, Stress = result[sentence + i].Stress * (mark == '!' ? 1.15 : 1) };
            }
            sentence = result.Count;
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = char.ToLowerInvariant(text[i]);
            if ("aeiouy0123456789".Contains(c) && !(c == 'y' && wordStart))
            {
                int end = i; while (end + 1 < text.Length && "aeiouy".Contains(char.ToLowerInvariant(text[end + 1]))) end++;
                bool silent = c == 'e' && end == i && i > 1 && !wordStart && (i + 1 == text.Length || !char.IsLetter(text[i + 1])) && result.Count > sentence;
                if (!silent)
                {
                    double stress = wordStart ? random.NextInRange(.8, 1.1) : random.NextInRange(.55, .9), length = pace * (end > i ? 1.25 : 1) * random.NextInRange(.8, 1.2) * (.75 + .35 * stress);
                    var (f1, f2, f3) = Vowel(c);
                    double melody = who.RangeSemitones * (stress - .8) * 3 + who.RangeSemitones * .5 * random.NextInRange(-1, 1);
                    result.Add(new(time, length, f1 * who.Formant, f2 * who.Formant, f3 * who.Formant, melody, stress, onset)); time += length;
                }
                i = end; onset = Onset.Soft; wordStart = false;
            }
            else if (char.IsLetter(c)) { onset = "sfhzxc".Contains(c) ? Onset.Hiss : "ptkbdgqj".Contains(c) ? Onset.Stop : onset; wordStart = false; }
            else
            {
                if (c == ' ' && !wordStart) time += pace * .12;
                if (c is ',' or ';' or ':' or '-') time += .16 * who.Pause;
                if (c is '.' or '!' or '?') { EndSentence(c); time += .3 * who.Pause; }
                wordStart = true;
            }
            if (time > MaxSeconds) break;
        }
        EndSentence('.'); seconds = time;
        return result;
    }

    /// <summary>Bare speech, about -20 dBFS, without the radio.</summary>
    private static float[] Speak(string text, SpeakerDefinition who, ulong seed)
    {
        var random = new SplitMix64(seed); var plan = Plan(text, who, ref random, out double seconds);
        var output = new float[Dsp.Frames(seconds + .15)];
        if (plan.Count == 0) return output;
        Filter f1 = new(), f2 = new(), f3 = new(), tilt = new(), hiss = new(); tilt.Set(FilterKind.Lowpass, 2600 * who.Formant, .6); hiss.Set(FilterKind.Bandpass, 3300, 1.1);
        double phase = 0, a = plan[0].F1, b = plan[0].F2, c = plan[0].F3, pitch = plan[0].Semitones, level = 0; int at = 0; var jitter = new Wander(23, seed ^ 5); var tremble = new Wander(4.3, seed ^ 6);
        double glide = Dsp.Approach(.012 + .06 * who.Glide, 16), bend = Dsp.Approach(.03 + .07 * who.Glide, 16); double rough = 0;
        for (int i = 0; i < output.Length; i++)
        {
            double t = (double)i / Dsp.SampleRate;
            while (at + 1 < plan.Count && t >= plan[at + 1].Start) at++;
            var s = plan[at]; double into = t - s.Start, left = s.Start + s.Length - t;
            if (i % 16 == 0)
            {
                a += (s.F1 - a) * glide; b += (s.F2 - b) * glide; c += (s.F3 - c) * glide; pitch += (s.Semitones - pitch) * bend;
                f1.Set(FilterKind.Bandpass, a, 6); f2.Set(FilterKind.Bandpass, b, 9); f3.Set(FilterKind.Bandpass, c, 10);
                // Each syllable swells and dips; stops close completely, soft onsets only lean back.
                double open = left <= 0 ? 0 : Math.Min(1, left / .05) * s.Onset switch
                { Onset.Stop => Dsp.Smoothstep(.02, .055, into), Onset.Hiss => Dsp.Smoothstep(.03, .08, into), _ => .45 + .55 * Dsp.Smoothstep(0, .06, into) };
                level += (open * s.Stress - level) * Dsp.Approach(.008, 16);
            }
            double hz = who.PitchHz * Math.Pow(2, (pitch + .25 * tremble.At(i)) / 12) * (1 + who.Rough * (jitter.At(i) + rough));
            phase += hz / Dsp.SampleRate; if (phase >= 1) { phase -= 1; rough = random.NextInRange(-1, 1); }
            double breath = random.NextInRange(-1, 1), glottis = tilt.Process((phase < .6 ? Math.Sin(Math.PI * phase / .6) : 0) - .38 + who.Breath * breath * (phase < .6 ? 1 : .3));
            double voiced = (f1.Process(glottis) + 1.7 * f2.Process(glottis) + 1.3 * f3.Process(glottis)) * level;
            double consonant = s.Onset == Onset.Hiss && into < .07 ? Math.Sin(Math.PI * Math.Max(0, into) / .07) * .07 : s.Onset == Onset.Stop && into is > .01 and < .034 ? Math.Sin(Math.PI * (into - .01) / .024) * .09 : 0;
            output[i] = (float)(voiced + hiss.Process(breath) * consonant);
        }
        return output;
    }

    /// <summary>One complete transmission: squelch opens, the line, squelch closes.</summary>
    internal static SoundClip Transmit(string text, SpeakerDefinition who, SoundClip? open, SoundClip? close, ulong seed)
    {
        float[] speech = Speak(text, who, seed); SoundSynth.Normalize(speech, 1, -20, -2, false);
        int lead = Dsp.Frames(.16), tail = Dsp.Frames(.09), start = Math.Max(0, (open?.Frames ?? 0) - Dsp.Frames(.05)), total = start + lead + speech.Length + tail;
        var mix = new float[total + (close?.Frames ?? 0)]; var random = new SplitMix64(seed ^ 0xBEEF); var fading = new Wander(1.7, seed ^ 9);
        Filter low = new(), low2 = new(), high = new(), high2 = new(), presence = new(), grit = new();
        low.Set(FilterKind.Highpass, 420, .8); low2.Set(FilterKind.Highpass, 300); high.Set(FilterKind.Lowpass, 2900, .9); high2.Set(FilterKind.Lowpass, 3300, .6); presence.Set(FilterKind.Bell, 1500, .9, 5); grit.Set(FilterKind.Bandpass, 1700, .6);
        for (int i = 0; i < total; i++)
        {
            int at = i - start - lead; double x = at >= 0 && at < speech.Length ? speech[at] : 0;
            double carrier = i < start ? 0 : Math.Min(1, Math.Min(i - start, total - i) / (.01 * Dsp.SampleRate));
            x = presence.Process(low2.Process(low.Process(x))); x = Math.Tanh(x * 3.2) * .42;
            x += grit.Process(random.NextInRange(-1, 1)) * (.018 + .008 * fading.At(i)) * carrier;
            mix[i] = (float)high2.Process(high.Process(x));
        }
        void Add(SoundClip? clip, int offset) { for (int i = 0; clip is not null && i < clip.Frames && offset + i < mix.Length; i++) mix[offset + i] += clip.Samples[i * clip.Channels] / 32767f; }
        Add(open, 0); Add(close, total);
        return SoundClip.From(mix, 1, false);
    }

    /// <summary>Length of <see cref="Transmit"/> without rendering it.</summary>
    internal static double Duration(string text, SpeakerDefinition who, SoundClip? open, SoundClip? close, ulong seed)
    {
        var random = new SplitMix64(seed); Plan(text, who, ref random, out double seconds);
        return Math.Max(0, (open?.Seconds ?? 0) - .05) + .16 + seconds + .15 + .09 + (close?.Seconds ?? 0);
    }
}
