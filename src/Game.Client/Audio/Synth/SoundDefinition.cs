using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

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
            if (points[i].Length != 2 || i > 0 && points[i][0] <= points[i - 1][0]) throw new JsonException("Curve points are [seconds, value] in increasing time.");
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
            if (!(s.PitchHz is > 40 and < 500 && s.SyllablesPerSecond is > 1 and < 15 && s.Formant is > .5 and < 2)) throw new InvalidDataException("Speaker values out of range.");
            return;
        }
        if (!(Seconds is > 0 and <= 30)) throw new InvalidDataException("A sound lasts between 0 and 30 seconds.");
        if (Variants is < 1 or > 8) throw new InvalidDataException("Between 1 and 8 variants.");
        if (Layers.Length is 0 or > 16) throw new InvalidDataException("Between 1 and 16 layers.");
    }
}
