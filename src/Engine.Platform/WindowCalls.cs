using System;
using System.Runtime.ExceptionServices;

namespace Engine.Platform;

/// <summary>Runs what a window calls back for, and lets the window close only
/// between two of these calls. Closing takes everything down at once, and with
/// it what the call in hand still stands on.</summary>
/// <param name="close">Closes the window, and is called once at most.</param>
internal sealed class WindowCalls(Action close)
{
    private bool _inside, _leaving, _closed;

    /// <summary>What went wrong first. It waits until the window has closed.</summary>
    internal ExceptionDispatchInfo? Failure { get; private set; }

    internal void Run(Action step)
    {
        if (_leaving)
            return;
        bool outer = _inside;
        _inside = true;
        Try(step);
        _inside = outer;
        if (_leaving && !_inside)
            Close();
    }

    /// <summary>Closes the window as soon as nothing is being done for it.</summary>
    internal void Leave()
    {
        _leaving = true;
        if (!_inside)
            Close();
    }

    private void Close()
    {
        if (_closed)
            return;
        _closed = true;
        Try(close);
    }

    private void Try(Action step)
    {
        try { step(); }
        catch (Exception ex)
        {
            Failure ??= ExceptionDispatchInfo.Capture(ex);
            _leaving = true;
        }
    }
}
