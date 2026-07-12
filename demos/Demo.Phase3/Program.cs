using Engine.Platform;

namespace Demo.Phase3;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase3 — map view & orbit lines"));
        loop.Run(new Phase3App(loop));
    }
}
