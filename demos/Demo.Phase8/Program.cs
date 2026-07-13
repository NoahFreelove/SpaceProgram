using Engine.Platform;

namespace Demo.Phase8;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase8 — staging, mass properties, burning up"));
        loop.Run(new Phase8App(loop));
    }
}
