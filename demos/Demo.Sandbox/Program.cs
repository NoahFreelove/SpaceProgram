using System;
using Engine.Platform;

namespace Demo.Sandbox;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--verify-mission") { Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(MissionVerification.Run(true))); return; }
        if (args.Length == 1 && args[0] == "--verify") { SandboxVerification.Run(); return; }
        if (args.Length != 0) throw new ArgumentException("Use --verify, --verify-mission, or no arguments for the flight sandbox.");
        var loop = new WindowLoop(new(Title: "Space Program — flight sandbox"));
        loop.Run(new SandboxApp(loop));
    }
}
