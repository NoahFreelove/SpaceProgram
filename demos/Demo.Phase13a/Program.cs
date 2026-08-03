using Engine.Platform;

namespace Demo.Phase13a;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase13a — impact, crater formation, land in it"));
        loop.Run(new Phase13aApp(loop));
    }
}
