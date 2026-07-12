using Engine.Platform;

namespace Demo.Phase1;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase1 — renderer core & the architecture test"));
        loop.Run(new Phase1App(loop));
    }
}
