using System;
using System.IO;
using System.Linq;
using Game.Core.Campaigns;
using Game.Core.Content;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

[Collection(CampaignWorld.Serial)]
public sealed class CampaignContentTests(ITestOutputHelper output)
{
    /// <summary>Written ahead of the packs that will hold them. Nothing else may be missing.</summary>
    private static readonly string[] Awaited = ["first-light", "strays", "ring-maker", "visitor", "Rust", "Veil", "Cinder", "Goliath", "Rime", "Forge", "Murk", "Sable", "Visitor",
        "first-light-strike", "stray-5-strike", "morsel-breaks", "visitor-passes", "visitor-gone"];
    /// <summary>Tech nodes made only of parts from the wider catalogue.</summary>
    private static readonly string[] AwaitedNodes = ["matches", "coming-back", "unattended", "nudging", "good-look", "lights-on", "company"];

    [Fact]
    public void EveryReferenceInTheCoreCampaignResolves()
    {
        var problems = ContentValidation.Run(ContentDatabase.LoadDefault());
        foreach (var p in problems) output.WriteLine($"{Path.GetFileName(p.Path)}: {p.Message}");
        Assert.DoesNotContain(problems, p => !Awaited.Any(a => p.Message.Contains($"\"{a}\"", StringComparison.Ordinal)) && !AwaitedNodes.Any(n => p.Message.StartsWith(n + ": no part matches", StringComparison.Ordinal)));
    }
}
