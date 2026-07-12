using Engine.Platform;

namespace Demo.Phase0;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase0 — math foundation & fly camera"));
        loop.Run(new Phase0App(loop));
    }
}
