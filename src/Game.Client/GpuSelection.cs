using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Game.Client;

/// <summary>Asks for the fast GPU on Linux machines that have two.</summary>
/// <remarks>Desktops usually run on the integrated GPU and hand it to every program that does not
/// ask, which costs this game a factor of thirty. The drivers read the request from the native
/// environment when they load, so it has to be made before the first window and through libc:
/// <see cref="Environment.SetEnvironmentVariable(string, string?)"/> changes only .NET's own copy.</remarks>
internal static partial class GpuSelection
{
    private const string Offload = "__NV_PRIME_RENDER_OFFLOAD", GlxVendor = "__GLX_VENDOR_LIBRARY_NAME";
    /// <summary>Set by the player, the launcher or the desktop; any of these means the choice is already made.</summary>
    private static readonly string[] Choices = [Offload, GlxVendor, "DRI_PRIME", "__EGL_VENDOR_LIBRARY_FILENAMES"];

    internal static void PreferFast()
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var (name, value) in Request(Environment.GetEnvironmentVariable, File.Exists("/proc/driver/nvidia/version"), RenderNodes()))
            _ = SetEnv(name, value, 0);
    }

    /// <summary>What to add to the environment. Only NVIDIA needs it spelled out: Mesa picks between
    /// its own GPUs through the desktop entry's PrefersNonDefaultGPU, and DRI_PRIME=1 means "the
    /// other one", which on a desktop PC is the slow one.</summary>
    internal static (string Name, string Value)[] Request(Func<string, string?> environment, bool nvidia, int renderNodes)
    {
        if (!nvidia || renderNodes < 2 || Choices.Any(name => !string.IsNullOrEmpty(environment(name)))) return [];
        return environment("XDG_SESSION_TYPE") == "x11" ? [(Offload, "1"), (GlxVendor, "nvidia")] : [(Offload, "1")];
    }

    private static int RenderNodes()
    {
        try { return Directory.GetFiles("/dev/dri", "renderD*").Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnv(string name, string value, int overwrite);
}
