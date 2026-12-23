using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using static Game.Core.Content.ContentRules;

namespace Game.Client.Audio.Music;

internal enum PartPlay
{
    /// <summary>Holds tones of each chord for its whole length.</summary>
    Chord,
    /// <summary>Plays named melody phrases one after the other.</summary>
    Phrase,
    /// <summary>Steps through chord tones in rhythm.</summary>
    Pattern,
}

/// <summary>Scale degrees sounding together for a number of bars.</summary>
internal sealed record ChordDefinition(string Notes, int Bars = 1);

/// <summary>One player in a mood.</summary>
internal sealed record PartDefinition
{
    public string Instrument { get; init; } = "pad";
    public PartPlay Play { get; init; }
    /// <summary>Chord: which chord tones, counted from 1 (empty = all). Phrase: phrase names, <c>-N</c> = N bars rest.
    /// Pattern: chord tone per step, <c>.</c> = rest, <c>5'</c>/<c>5,</c> = an octave up/down.</summary>
    public string Notes { get; init; } = "";
    public double GainDb { get; init; }
    public int Octave { get; init; }
    /// <summary>Mood intensity window in which the part plays, with soft edges.</summary>
    public double[] Intensity { get; init; } = [0, 1];
    /// <summary>Bar ranges <c>[from, to)</c> of the passage; empty = all.</summary>
    public int[][] Bars { get; init; } = [];
    /// <summary>Phrase: multiplies note lengths, 2 = half speed.</summary>
    public double Stretch { get; init; } = 1;
    /// <summary>Phrase: mirrors the melody around its first note.</summary>
    public bool Invert { get; init; }
    /// <summary>Phrase: random order instead of written order.</summary>
    public bool Shuffle { get; init; }
    /// <summary>Probability that a phrase or pattern step sounds.</summary>
    public double Chance { get; init; } = 1;
    /// <summary>Pattern: steps per beat.</summary>
    public double Steps { get; init; } = 2;
    /// <summary>Note length relative to the written length.</summary>
    public double Length { get; init; } = 1;
    public double Pan { get; init; }
    /// <summary>Reverb send level.</summary>
    public double SendDb { get; init; } = -8;
    public double Brightness { get; init; } = .5;
    /// <summary>Random timing (seconds) and level movement.</summary>
    public double Humanize { get; init; } = .012;
}

/// <summary>
/// One entry of the <c>music</c> category: a mood, a one-shot sting, or just a library of
/// phrases (no parts) that every mood can quote. Notes are scale degrees, so a phrase changes
/// colour with the mode of whoever plays it: <c>"1:1 4:2 3:3"</c> is degree:beats, <c>'</c> and
/// <c>,</c> shift an octave, <c>#</c>/<c>b</c> a semitone, <c>r</c> rests.
/// </summary>
internal sealed record MusicDefinition
{
    public string Id { get; init; } = "";
    public string Description { get; init; } = "";
    public Dictionary<string, string> Phrases { get; init; } = [];
    /// <summary>MIDI note of degree 1; 62 = D4.</summary>
    public int Root { get; init; } = 62;
    public string Mode { get; init; } = "major";
    public double Tempo { get; init; } = 60;
    public int Beats { get; init; } = 3;
    public double GainDb { get; init; }
    /// <summary>Silence before the first passage, seconds.</summary>
    public double Intro { get; init; }
    /// <summary>Range of the silence between passages, seconds.</summary>
    public double[] Rest { get; init; } = [15, 40];
    /// <summary>Play one passage and stop: a sting.</summary>
    public bool Once { get; init; }
    public double FadeIn { get; init; } = 3;
    public double FadeOut { get; init; } = 5;
    public ulong Seed { get; init; } = 1;
    public ChordDefinition[] Chords { get; init; } = [];
    public PartDefinition[] Parts { get; init; } = [];

    internal bool IsLibrary => Parts.Length == 0;
    internal int TotalBars => Chords.Sum(c => c.Bars);
    /// <summary>Longest phrase, and most notes in one passage.</summary>
    private const int MaxNotes = 1000, MaxPassage = 100_000;

    /// <param name="phrase">Finds a phrase by name, here or in a library; null while the other entries are not known yet.</param>
    internal void Validate(Func<string, string?>? phrase)
    {
        if (!Scale.Modes.ContainsKey(Mode)) throw new InvalidDataException($"Unknown mode '{Mode}'.");
        Count("phrases", Phrases.Count, 1000);
        foreach (var (name, text) in Phrases)
        {
            var notes = Scale.Phrase(text); Count($"phrases.{name}", notes.Length, MaxNotes, 1);
            foreach (var (_, beats) in notes) Range($"phrases.{name}: beats", beats, .01, 256);
        }
        if (IsLibrary) return;
        Count("chords", Chords.Length, 512, 1); foreach (var chord in Chords) Range("chords.bars", chord.Bars, 1, 512); Count("parts", Parts.Length, 32);
        if (TotalBars is < 1 or > 512) throw new InvalidDataException("A mood needs 1 to 512 \"bars\" of chords.");
        Range("root", Root, 0, 127); Range("gainDb", GainDb, -200, 24); Range("intro", Intro, 0, 600); Range("fadeIn", FadeIn, 0, 600);
        Range("fadeOut", FadeOut, 0, 600);
        if (!(Tempo is >= 20 and <= 240) || Beats is < 1 or > 12 || Rest.Length != 2 || !(Rest[0] >= 0 && Rest[1] >= Rest[0] && Rest[1] <= 3600))
            throw new InvalidDataException("Tempo, beats or rest out of range.");
        foreach (var chord in Chords)
        {
            string[] notes = Scale.Split(chord.Notes); Count("chords.notes", notes.Length, 32, 1); foreach (string note in notes) Scale.Degree(note);
        }
        double most = 0;
        foreach (var part in Parts)
        {
            if (!Instruments.Names.Contains(part.Instrument)) throw new InvalidDataException($"Unknown instrument '{part.Instrument}'. Known: {string.Join(", ", Instruments.Names)}.");
            if (part.Intensity.Length != 2 || part.Bars.Any(b => b.Length != 2) || !(part.Stretch > 0) || !(part.Steps > 0)) throw new InvalidDataException("Malformed part.");
            foreach (string token in Scale.Split(part.Notes))
                if (part.Play == PartPlay.Phrase)
                {
                    if (!Scale.IsRest(token, out _) && phrase is not null && phrase(token) is null)
                        throw new InvalidDataException($"Unknown phrase '{token}'.");
                }
                else if (token == "." && part.Play != PartPlay.Pattern || token != "." && Scale.Degree(token).Step < 1) throw new InvalidDataException($"Bad chord tone '{token}'.");
            Range("stretch", part.Stretch, .05, 32); Range("steps", part.Steps, .05, 32); Range("length", part.Length, .01, 32);
            Range("octave", part.Octave, -8, 8); Range("gainDb", part.GainDb, -200, 24); Range("sendDb", part.SendDb, -200, 24);
            Range("brightness", part.Brightness, 0, 1); Range("humanize", part.Humanize, 0, 1); Range("chance", part.Chance, 0, 1);
            Range("pan", part.Pan, -1, 1); foreach (double at in part.Intensity) Range("intensity", at, -10, 10);
            Count("bars", part.Bars.Length, 64);
            foreach (int[] window in part.Bars) { Range("bars", window[0], 0, window[1]); Range("bars", window[1], 0, 100_000); }
            // What this part writes at most: the player composes a whole passage while the sound is running.
            double bars = part.Bars.Length == 0 ? TotalBars : part.Bars.Sum(b => Math.Max(0, Math.Min(b[1], TotalBars) - b[0]));
            var named = Scale.Split(part.Notes);
            Count("notes", named.Length, 2000);
            if (part.Play == PartPlay.Phrase && phrase is not null)
                foreach (string token in named.Distinct())
                    if (!Scale.IsRest(token, out _) && !Scale.Phrase(phrase(token)!).Any(n => n.Pitch is not null))
                        throw new InvalidDataException($"Phrase '{token}' is nothing but rests.");
            most += bars * part.Play switch
            {
                PartPlay.Pattern => Beats * part.Steps, PartPlay.Chord => Math.Max(named.Length, Chords.Max(c => Scale.Split(c.Notes).Length)),
                _ => phrase is null ? 0 : named.Where(t => !Scale.IsRest(t, out _)).Select(t => Scale.Phrase(phrase(t)!).Length).DefaultIfEmpty(0).Max(),
            };
        }
        if (most > MaxPassage) throw new InvalidDataException($"This mood writes up to {most:N0} notes in one passage; {MaxPassage:N0} is the most.");
    }
}

internal static class Scale
{
    internal readonly record struct Pitch(int Step, int Octave, int Alter);
    internal static readonly IReadOnlyDictionary<string, int[]> Modes = new Dictionary<string, int[]>(StringComparer.Ordinal)
    {
        ["major"] = [0, 2, 4, 5, 7, 9, 11], ["lydian"] = [0, 2, 4, 6, 7, 9, 11], ["mixolydian"] = [0, 2, 4, 5, 7, 9, 10], ["dorian"] = [0, 2, 3, 5, 7, 9, 10],
        ["aeolian"] = [0, 2, 3, 5, 7, 8, 10], ["phrygian"] = [0, 1, 3, 5, 7, 8, 10], ["locrian"] = [0, 1, 3, 5, 6, 8, 10],
    };
    internal static string[] Split(string text) => text.Split((char[])[' ', '|'], StringSplitOptions.RemoveEmptyEntries);
    internal static bool IsRest(string token, out int bars)
    {
        bars = 0; return token.StartsWith('-') && int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out bars) && bars <= 100_000;
    }

    internal static Pitch Degree(string token)
    {
        int alter = 0, octave = 0, start = 0, end = token.Length;
        while (start < end && token[start] is '#' or 'b') alter += token[start++] == '#' ? 1 : -1;
        while (end > start && token[end - 1] is '\'' or ',') octave += token[--end] == '\'' ? 1 : -1;
        if (!int.TryParse(token.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out int step) || step is < 1 or > 21) throw new InvalidDataException($"Bad scale degree '{token}'.");
        if (Math.Abs(octave) > 8 || Math.Abs(alter) > 12) throw new InvalidDataException($"Scale degree '{token}' is too far away.");
        return new(step, octave, alter);
    }

    internal static (Pitch? Pitch, double Beats)[] Phrase(string text) => Split(text).Select(token =>
    {
        int colon = token.IndexOf(':');
        if (colon < 1 || !double.TryParse(token.AsSpan(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double beats) || !(beats > 0)) throw new InvalidDataException($"Bad note '{token}', expected degree:beats.");
        return (token[..colon] == "r" ? (Pitch?)null : Degree(token[..colon]), beats);
    }).ToArray();

    /// <summary>Semitones above degree 1.</summary>
    internal static int Semitones(string mode, int step, int octave, int alter)
    {
        int zero = step - 1, wraps = (int)Math.Floor(zero / 7.0);
        return Modes[mode][zero - 7 * wraps] + 12 * (wraps + octave) + alter;
    }
}
