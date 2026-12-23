using System;
using System.Collections.Generic;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>A window closes between two calls, never during one: "Quit" is pressed in the middle of drawing the button.</summary>
public sealed class WindowCallsTests
{
    private readonly List<string> _done = []; private readonly WindowCalls _calls;
    public WindowCallsTests() => _calls = new(() => _done.Add("closed"));

    [Fact]
    public void WhoeverAsksToLeaveIsHeardOutFirst()
    {
        _calls.Run(() => { _calls.Leave(); _calls.Leave(); _done.Add("drawn to the end"); }); Assert.Equal(["drawn to the end", "closed"], _done);
        _calls.Run(() => _done.Add("too late")); _calls.Leave(); Assert.Equal(2, _done.Count); Assert.Null(_calls.Failure);
    }

    [Fact]
    public void ACallWithinACallDoesNotCloseEither()
    {
        _calls.Run(() => { _calls.Run(_calls.Leave); _done.Add("outer"); }); Assert.Equal(["outer", "closed"], _done);
    }

    [Fact]
    public void OutsideOfACallItClosesAtOnce() { _calls.Leave(); Assert.Equal(["closed"], _done); }

    [Fact]
    public void AFailureClosesItAndTheFirstOneIsKept()
    {
        var calls = new WindowCalls(() => { _done.Add("closed"); throw new InvalidOperationException("closing"); }); calls.Run(() => throw new FormatException("step")); calls.Run(() => _done.Add("too late"));
        Assert.Equal(["closed"], _done); Assert.IsType<FormatException>(calls.Failure!.SourceException);
        calls = new(() => throw new InvalidOperationException("closing")); calls.Run(calls.Leave); Assert.IsType<InvalidOperationException>(calls.Failure!.SourceException);
    }
}
