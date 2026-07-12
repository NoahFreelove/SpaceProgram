using Engine.Platform;

namespace Demo.Phase5;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase5 — save/load, exact-tick events, maneuver nodes"));
        loop.Run(new Phase5App(loop));
    }
}
