using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Game.Client.Audio.Synth;

namespace Game.Client.Audio.Music;

/// <summary>
/// The score. Picks up the requested mood, writes one passage of it at a time as a list of
/// notes, performs those notes live, and then stays silent for a while. The game thread only
/// sets <see cref="Mood"/> and <see cref="Intensity"/> and queues stings.
/// </summary>
internal sealed class MusicPlayer : IStreamSource
{
    private readonly ConcurrentQueue<string> _stings = new();
    private readonly List<Deck> _fading = [];
    private readonly Reverb _hall = new(5.4, 3600, 1.55, .018, 130, 7);
    private readonly float[] _sendLeft = new float[Mixer.MaxBlock], _sendRight = new float[Mixer.MaxBlock];
    private volatile IReadOnlyDictionary<string, MusicDefinition> _library = new Dictionary<string, MusicDefinition>();
    private volatile string? _mood;
    private Deck? _current, _sting;

    internal IReadOnlyDictionary<string, MusicDefinition> Library { get => _library; set => _library = value; }
    /// <summary>Id of the mood to play, or null for silence. Changes crossfade.</summary>
    internal string? Mood { get => _mood; set => _mood = value; }
    /// <summary>0..1; which parts of the mood are awake.</summary>
    internal volatile float Intensity;
    /// <summary>True while notes are sounding, false in the silences between passages.</summary>
    internal bool Sounding => _current is { Sounding: true } || _sting is not null;
    internal void Sting(string id) => _stings.Enqueue(id);

    public void Render(Span<float> left, Span<float> right)
    {
        int n = left.Length; var library = _library; string? mood = _mood;
        while (_stings.TryDequeue(out string? id))
            if (library.TryGetValue(id, out var sting) && !sting.IsLibrary) { Retire(ref _sting, .4); Retire(ref _current, 1.6); _sting = new(sting, library, 0); }
        if (_sting is { Finished: true }) _sting = null;
        if (_sting is null && _current?.Id != mood)
        {
            Retire(ref _current, null);
            if (mood is not null && library.TryGetValue(mood, out var definition) && !definition.IsLibrary) _current = new(definition, library, _fading.Count > 0 ? 1.5 : 0);
        }
        Span<float> sendLeft = _sendLeft.AsSpan(0, n), sendRight = _sendRight.AsSpan(0, n); sendLeft.Clear(); sendRight.Clear();
        _current?.Render(left, right, sendLeft, sendRight, Intensity);
        _sting?.Render(left, right, sendLeft, sendRight, 1);
        for (int i = _fading.Count - 1; i >= 0; i--) { _fading[i].Render(left, right, sendLeft, sendRight, Intensity); if (_fading[i].Finished) _fading.RemoveAt(i); }
        _hall.Process(sendLeft, sendRight, left, right, .8f);
    }

    private void Retire(ref Deck? deck, double? seconds)
    {
        if (deck is null) return;
        deck.FadeOut(seconds ?? deck.Definition.FadeOut); _fading.Add(deck); deck = null;
    }

    private readonly record struct Event(long Start, string Instrument, Note Note, float Pan, float Send, double From, double To);
    private sealed class Playing(NoteVoice voice, float pan, float send) { internal readonly NoteVoice Voice = voice; internal readonly float Pan = pan, Send = send; }

    /// <summary>One mood being performed.</summary>
    private sealed class Deck
    {
        private const int MaxVoices = 48;
        private readonly IReadOnlyDictionary<string, MusicDefinition> _library;
        private readonly List<Playing> _voices = [];
        private readonly float[] _noteLeft = new float[Mixer.MaxBlock], _noteRight = new float[Mixer.MaxBlock];
        private readonly float _gain;
        private Event[] _events = [];
        private int _next;
        private long _time, _wake, _end;
        private ulong _passage;
        private float _level;
        private double _fade;
        private bool _leaving, _composed;
        internal MusicDefinition Definition { get; }
        internal string Id => Definition.Id;
        internal bool Finished { get; private set; }
        internal bool Sounding => _voices.Count > 0;

        internal Deck(MusicDefinition definition, IReadOnlyDictionary<string, MusicDefinition> library, double extraDelay)
        {
            Definition = definition; _library = library; _gain = (float)Dsp.Gain(definition.GainDb); _fade = Math.Max(.01, definition.FadeIn);
            _wake = Dsp.Frames(definition.Intro + extraDelay); if (definition.Once) _level = 1;
        }
        internal void FadeOut(double seconds) { _leaving = true; _fade = Math.Max(.05, seconds); }

        internal void Render(Span<float> left, Span<float> right, Span<float> sendLeft, Span<float> sendRight, float intensity)
        {
            int n = left.Length;
            if (_composed && _time + n > _end && _next == _events.Length)
            {
                if (Definition.Once || _leaving) { if (_voices.Count == 0) { Finished = true; return; } }
                else { var random = new SplitMix64(Definition.Seed * 977 + _passage); _wake = _end + Dsp.Frames(random.NextInRange(Definition.Rest[0], Definition.Rest[1])); _composed = false; }
            }
            if (!_composed && _time + n > _wake && !_leaving) { Compose(); _composed = true; }
            // The fade-in only counts while there is music, so a late first note still swells.
            float step = (float)(n / (_fade * Dsp.SampleRate)), level = _level, target = _leaving ? Math.Max(0, level - step) : _composed ? Math.Min(1, level + step) : level;
            for (int i = _voices.Count - 1; i >= 0; i--) { Play(_voices[i], 0, left, right, sendLeft, sendRight, level, target); if (_voices[i].Voice.Done) _voices.RemoveAt(i); }
            for (; _composed && _next < _events.Length && _events[_next].Start < _time + n; _next++)
            {
                var e = _events[_next]; if (_leaving) continue;
                double gate = Math.Min(Dsp.Smoothstep(e.From - .06, e.From, e.From <= 0 ? 1 : intensity), 1 - Dsp.Smoothstep(e.To, e.To + .06, e.To >= 1 ? 0 : intensity));
                if (gate < .02 || _voices.Count >= MaxVoices) continue;
                var playing = new Playing(Instruments.Play(e.Instrument, e.Note with { Velocity = e.Note.Velocity * (float)gate }), e.Pan, e.Send);
                _voices.Add(playing); Play(playing, (int)Math.Max(0, e.Start - _time), left, right, sendLeft, sendRight, level, target);
            }
            _level = target; _time += n;
            if (_leaving && target <= 0) Finished = true;
        }

        private void Play(Playing p, int offset, Span<float> left, Span<float> right, Span<float> sendLeft, Span<float> sendRight, float from, float to)
        {
            int n = left.Length - offset; Span<float> l = _noteLeft.AsSpan(0, n), r = _noteRight.AsSpan(0, n); l.Clear(); r.Clear();
            p.Voice.Render(l, r);
            float gainLeft = _gain * MathF.Min(1, 1 - p.Pan), gainRight = _gain * MathF.Min(1, 1 + p.Pan), slope = (to * to - from * from) / left.Length, level = from * from + slope * offset;
            for (int i = 0; i < n; i++)
            {
                level += slope; float a = l[i] * gainLeft * level, b = r[i] * gainRight * level; int at = offset + i;
                left[at] += a; right[at] += b; sendLeft[at] += a * p.Send; sendRight[at] += b * p.Send;
            }
        }

        private void Compose()
        {
            var events = new List<Event>(); double beat = 60 / Definition.Tempo, bar = beat * Definition.Beats; int total = Definition.TotalBars; long origin = Math.Max(_time, _wake);
            var chords = new (int Start, int Bars, Scale.Pitch[] Tones)[Definition.Chords.Length];
            for (int i = 0, at = 0; i < chords.Length; at += Definition.Chords[i++].Bars) chords[i] = (at, Definition.Chords[i].Bars, Scale.Split(Definition.Chords[i].Notes).Select(Scale.Degree).ToArray());
            for (int index = 0; index < Definition.Parts.Length; index++)
            {
                var part = Definition.Parts[index]; var random = new SplitMix64(Definition.Seed * 1_000_003 + _passage * 7919 + (ulong)index * 131);
                float gain = (float)Dsp.Gain(part.GainDb), send = (float)Dsp.Gain(part.SendDb);
                // Beyond hearing there is nothing to play, and some instruments would be asked for a string of no length.
                double Hz(int semitones) => Math.Clamp(440 * Math.Pow(2, (Definition.Root + 12 * part.Octave + semitones - 69) / 12.0), 10, 16000);
                double Of(Scale.Pitch p, int octave = 0) => Hz(Scale.Semitones(Definition.Mode, p.Step, p.Octave + octave, p.Alter));
                void Add(double beats, double length, double hz, double accent)
                {
                    double at = Math.Max(0, beats * beat + part.Humanize * random.NextInRange(-1, 1)), level = gain * accent * (1 - 8 * part.Humanize * random.NextUnitDouble());
                    events.Add(new(origin + Dsp.Frames(at), part.Instrument, new(hz, length * beat * part.Length, (float)level, part.Brightness, random.NextUInt64() >> 8), (float)part.Pan, send, part.Intensity[0], part.Intensity[1]));
                }
                string[] tokens = Scale.Split(part.Notes);
                foreach (int[] window in part.Bars.Length > 0 ? part.Bars : [[0, total]])
                {
                    int from = window[0], to = Math.Min(window[1], total);
                    switch (part.Play)
                    {
                        case PartPlay.Chord:
                            foreach (var chord in chords)
                            {
                                int start = Math.Max(chord.Start, from), end = Math.Min(chord.Start + chord.Bars, to); if (start >= end) continue;
                                foreach (var tone in tokens.Length == 0 ? chord.Tones : tokens.Select(t => Tone(chord.Tones, t))) Add(start * Definition.Beats, (end - start) * Definition.Beats, Of(tone), 1);
                            }
                            break;
                        case PartPlay.Pattern:
                            if (tokens.Length == 0) break;
                            for (int s = 0; s < (to - from) * Definition.Beats * part.Steps; s++)
                            {
                                double at = from * Definition.Beats + s / part.Steps; string token = tokens[s % tokens.Length]; bool sounds = random.NextUnitDouble() < part.Chance;
                                if (token == "." || !sounds) continue;
                                var chord = chords.Last(c => c.Start <= at / Definition.Beats + 1e-9);
                                double accent = Math.Abs(at / Definition.Beats % 1) < 1e-6 ? 1 : Math.Abs(at % 1) < 1e-6 ? .86 : .72; Add(at, 1 / part.Steps, Of(Tone(chord.Tones, token)), accent);
                            }
                            break;
                        case PartPlay.Phrase:
                            for (double at = from, k = 0; at < to && tokens.Length > 0 && (part.Shuffle || k < tokens.Length); k++)
                            {
                                string token = tokens[part.Shuffle ? (int)(random.NextUnitDouble() * tokens.Length) : (int)k];
                                if (Scale.IsRest(token, out int rest)) { at += Math.Max(1, rest); continue; }
                                var notes = Scale.Phrase(Find(token)!); double beats = at * Definition.Beats, length = notes.Sum(x => x.Beats) * part.Stretch; bool sounds = random.NextUnitDouble() < part.Chance;
                                int pivot = notes.First(x => x.Pitch is not null).Pitch!.Value is var first ? first.Step + 7 * first.Octave : 1;
                                foreach (var (pitch, count) in notes)
                                {
                                    if (sounds && pitch is { } p && beats < to * Definition.Beats)
                                        Add(beats, count * part.Stretch, part.Invert ? Hz(Scale.Semitones(Definition.Mode, 2 * pivot - (p.Step + 7 * p.Octave), 0, -p.Alter)) : Of(p), count >= 2 ? 1 : .85);
                                    beats += count * part.Stretch;
                                }
                                at += Math.Ceiling(length / Definition.Beats - 1e-9);
                            }
                            break;
                    }
                }
            }
            _events = events.OrderBy(e => e.Start).ToArray(); _next = 0; _passage++; _end = origin + Dsp.Frames(total * bar);
        }

        private string? Find(string phrase) => Phrase(_library, Definition, phrase);
        /// <summary>Tone n of a chord; numbers past the end continue an octave higher.</summary>
        private static Scale.Pitch Tone(Scale.Pitch[] tones, string token)
        {
            var d = Scale.Degree(token); var tone = tones[(d.Step - 1) % tones.Length];
            return tone with { Octave = tone.Octave + d.Octave + (d.Step - 1) / tones.Length, Alter = tone.Alter + d.Alter };
        }
    }

    /// <summary>A mood's own phrase, or one from any library entry.</summary>
    internal static string? Phrase(IReadOnlyDictionary<string, MusicDefinition> library, MusicDefinition mood, string name)
    {
        if (mood.Phrases.TryGetValue(name, out string? own)) return own;
        foreach (var entry in library.Values.OrderBy(m => m.Id, StringComparer.Ordinal)) if (entry.IsLibrary && entry.Phrases.TryGetValue(name, out string? shared)) return shared;
        return null;
    }
}
