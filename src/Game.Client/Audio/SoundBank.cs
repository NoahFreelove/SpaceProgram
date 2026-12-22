using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Engine.Platform;
using Game.Client.Audio.Synth;
using Game.Core.Content;

namespace Game.Client.Audio;

/// <summary>
/// Every finished sound, by id. Rendering happens on background threads after
/// <see cref="Start"/>; until a sound is ready it is simply not there yet, and callers skip it.
/// </summary>
internal sealed class SoundBank(ContentDatabase content)
{
    private readonly record struct Job(ContentEntry? Entry, string Id, string? Wav);
    private readonly ConcurrentDictionary<string, SoundClip[]> _clips = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SpeakerDefinition> _speakers = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(ContentEntry Entry, string Message)> _problems = new();
    private Task _loading = Task.CompletedTask;
    private long _busyTicks;

    /// <summary>Synthesis work summed over all threads.</summary>
    internal double RenderSeconds => TimeSpan.FromTicks(Interlocked.Read(ref _busyTicks)).TotalSeconds;
    internal bool Ready => _loading.IsCompleted;
    internal long Bytes => _clips.Values.Sum(v => v.Sum(c => (long)c.Samples.Length * sizeof(short)));
    internal IReadOnlyCollection<string> Ids => _clips.Keys.Order(StringComparer.Ordinal).ToArray();
    internal IReadOnlyDictionary<string, SpeakerDefinition> Speakers => _speakers;

    /// <summary>Queues every sound. File lookups happen here, on the caller's thread, because the
    /// content database is not thread-safe; decoding, parsing and synthesis do not.</summary>
    internal void Start()
    {
        if (_loading != Task.CompletedTask) return;
        var jobs = content.Entries("sounds").Select(e => new Job(e, e.Id, content.ResolveAsset($"sounds/{e.Id}.wav"))).ToList();
        // A pack may also ship a sound with no recipe at all.
        var known = jobs.Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var pack in content.Packs)
        {
            string folder = Path.Combine(pack.Directory, "assets", "sounds"); if (!Directory.Exists(folder)) continue;
            foreach (string path in Directory.EnumerateFiles(folder, "*.wav").Order(StringComparer.Ordinal))
                if (known.Add(Path.GetFileNameWithoutExtension(path))) jobs.Add(new(null, Path.GetFileNameWithoutExtension(path), content.ResolveAsset("sounds/" + Path.GetFileName(path))));
        }
        // Buttons are heard first, and leaving cores free keeps the first frames smooth.
        var ordered = jobs.OrderBy(j => j.Id.StartsWith("ui.", StringComparison.Ordinal) ? 0 : 1).ToArray();
        _loading = Task.Run(() => Parallel.ForEach(Partitioner.Create(ordered, EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, Load));
    }

    internal void Wait() => _loading.GetAwaiter().GetResult();

    private void Load(Job job)
    {
        long started = Environment.TickCount64;
        try
        {
            var recipe = job.Entry?.Json.Deserialize<SoundDefinition>(GameJson.Options); recipe?.Validate();
            if (recipe?.Speaker is { } speaker) { _speakers[job.Id] = speaker; return; }
            if (job.Wav is not null)
                try { _clips[job.Id] = [Decode(job.Wav, recipe?.Loop ?? job.Id.EndsWith(".loop", StringComparison.Ordinal))]; return; }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { _problems.Enqueue((new("sounds", job.Id, Owner(job.Wav), job.Wav, []), ex.Message)); }
            if (recipe is not null) _clips[job.Id] = Enumerable.Range(0, recipe.Variants).Select(v => SoundSynth.Render(recipe, v)).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or NotSupportedException) { if (job.Entry is { } entry) _problems.Enqueue((entry, ex.Message)); }
        finally { Interlocked.Add(ref _busyTicks, (Environment.TickCount64 - started) * TimeSpan.TicksPerMillisecond); }
    }

    private string Owner(string path) => content.Packs.First(p => path.StartsWith(Path.GetFullPath(p.Directory), StringComparison.Ordinal)).Manifest.Id;

    private static SoundClip Decode(string path, bool loop)
    {
        var wav = WavLoader.Load(path);
        if (wav.FrameCount == 0) throw new InvalidDataException("The file holds no audio.");
        if (wav.SampleRate == Dsp.SampleRate) return new(wav.Samples, wav.ChannelCount, loop);
        return SoundClip.From(Dsp.Resample(Array.ConvertAll(wav.Samples, s => s / 32767f), wav.ChannelCount, wav.SampleRate), wav.ChannelCount, loop);
    }

    /// <summary>Hands background problems to the content database. Main thread only.</summary>
    internal void ReportProblems()
    {
        while (_problems.TryDequeue(out var p)) content.ReportIssue(p.Entry, p.Message);
    }

    /// <summary>The sound, or null while it is still being made or when no pack defines it.</summary>
    internal SoundClip? Find(string id, int take = 0) => _clips.TryGetValue(id, out var takes) ? takes[(int)((uint)take % takes.Length)] : null;

    /// <summary>Best voice for a character: an exact id, a name inside a longer id such as <c>ines-okafor</c>, or the default.</summary>
    internal SpeakerDefinition Speaker(string character)
    {
        string wanted = character.ToLowerInvariant();
        if (_speakers.TryGetValue("voice." + wanted, out var exact)) return exact;
        foreach (var (id, speaker) in _speakers.OrderBy(s => s.Key, StringComparer.Ordinal)) if (wanted.Contains(id["voice.".Length..], StringComparison.Ordinal)) return speaker;
        return _speakers.TryGetValue("voice.default", out var fallback) ? fallback : new();
    }
}
