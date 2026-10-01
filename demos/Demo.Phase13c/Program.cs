using System;
using Engine.Platform;

namespace Demo.Phase13c;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--check-particles")
        {
            var check = new WindowLoop(new WindowLoopOptions(Title: "Particle resolution regression", Width: 640, Height: 480));
            check.Run(new ParticleResolutionCheck(check)); return;
        }
        if (args.Length > 0 && args[0] != "--snapshot") { EncounterCapture.Run(args); return; }
        if (args.Length > 0 && args.Length != 3) throw new ArgumentException("--snapshot approach|aftermath|impact|sun|eclipse|total-eclipse|hazards output.png");
        var loop = new WindowLoop(new WindowLoopOptions(Title: "Phase 13c — worlds in collision"));
        loop.Run(new EncounterApp(loop, args.Length > 0 ? args[1] : null, args.Length > 0 ? args[2] : null));
    }
}
