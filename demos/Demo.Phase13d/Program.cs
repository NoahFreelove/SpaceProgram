using System;
using Engine.Platform;

namespace Demo.Phase13d;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--verify") { ScenarioCapture.Run(args); return; }
        if (args.Length != 0 && !(args.Length == 3 && args[0] is "--snapshot" or "--snapshot-high"))
            throw new ArgumentException("Use --verify [report.json], --snapshot seconds output.png, or --snapshot-high seconds output.png.");
        var loop = new WindowLoop(new WindowLoopOptions(Title: "Phase 13d — authored encounters"));
        loop.Run(new ScenarioApp(loop, args.Length == 3 ? double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : null, args.Length == 3 ? args[2] : null, args.Length > 0 && args[0] == "--snapshot-high"));
    }
}
