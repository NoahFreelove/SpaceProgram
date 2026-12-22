using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Game.Client;

/// <summary>What became of the state of play when the game stopped.</summary>
/// <param name="Tried">False when there was nothing to save, or no reason to trust it.</param>
internal readonly record struct Kept(bool Tried, string? Problem) { internal bool Saved => Tried && Problem is null; }

/// <summary>A way to carry on after something failed.</summary>
/// <param name="Go">Does it and returns why it could not be done, or null.</param>
/// <param name="Key">Names the save this opens, so that it is not offered again when it fails the same way.</param>
internal sealed record WayOn(string Label, string Detail, Func<string?> Go, string? Key = null);

/// <summary>Remembers failures, so that the same one does not come round for ever.</summary>
internal sealed class Trouble(Func<TimeSpan>? clock = null)
{
    /// <summary>A game that runs this long after a failure has got past it.</summary>
    internal static readonly TimeSpan Calm = TimeSpan.FromSeconds(60);
    private static readonly long Start = Stopwatch.GetTimestamp();
    private readonly Func<TimeSpan> _clock = clock ?? (() => Stopwatch.GetElapsedTime(Start)); private readonly HashSet<string> _tried = new(StringComparer.Ordinal);
    private TimeSpan? _last;

    /// <summary>Notes a failure. True when the last one was only just now; then what is in memory is as suspect as what failed.</summary>
    internal bool Happened() { bool again = _last is { } last && _clock() - last < Calm; _last = _clock(); return again; }

    /// <summary>The ways that have not been tried yet.</summary>
    internal IReadOnlyList<WayOn> Untried(IEnumerable<WayOn> ways) => ways.Where(w => w.Key is null || !_tried.Contains(w.Key)).ToArray();
    internal string? Take(WayOn way) { if (way.Key is { } key) _tried.Add(key); _last = _clock(); return way.Go(); }
}
