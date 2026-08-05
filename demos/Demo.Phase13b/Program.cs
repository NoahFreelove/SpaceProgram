using Engine.Platform;

namespace Demo.Phase13b;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase13b — shatter Luna, ring flythrough, debris hit, meteor shower"));
        loop.Run(new Phase13bApp(loop));
    }
}
