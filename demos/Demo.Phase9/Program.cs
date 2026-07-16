using Engine.Platform;

namespace Demo.Phase9;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase9 — chunked LOD sphere, grounded architecture test"));
        loop.Run(new Phase9App(loop));
    }
}
