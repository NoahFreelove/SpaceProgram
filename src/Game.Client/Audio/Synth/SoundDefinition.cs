using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Game.Core.Content.ContentRules;

namespace Game.Client.Audio.Synth;

/// <summary>A value over the life of a sound. In JSON either a number or
/// <c>[[seconds, value], ...]</c>.</summary>
[JsonConverter(typeof(CurveConverter))]
internal sealed class Curve(params (double Time, double Value)[] points)
{
    internal IReadOnlyList<(double Time, double Value)> Points => points;
    public static implicit operator Curve(double value) => new((0, value));
    /// <param name="geometric">Interpolate by ratio, which is how pitch and cutoff are heard.</param>
    internal double At(double seconds, bool geometric = false)
    {
        if (seconds <= points[0].Time) return points[0].Value;
        for (int i = 1; i < points.Length; i++)
            if (seconds < points[i].Time)
            {
                var (a, b) = (points[i - 1], points[i]); double t = (seconds - a.Time) / (b.Time - a.Time);
                return geometric && a.Value > 0 && b.Value > 0 ? a.Value * Math.Pow(b.Value / a.Value, t) : a.Value + (b.Value - a.Value) * t;
            }
        return points[^1].Value;
    }
}

internal sealed class CurveConverter : JsonConverter<Curve>
{
    public override Curve Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return reader.GetDouble();
        var points = JsonSerializer.Deserialize<double[][]>(ref reader, options);
        if (points is not { Length: > 0 }) throw new JsonException("Expected a number or [[seconds, value], ...].");
        var result = new (double, double)[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i] is not { Length: 2 } || i > 0 && points[i][0] <= points[i - 1][0])
                throw new JsonException("Curve points are [seconds, value] in increasing time.");
            result[i] = (points[i][0], points[i][1]);
        }
        return new(result);
    }
    public override void Write(Utf8JsonWriter writer, Curve value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var (time, v) in value.Points) { writer.WriteStartArray(); writer.WriteNumberValue(time); writer.WriteNumberValue(v); writer.WriteEndArray(); }
        writer.WriteEndArray();
    }
}

internal enum SourceKind { Sine, Triangle, Saw, Square, Fm, Pluck, White, Pink, Brown, Crackle }

internal sealed record FilterDefinition
{
    public FilterKind Type { get; init; }
    public Curve Hz { get; init; } = 1000;
    public double Q { get; init; } = .7071;
    public double GainDb { get; init; }
}

/// <summary>One voice of a recipe: a source, filters, saturation and an envelope.</summary>
internal sealed record LayerDefinition
{
    public SourceKind Source { get; init; }
    public double GainDb { get; init; }
    /// <summary>Pitch of a tonal source.</summary>
    public Curve Hz { get; init; } = 440;
    /// <summary>Sine only: <c>[ratio, gain]</c> or <c>[ratio, gain, decaySeconds]</c> per partial; decays make struck metal.</summary>
    public double[][]? Partials { get; init; }
    public double FmRatio { get; init; } = 2;
    public Curve FmIndex { get; init; } = 1;
    /// <summary>Random pitch movement as a fraction, and how fast it moves.</summary>
    public double Drift { get; init; }
    public double DriftHz { get; init; } = 3;
    /// <summary>Crackle only: shocks per second and their length.</summary>
    public Curve Rate { get; init; } = 60;
    public double ShockMs { get; init; } = 1.2;
    public double Start { get; init; }
    public double Attack { get; init; } = .001;
    public double Hold { get; init; }
    /// <summary>Seconds to fall by 60 dB after attack and hold; 0 sustains.</summary>
    public double Decay { get; init; }
    /// <summary>Extra amplitude curve multiplied on top.</summary>
    public Curve? Envelope { get; init; }
    /// <summary>Random amplitude movement, 0..1, and its rate.</summary>
    public double Flutter { get; init; }
    public double FlutterHz { get; init; } = 8;
    /// <summary>Regular amplitude pulsing, 0..1, and its rate.</summary>
    public double Tremolo { get; init; }
    public double TremoloHz { get; init; } = 6;
    /// <summary>Plays the layer's envelope this many times, <see cref="Every"/> seconds apart, each quieter by <see cref="RepeatDb"/>.</summary>
    public int Repeat { get; init; } = 1;
    public double Every { get; init; } = .1;
    public double RepeatDb { get; init; }
    /// <summary>Random timing and level spread of the repeats, 0..1.</summary>
    public double RepeatJitter { get; init; }
    public double Drive { get; init; }
    public FilterDefinition[] Filters { get; init; } = [];
    public double Pan { get; init; }
    /// <summary>0 = same noise in both ears, 1 = unrelated. Only in stereo sounds.</summary>
    public double Width { get; init; } = .7;

    internal void Validate()
    {
        const double longest = 60, db = 200;
        Range("gainDb", GainDb, -db, 60); Bound("hz", Hz, 0, 48000); Range("fmRatio", FmRatio, 0, 1000); Bound("fmIndex", FmIndex, -1000, 1000);
        Range("drift", Drift, 0, 10); Range("driftHz", DriftHz, 0, 1000);
        Range("start", Start, 0, longest); Range("attack", Attack, 0, longest); Range("hold", Hold, 0, longest); Range("decay", Decay, 0, longest);
        if (Envelope is { } e) Bound("envelope", e, -1000, 1000);
        Range("flutter", Flutter, 0, 10); Range("flutterHz", FlutterHz, 0, 1000); Range("tremolo", Tremolo, 0, 10); Range("tremoloHz", TremoloHz, 0, 1000);
        Range("drive", Drive, 0, 1000); Range("pan", Pan, -1, 1); Range("width", Width, 0, 1);
        Range("repeat", Repeat, 0, 1000); Range("every", Every, 0, longest); Range("repeatDb", RepeatDb, -db, 0); Range("repeatJitter", RepeatJitter, 0, 1);
        // The slower a string swings, the longer it is.
        if (Source == SourceKind.Pluck) Range("hz", Hz.At(0), 10, 20000);
        Bound("rate", Rate, 0, 2000); Range("shockMs", ShockMs, 0, 200);
        Count("partials", Partials?.Length ?? 0, 64);
        foreach (double[] p in Partials ?? [])
        {
            Require(p.Length is 2 or 3, "Each of the \"partials\" is two or three numbers: ratio, level and seconds."); Range("partials", p[0], 0, 1000);
            Range("partials", p[1], -1000, 1000); if (p.Length > 2) Range("partials", p[2], 0, longest);
        }
        Count("filters", Filters.Length, 16);
        foreach (var f in Filters) { Bound("filters.hz", f.Hz, 0, 48000); Range("filters.q", f.Q, .01, 1000); Range("filters.gainDb", f.GainDb, -100, 100); }
        static void Bound(string name, Curve curve, double least, double most)
        {
            Count(name, curve.Points.Count, 500);
            foreach (var (time, value) in curve.Points) { Range(name + ": seconds", time, -longest, longest); Range(name, value, least, most); }
        }
    }

    /// <summary>Passes over the sound that this layer needs.</summary>
    internal double Work(double seconds)
    {
        double hits = Math.Max(1, Repeat), partials = Source != SourceKind.Sine ? 1 : Partials?.Length ?? 1;
        double shocks = Source == SourceKind.Crackle ? Rate.Points.Max(p => p.Value) * ShockMs / 1000 * 8 : 0;
        return 4 + Filters.Length + shocks + (IsStruck ? hits * Partials!.Max(p => Math.Min(1, (p.Length > 2 ? p[2] : Decay) * 2 / seconds)) * partials
            : partials + hits * (Decay > 0 ? Math.Min(1, (Attack + Hold + Decay * 2) / seconds) : 1));
    }
    internal bool IsStruck => Source == SourceKind.Sine && Partials is { } p && Array.Exists(p, x => x.Length > 2);
}

internal sealed record RoomDefinition
{
    public double Seconds { get; init; } = 1;
    public double MixDb { get; init; } = -12;
    public double DampHz { get; init; } = 4000;
    public double Size { get; init; } = 1;
}

/// <summary>How a character sounds over the radio. Used for ids <c>voice.&lt;character&gt;</c>.</summary>
internal sealed record SpeakerDefinition
{
    public double PitchHz { get; init; } = 140;
    /// <summary>Half-width of the melody in semitones.</summary>
    public double RangeSemitones { get; init; } = 3;
    public double SyllablesPerSecond { get; init; } = 5;
    /// <summary>Vocal tract size: above 1 is smaller and brighter.</summary>
    public double Formant { get; init; } = 1;
    /// <summary>Glide between vowels; small is clipped and exact, large is a drawl.</summary>
    public double Glide { get; init; } = .35;
    public double Breath { get; init; } = .12;
    public double Rough { get; init; } = .01;
    /// <summary>Pitch fall across a sentence in semitones.</summary>
    public double Fall { get; init; } = 3;
    /// <summary>Pause at punctuation, relative.</summary>
    public double Pause { get; init; } = 1;
}

/// <summary>
/// One entry of the <c>sounds</c> category: a recipe rendered at startup. A pack replaces
/// the result without touching the recipe by shipping <c>assets/sounds/&lt;id&gt;.wav</c>.
/// </summary>
internal sealed record SoundDefinition
{
    public string Id { get; init; } = "";
    public string Description { get; init; } = "";
    public double Seconds { get; init; } = 1;
    /// <summary>Loops repeat seamlessly by construction: every random source is periodic over the length.</summary>
    public bool Loop { get; init; }
    public bool Stereo { get; init; }
    public ulong Seed { get; init; } = 1;
    /// <summary>Different takes to choose from at random, for sounds heard often.</summary>
    public int Variants { get; init; } = 1;
    /// <summary>Target loudness; peaks stay below <see cref="PeakDb"/> even if that makes it quieter.</summary>
    public double Lufs { get; init; } = -20;
    public double PeakDb { get; init; } = -1;
    public double Drive { get; init; }
    public RoomDefinition? Room { get; init; }
    public LayerDefinition[] Layers { get; init; } = [];
    public SpeakerDefinition? Speaker { get; init; }

    internal void Validate()
    {
        if (Speaker is { } s)
        {
            // Voices are looked up by the name of who is speaking.
            Require(Id.StartsWith(Voice, StringComparison.Ordinal)
                && Id.Length > Voice.Length, "A sound with a \"speaker\" is called \"voice.\" and the id of a character.");
            Range("speaker.pitchHz", s.PitchHz, 40, 500); Range("speaker.syllablesPerSecond", s.SyllablesPerSecond, 1, 15);
            Range("speaker.formant", s.Formant, .5, 2); Range("speaker.rangeSemitones", s.RangeSemitones, 0, 24);
            Range("speaker.glide", s.Glide, 0, 10); Range("speaker.breath", s.Breath, 0, 10); Range("speaker.rough", s.Rough, 0, 1);
            Range("speaker.fall", s.Fall, -24, 24); Range("speaker.pause", s.Pause, 0, 10); return;
        }
        if (!(Seconds is > 0 and <= 30)) throw new InvalidDataException("A sound lasts between 0 and 30 seconds.");
        if (Variants is < 1 or > 8) throw new InvalidDataException("Between 1 and 8 variants.");
        if (Layers.Length is 0 or > 16) throw new InvalidDataException("Between 1 and 16 layers.");
        Range("lufs", Lufs, -100, 0); Range("peakDb", PeakDb, -100, 0); Range("drive", Drive, 0, 1000);
        // The size of a room is memory and its length only time, but neither means anything beyond a cathedral.
        if (Room is { } r)
        {
            Range("room.seconds", r.Seconds, .01, 60); Range("room.mixDb", r.MixDb, -200, 24); Range("room.dampHz", r.DampHz, 10, 24000);
            Range("room.size", r.Size, .01, 8);
        }
        foreach (var layer in Layers) layer.Validate();
        if (Work > 1e9) throw new InvalidDataException("This would take too long to make. Use fewer or shorter layers, repeats and partials.");
    }
    internal const string Voice = "voice.";

    /// <summary>Bytes of finished audio.</summary>
    internal long Bytes => Speaker is not null ? 0 : (long)Dsp.Frames(Seconds) * (Stereo ? 2 : 1) * Variants * sizeof(short);
    /// <summary>Roughly how many samples have to be worked out along the way; a billion take some seconds.</summary>
    internal double Work
    {
        get
        {
            if (Speaker is not null) return 0; double each = 4;
            foreach (var layer in Layers) each += layer.Work(Seconds) * (Loop ? 2 : 1);
            return each * Dsp.Frames(Seconds) * (Stereo ? 2 : 1) * Variants;
        }
    }
}
