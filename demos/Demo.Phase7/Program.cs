using Engine.Platform;

namespace Demo.Phase7;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase7 — atmospheres, rotation, landing"));
        loop.Run(new Phase7App(loop));
    }
}
