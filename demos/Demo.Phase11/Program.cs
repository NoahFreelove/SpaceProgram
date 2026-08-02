using Engine.Platform;

namespace Demo.Phase11;

internal static class Program
{
    private static void Main()
    {
        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase11 — system authoring sandbox"));
        loop.Run(new Phase11App(loop));
    }
}
