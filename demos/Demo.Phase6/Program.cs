using System;
using System.IO;
using Engine.Platform;
using Engine.Rendering;

namespace Demo.Phase6;

internal static class Program
{
    private static int Main(string[] args)
    {
        // No argument: author the sample rocket next to the executable on
        // first run, then load it through the SAME public path a user's
        // file would take. With an argument: load that file instead.
        string path;
        if (args.Length > 0)
        {
            path = args[0];
        }
        else
        {
            path = Path.Combine(AppContext.BaseDirectory, "sample-vessel.glb");
            if (!File.Exists(path))
                SampleVessel.WriteTo(path);
        }

        LoadedModel model;
        try
        {
            model = GltfMeshLoader.Load(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"Could not load '{path}': {e.Message}");
            return 1;
        }

        var loop = new WindowLoop(new WindowLoopOptions(
            Title: "Demo.Phase6 — glTF mesh loading"));
        loop.Run(new Phase6App(loop, model, path));
        return 0;
    }
}
