using System;
using Engine.Platform;

namespace Demo.Phase4;

internal static class Program
{
    /// <summary>
    /// <c>--no-audio</c> skips opening the audio device (a machine without one
    /// does not need the flag — the engine falls back to a silent system on
    /// its own; the flag is for capture runs and for muting the demo outright).
    /// </summary>
    private static void Main(string[] args)
    {
        bool audio = Array.IndexOf(args, "--no-audio") < 0;
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase4 — physics mode, burns, SOI handoff"));
        loop.Run(new Phase4App(loop, audio));
    }
}
