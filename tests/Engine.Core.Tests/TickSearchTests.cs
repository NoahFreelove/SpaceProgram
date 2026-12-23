using System;
using Xunit;

namespace Engine.Core.Tests;

public class TickSearchTests
{
    private static (long? First, int Looks) Search(long begins, long ends, long hint, long patience = 4096)
    { int looks = 0; return (TickSearch.FirstInside(t => { looks++; return t >= begins && t < ends; }, hint, patience), looks); }

    /// <summary>The planner asks this some hundred times for one trip, and between two suns the hint lies weeks late.
    /// Going back by 256 ticks at a time took minutes for a craft coming in from outside.</summary>
    [Theory]
    [InlineData(1_000_000, 1_000_300)]
    [InlineData(1_000_000, 90_000_000)]
    [InlineData(123_456_789, 50_000_000_000)]
    [InlineData(0, 50_000_000_000)]
    public void AHintThatIsFarTooLateCostsAFewDozenLooks(long begins, long hint)
    {
        var (first, looks) = Search(begins, long.MaxValue, hint);
        Assert.Equal(begins, first); Assert.InRange(looks, 1, 100);
    }

    [Theory]
    [InlineData(500, 500)]
    [InlineData(500, 501)]
    [InlineData(500, 497)]
    [InlineData(500, 756)]
    [InlineData(500, 757)]
    [InlineData(1, 40)]
    public void ItIsAlwaysTheVeryFirstTick(long begins, long hint) => Assert.Equal(begins, Search(begins, 10_000, hint).First);

    [Fact]
    public void SomethingTooShortForAnyTickIsNotWaitedForForEver() => Assert.Equal((null, 11), Search(500, 500, 400, 10));
}
