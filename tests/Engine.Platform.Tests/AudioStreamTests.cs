using System;
using System.Threading;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>
/// Streaming playback. The device half only runs under <c>ALSOFT_DRIVERS=null</c>, OpenAL Soft's
/// backend that plays into nothing, so the suite never makes a sound.
/// </summary>
/// <remarks>OpenAL has one current context per process, so another test closing its own device
/// would starve a running stream. Hence no parallelism here.</remarks>
[CollectionDefinition("Audio stream", DisableParallelization = true)]
public sealed class AudioStreamCollection;

[Collection("Audio stream")]
public sealed class AudioStreamTests
{
    [Fact]
    public void SilentSystem_NeverAsksForAudio()
    {
        int calls = 0;
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioStream stream = audio.CreateStream(48000, 2, _ => calls++);
        Thread.Sleep(30);
        Assert.False(stream.IsRunning); Assert.Null(stream.Fault); Assert.Equal(0, calls);
    }

    [Fact]
    public void CreateStream_RejectsNonsense()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        Assert.Throws<ArgumentNullException>(() => audio.CreateStream(48000, 2, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => audio.CreateStream(0, 2, _ => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => audio.CreateStream(48000, 3, _ => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => audio.CreateStream(48000, 2, _ => { }, bufferCount: 1));
        audio.Dispose();
        Assert.Throws<ObjectDisposedException>(() => audio.CreateStream(48000, 2, _ => { }));
    }

    [Fact]
    public void NullBackend_RefillsAtTheSampleRate_AndSurvivesDisposalAndFaults()
    {
        if (Environment.GetEnvironmentVariable("ALSOFT_DRIVERS") != "null") return;
        long frames = 0;
        var audio = AudioSystem.Create(); Assert.True(audio.IsAvailable, audio.UnavailableReason);
        AudioStream stream = audio.CreateStream(48000, 2, block => Interlocked.Add(ref frames, block.Length / 2));
        Thread.Sleep(1000);
        Assert.InRange(Interlocked.Read(ref frames), 40000, 62000); Assert.True(stream.IsRunning); Assert.True(stream.UnderrunCount <= 1);

        AudioStream broken = audio.CreateStream(48000, 1, _ => throw new InvalidOperationException("synth bug"));
        Thread.Sleep(100);
        Assert.IsType<InvalidOperationException>(broken.Fault); Assert.False(broken.IsRunning); Assert.True(stream.IsRunning);

        audio.Dispose(); long after = Interlocked.Read(ref frames); Thread.Sleep(60);
        Assert.Equal(after, Interlocked.Read(ref frames)); Assert.False(stream.IsRunning); stream.Dispose();
    }
}
