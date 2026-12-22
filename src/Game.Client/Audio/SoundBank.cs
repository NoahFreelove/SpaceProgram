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
    /// <param name="Wav">A recording that takes the place of the recipe, and the pack it is from.</param>
    private readonly record struct Job(ContentEntry? Entry, string Id, (string PackId, string Path)? Wav);
    /// <summary>Finished audio of one mod in bytes, and the work it may ask for (see <see cref="SoundDefinition.Work"/>).
    /// The base game makes do with a tenth of either.</summary>
    internal const long MostBytes = 256L << 20; private const double MostWork = 2e10, LongestSeconds = 600;
    private readonly ConcurrentDictionary<string, (long Bytes, double Work)> _spent = new(StringComparer.Ordinal);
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
    /// <param name="modsOnly">Leaves out what is the base game's own, for looking over mods.</param>
    internal void Start(bool modsOnly = false)
    {
        if (_loading != Task.CompletedTask) return;
        var recordings = content.Assets("sounds").Where(a => a.Key.EndsWith(".wav", StringComparison.Ordinal) && !a.Key.Contains('/'))
            .ToDictionary(a => a.Key[..^4], a => a.Value, StringComparer.Ordinal);
        var jobs = content.Entries("sounds").Select(e => new Job(e, e.Id, recordings.Remove(e.Id, out var wav) ? wav : null)).ToList();
        // A pack may also ship a sound with no recipe at all.
        jobs.AddRange(recordings.Select(r => new Job(null, r.Key, r.Value)));
        if (modsOnly) jobs.RemoveAll(j => (j.Wav?.PackId ?? j.Entry!.PackId) == ContentDatabase.CorePackId);
        // Buttons are heard first, and leaving cores free keeps the first frames smooth.
        var ordered = jobs.OrderBy(j => j.Id.StartsWith("ui.", StringComparison.Ordinal) ? 0 : 1).ToArray();
        _loading = Task.Run(() => Parallel.ForEach(Partitioner.Create(ordered, EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, Load));
    }

    internal void Wait() => _loading.GetAwaiter().GetResult();

    private void Load(Job job)
    {
        long started = Environment.TickCount64;
        // Whatever goes wrong here belongs to one sound; the others are still wanted.
        try
        {
            SoundDefinition? recipe = null;
            if (job.Entry is { } entry)
                try
                {
                    recipe = entry.Json.Deserialize<SoundDefinition>(GameJson.Options) ?? throw new InvalidDataException("This is empty."); recipe.Validate();
                }
                catch (Exception ex) { recipe = null; Complain(entry, ex); }
            if (recipe?.Speaker is { } speaker) { _speakers[job.Id] = speaker; return; }
            if (job.Wav is { } wav)
                try { _clips[job.Id] = [Decode(wav.PackId, wav.Path, recipe?.Loop ?? job.Id.EndsWith(".loop", StringComparison.Ordinal))]; return; }
                catch (Exception ex) { Complain(new("sounds", job.Id, wav.PackId, wav.Path, []), ex); }
            if (recipe is null) return;
            try
            {
                Spend(job.Entry!.PackId, recipe.Bytes, recipe.Work);
                _clips[job.Id] = Enumerable.Range(0, recipe.Variants).Select(v => SoundSynth.Render(recipe, v)).ToArray();
            }
            catch (Exception ex) { Complain(job.Entry!, ex); }
        }
        finally { Interlocked.Add(ref _busyTicks, (Environment.TickCount64 - started) * TimeSpan.TicksPerMillisecond); }
        void Complain(ContentEntry about, Exception ex) => _problems.Enqueue((about, ex.Message));
    }

    /// <summary>Counts what a mod's sounds take, and refuses the one that is too much.</summary>
    private void Spend(string pack, long bytes, double work)
    {
        if (pack == ContentDatabase.CorePackId) return;
        var total = _spent.AddOrUpdate(pack, (bytes, work), (_, t) => (t.Bytes + bytes, t.Work + work));
        string? much = total.Bytes > MostBytes ? $"memory: {MostBytes >> 20} MB is the most" : total.Work > MostWork ? "time to make" : null;
        if (much is not null) throw new InvalidDataException($"This mod's sounds take too much {much}. This one was left out.");
    }

    private SoundClip Decode(string pack, string path, bool loop)
    {
        var wav = WavLoader.Decode(ContentDatabase.ReadAsset(path));
        if (wav.FrameCount == 0) throw new InvalidDataException("The file holds no audio.");
        // The rate is only a number in the file, and says how much memory a second of it takes.
        if (wav.SampleRate is < 8000 or > 192000)
            throw new InvalidDataException($"The file claims {wav.SampleRate} samples a second; between 8,000 and 192,000 are supported.");
        double seconds = (double)wav.FrameCount / wav.SampleRate;
        if (seconds > LongestSeconds) throw new InvalidDataException($"The recording is {seconds:N0} seconds long; {LongestSeconds:N0} is the most.");
        Spend(pack, (long)(seconds * Dsp.SampleRate) * wav.ChannelCount * sizeof(short), 0);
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
        foreach (var (id, speaker) in _speakers.OrderBy(s => s.Key, StringComparer.Ordinal)) if (wanted.Contains(id[SoundDefinition.Voice.Length..], StringComparison.Ordinal)) return speaker;
        return _speakers.TryGetValue("voice.default", out var fallback) ? fallback : new();
    }
}
