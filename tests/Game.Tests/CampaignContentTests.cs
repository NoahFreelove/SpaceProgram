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
    [Fact]
    public void EveryReferenceInTheCoreCampaignResolves()
    {
        var problems = ContentValidation.Run(ContentDatabase.LoadDefault());
        foreach (var p in problems) output.WriteLine($"{Path.GetFileName(p.Path)}: {p.Message}");
        Assert.Empty(problems);
    }
}
