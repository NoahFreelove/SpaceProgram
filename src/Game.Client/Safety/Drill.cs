using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Client;

/// <summary>Makes the game fail on purpose, to see what a player sees: <c>--drill draw</c>, then press the Pause key.</summary>
internal static class Drill
{
    internal static readonly string[] Places = ["tick", "draw", "ui", "key", "thread", "task", "sound", "graphics", "stuck", "trouble"];
    private static string[] _places = [], _armed = [];
    private sealed class DrillException(string place) : Exception($"This is a drill: {place}.");

    internal static bool Choose(string places) { var chosen = places.Split(','); if (!chosen.All(Places.Contains)) return false; _places = chosen; return true; }
    internal static void Arm() => _armed = _places;
    /// <summary>True once for each time the drill was called.</summary>
    internal static bool At(string place)
    {
        if (_armed.Length == 0 || !_armed.Contains(place)) return false;
        _armed = [.. _armed.Where(p => p != place)]; return true;
    }
    /// <summary>Failures on other threads: one that nobody catches, and one in a task that nobody asks about.</summary>
    internal static void Elsewhere()
    {
        if (At("thread")) new Thread(() => throw new DrillException("thread")) { Name = "drill", IsBackground = true }.Start();
        if (At("task")) { Forget(); Thread.Sleep(200); GC.Collect(); GC.WaitForPendingFinalizers(); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)] private static void Forget() => _ = Task.Run(() => throw new DrillException("task"));
    internal static void Fail(string place) { if (At(place)) throw new DrillException(place); }
}
