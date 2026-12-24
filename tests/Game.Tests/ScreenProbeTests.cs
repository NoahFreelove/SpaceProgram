using System;
using Xunit;

namespace Game.Tests;

/// <summary>There is one interface for the whole process, and tests that use it have to take turns.</summary>
public sealed class ScreenProbeTests
{
    /// <summary>This class does not take turns, on purpose.</summary>
    [Fact]
    public void ATestThatDoesNotTakeTurnsIsToldSo() =>
        Assert.Contains($"{nameof(ScreenProbeTests)} uses the interface", Assert.Throws<InvalidOperationException>(() => { using var probe = new ScreenProbe(); }).Message);
}
