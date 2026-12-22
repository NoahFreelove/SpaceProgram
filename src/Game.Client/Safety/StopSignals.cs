using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Game.Client;

/// <summary>Being asked to stop from outside: Ctrl+C, <c>kill</c>, the session ending. The game loop is told and puts everything away itself.</summary>
/// <remarks>A second request, or a loop that does not answer in time, ends the process at once. The usual reason for the latter is a
/// desktop that no longer takes pictures, which holds the loop up between two frames; then <c>stuck</c> may still save from here.</remarks>
internal sealed partial class StopSignals : IDisposable
{
    private readonly List<PosixSignalRegistration> _registered = []; private readonly Action _stuck; private readonly TimeSpan _patience; private int _asked;
    /// <summary>What the process should exit with, by the convention of shells, once it has been asked to stop; else 0.</summary>
    internal int ExitCode => Volatile.Read(ref _asked);

    internal StopSignals(Action stuck, TimeSpan patience)
    {
        _stuck = stuck; _patience = patience;
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
            try { _registered.Add(PosixSignalRegistration.Create(signal, c => { c.Cancel = true; Asked(signal); })); } catch (PlatformNotSupportedException) { }
    }

    private void Asked(PosixSignal signal)
    {
        int code = signal switch { PosixSignal.SIGINT => 130, PosixSignal.SIGHUP => 129, _ => 143 };
        if (Interlocked.CompareExchange(ref _asked, code, 0) != 0) End(code);
        Console.Error.WriteLine($"Asked to stop ({signal}).");
        new Thread(() => { Thread.Sleep(_patience); _stuck(); End(code); }) { IsBackground = true, Name = "Stop watch" }.Start();
    }

    /// <summary>Ends the process here and now, without waiting for threads or drivers that no longer answer.</summary>
    internal static void End(int code) { if (OperatingSystem.IsWindows()) Environment.Exit(code); else Leave(code); }
    [LibraryImport("libc", EntryPoint = "_exit")] private static partial void Leave(int code);

    public void Dispose() { foreach (var r in _registered) r.Dispose(); _registered.Clear(); }
}
