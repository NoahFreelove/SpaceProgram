using Engine.Platform;

namespace Demo.Phase10;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase10 — attitude dynamics & mass properties"));
        loop.Run(new Phase10App(loop));
    }
}
