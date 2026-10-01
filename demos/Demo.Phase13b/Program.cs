using Engine.Platform;

namespace Demo.Phase13b;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            PerformanceCapture.Run(args);
            return;
        }
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase13b — shatter Luna, ring flythrough, debris hit, meteor shower"));
        loop.Run(new Phase13bApp(loop));
    }
}
