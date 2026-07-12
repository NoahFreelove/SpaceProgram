using Engine.Platform;

namespace Demo.Phase4;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase4 — physics mode, burns, SOI handoff"));
        loop.Run(new Phase4App(loop));
    }
}
