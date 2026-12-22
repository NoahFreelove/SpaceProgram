using System.Collections.Generic;
using Game.Client;
using Xunit;

namespace Game.Tests;

public class GpuSelectionTests
{
    private static (string Name, string Value)[] Ask(bool nvidia, int nodes, params (string Key, string Value)[] set)
    {
        var environment = new Dictionary<string, string>(); foreach (var (key, value) in set) environment[key] = value;
        return GpuSelection.Request(name => environment.GetValueOrDefault(name), nvidia, nodes);
    }

    [Fact]
    public void Two_gpus_with_nvidia_ask_for_the_fast_one() =>
        Assert.Equal([("__NV_PRIME_RENDER_OFFLOAD", "1")], Ask(true, 2, ("XDG_SESSION_TYPE", "wayland")));

    [Fact]
    public void X11_also_needs_the_glx_vendor() =>
        Assert.Contains(("__GLX_VENDOR_LIBRARY_NAME", "nvidia"), Ask(true, 2, ("XDG_SESSION_TYPE", "x11")));

    [Fact]
    public void A_single_gpu_or_another_vendor_is_left_alone()
    {
        Assert.Empty(Ask(true, 1));
        Assert.Empty(Ask(false, 2));
    }

    [Theory, InlineData("DRI_PRIME", "0"), InlineData("__NV_PRIME_RENDER_OFFLOAD", "0"), InlineData("__GLX_VENDOR_LIBRARY_NAME", "mesa")]
    public void An_existing_choice_wins(string name, string value) => Assert.Empty(Ask(true, 2, (name, value)));
}
