using Engine.Platform;

namespace Demo.Phase2;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase2 — Kepler on rails, 1x to 1,000,000x"));
        loop.Run(new Phase2App(loop));
    }
}
