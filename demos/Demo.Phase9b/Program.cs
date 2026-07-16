using Engine.Platform;

namespace Demo.Phase9b;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase9b — terrain, sea level, landing on topology"));
        loop.Run(new Phase9bApp(loop));
    }
}
