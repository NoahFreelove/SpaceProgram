using System;
using System.Numerics;
using Engine.Core;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>
/// Phase 6 round 6 acceptance (e) and (f). Every test here runs on a SILENT
/// system — no device is opened, so the suite stays runnable on a machine
/// with no sound card and never grabs the developer's audio hardware.
/// Device-side behaviour is Noah's UAT, stated plainly in the queue entry
/// rather than faked here.
/// </summary>
public sealed class AudioSystemTests
{
    private static SoundData Mono() => new(8000, 1, new short[] { 0, 100, -100, 0 });

    private static SoundData Stereo() => new(8000, 2, new short[] { 0, 0, 100, -100 });

    /// <summary>
    /// Acceptance (a), through the PRODUCTION path this time. The earlier
    /// version of this claim only exercised <see cref="AudioScene"/> directly:
    /// review wf_185bdc54 replaced AudioSource.PushPlacement's body with the
    /// narrow-then-subtract catastrophe Invariant 2 exists to prevent — and
    /// with nothing at all — and the whole suite stayed green.
    /// </summary>
    [Fact]
    public void Update_PlacesSourcesRelativeToTheListener_BitwiseExactAtRealScale()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        var listener = new Vec3d(1e9, -1e9, 1e9);
        source.WorldPosition = listener + new Vec3d(5.0, 0.0, 0.0);
        audio.SetListener(listener, -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);
        audio.Update();

        Assert.Equal(BitConverter.SingleToInt32Bits(5f),
                     BitConverter.SingleToInt32Bits(source.LastPlacement.X));
        Assert.Equal(0f, source.LastPlacement.Y);
        Assert.Equal(0f, source.LastPlacement.Z);

        // The conversion the engine must never make.
        Assert.NotEqual(0f, source.LastPlacement.X);
        Assert.Equal(0f, (float)source.WorldPosition.X - (float)listener.X);
    }

    /// <summary>
    /// Placement cannot live in the property setters: a source that never moves
    /// still moves relative to a listener that does. This pins the reason
    /// <see cref="AudioSystem.Update"/> exists.
    /// </summary>
    [Fact]
    public void Update_MovingOnlyTheListener_RepositionsEverySource()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        source.WorldPosition = new Vec3d(1e11 + 30.0, 0.0, 0.0);
        audio.SetListener(new Vec3d(1e11, 0.0, 0.0), -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);
        audio.Update();
        float before = source.LastPlacement.X;

        audio.SetListener(new Vec3d(1e11 + 20.0, 0.0, 0.0), -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);
        audio.Update();

        Assert.Equal(30f, before);
        Assert.Equal(10f, source.LastPlacement.X);
    }

    /// <summary>Doppler input is the source velocity RELATIVE to the listener
    /// — all of the relative motion rides on the source (§37).</summary>
    [Fact]
    public void Update_PushesVelocityRelativeToTheListener()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        source.WorldVelocity = new Vec3d(29_784.7 + 12.0, 0.0, 0.0);
        audio.SetListener(Vec3d.Zero, -Vec3d.UnitZ, Vec3d.UnitY, new Vec3d(29_784.7, 0.0, 0.0));
        audio.Update();

        Assert.Equal(12f, source.LastVelocity.X);
    }

    /// <summary>A head-relative source has no world placement to compute.</summary>
    [Fact]
    public void Update_LeavesNonPositionalSourcesAtTheEar()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        source.Positional = false;
        source.WorldPosition = new Vec3d(1e11, 0.0, 0.0);
        audio.SetListener(Vec3d.Zero, -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);
        audio.Update();

        Assert.Equal(Vector3.Zero, source.LastPlacement);
    }

    [Fact]
    public void SilentSystem_ReportsWhyAndStaysUnavailable()
    {
        using var audio = AudioSystem.CreateSilent("no device on purpose");

        Assert.False(audio.IsAvailable);
        Assert.Equal("no device on purpose", audio.UnavailableReason);
        Assert.Equal("(none)", audio.DeviceName);
    }

    /// <summary>
    /// Acceptance (e): a game written against this API must not need a
    /// try/catch or an <c>if (audio.IsAvailable)</c> around every call.
    /// </summary>
    [Fact]
    public void SilentSystem_EveryOperationIsANoOp()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using Sound sound = audio.CreateSound(Mono());
        using AudioSource source = audio.CreateSource();

        source.WorldPosition = new Vec3d(1e11, 0.0, 0.0);
        source.WorldVelocity = new Vec3d(7800.0, 0.0, 0.0);
        source.Gain = 0.5f;
        source.Pitch = 1.5f;
        source.Looping = true;
        audio.MasterGain = 0.25f;
        audio.DopplerFactor = 1f;
        audio.SpeedOfSound = 20_000.0;
        audio.SetListener(new Vec3d(1e11, 0.0, 0.0), -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);

        source.Play(sound);
        audio.Update();
        source.Pause();
        source.Resume();
        source.Stop();

        // Nothing can be playing, because nothing can play.
        Assert.Equal(AudioPlayback.Stopped, source.State);
        Assert.Same(sound, source.Current);

        // Values still round-trip so UI bound to them reads correctly.
        Assert.Equal(0.5f, source.Gain);
        Assert.Equal(1.5f, source.Pitch);
        Assert.True(source.Looping);
        Assert.Equal(0.25f, audio.MasterGain);
        Assert.Equal(1f, audio.DopplerFactor);
        Assert.Equal(20_000.0, audio.SpeedOfSound);
        Assert.Equal(new Vec3d(1e11, 0.0, 0.0), audio.ListenerPosition);
    }

    /// <summary>
    /// Acceptance (f): OpenAL spatializes mono only. Playing stereo on a
    /// positional source would silently ignore its position, so it is refused
    /// with the fix named in the message.
    /// </summary>
    [Fact]
    public void PositionalSource_RefusesStereo_AndNamesToMono()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using Sound stereo = audio.CreateSound(Stereo());
        using AudioSource source = audio.CreateSource();

        Assert.True(source.Positional);
        var error = Assert.Throws<ArgumentException>(() => source.Play(stereo));
        Assert.Contains("ToMono", error.Message);
        Assert.Null(source.Current);
    }

    [Fact]
    public void NonPositionalSource_AcceptsStereo()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using Sound stereo = audio.CreateSound(Stereo());
        using AudioSource source = audio.CreateSource();

        source.Positional = false;
        source.Play(stereo);

        Assert.Same(stereo, source.Current);
    }

    [Fact]
    public void MakingASourcePositionalWhileStereoIsAttached_Throws()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using Sound stereo = audio.CreateSound(Stereo());
        using AudioSource source = audio.CreateSource();

        source.Positional = false;
        source.Play(stereo);

        Assert.Throws<ArgumentException>(() => source.Positional = true);
        Assert.False(source.Positional);
    }

    [Fact]
    public void SourceDefaults_MatchTheDocumentedDistanceModel()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        Assert.Equal(10.0, source.ReferenceDistance);
        Assert.Equal(1e9, source.MaxDistance);
        Assert.Equal(1.0, source.RolloffFactor);
        Assert.Equal(1f, source.Gain);
        Assert.Equal(1f, source.Pitch);
        Assert.False(source.Looping);
    }

    /// <summary>Doppler is OFF by default: at orbital speeds AL's ratio is
    /// degenerate, so the engine ships a neutral default (PRECISION.md §37).</summary>
    [Fact]
    public void SystemDefaults_LeaveDopplerOffAndSpeedOfSoundAtSeaLevelAir()
    {
        using var audio = AudioSystem.CreateSilent("headless test");

        Assert.Equal(0f, audio.DopplerFactor);
        Assert.Equal(343.0, audio.SpeedOfSound);
        Assert.Equal(1f, audio.MasterGain);
    }

    [Fact]
    public void OutOfRangeMixingValues_Throw()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        Assert.Throws<ArgumentOutOfRangeException>(() => audio.MasterGain = -0.01f);
        Assert.Throws<ArgumentOutOfRangeException>(() => audio.DopplerFactor = -1f);
        Assert.Throws<ArgumentOutOfRangeException>(() => audio.SpeedOfSound = 0.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Gain = -1f);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Pitch = 0f);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.ReferenceDistance = 0.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.MaxDistance = -1.0);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.RolloffFactor = -1.0);
    }

    [Fact]
    public void CreateSound_ValidatesTheData()
    {
        using var audio = AudioSystem.CreateSilent("headless test");

        Assert.Throws<ArgumentException>(() => audio.CreateSound(new SoundData(0, 1, new short[] { 1 })));
        Assert.Throws<ArgumentException>(() => audio.CreateSound(new SoundData(8000, 3, new short[] { 1, 2, 3 })));
        Assert.Throws<ArgumentException>(() => audio.CreateSound(new SoundData(8000, 2, new short[] { 1, 2, 3 })));
    }

    [Fact]
    public void DisposedSystem_RefusesNewResourcesAndReportsUnavailable()
    {
        var audio = AudioSystem.CreateSilent("headless test");
        audio.Dispose();

        Assert.False(audio.IsAvailable);
        Assert.Throws<ObjectDisposedException>(() => audio.CreateSound(Mono()));
        Assert.Throws<ObjectDisposedException>(audio.CreateSource);
        audio.Dispose();   // idempotent
    }

    /// <summary>Disposing the system releases the sources and sounds it
    /// handed out — their device handles die with the context.</summary>
    /// <summary>
    /// After the system is disposed its device handles are gone, so nothing
    /// may reach OpenAL. On a real device the first version of this code
    /// SEGFAULTED the process here (review wf_185bdc54); the silent path
    /// pins the shape of the fix, and the device suite pins the crash itself.
    /// </summary>
    [Fact]
    public void DisposedSystem_LeavesItsSourcesInertRatherThanTouchingTheDevice()
    {
        var audio = AudioSystem.CreateSilent("headless test");
        AudioSource source = audio.CreateSource();
        audio.Dispose();

        source.Gain = 0.5f;
        source.Pitch = 2f;
        source.Looping = true;
        source.Positional = false;
        source.Stop();
        source.Pause();
        source.Resume();

        Assert.Equal(AudioPlayback.Stopped, source.State);
        source.Dispose();
    }

    [Fact]
    public void DisposingTheSystem_DisposesItsSourcesAndSounds()
    {
        var audio = AudioSystem.CreateSilent("headless test");
        Sound sound = audio.CreateSound(Mono());
        AudioSource source = audio.CreateSource();

        audio.Dispose();

        Assert.Throws<ObjectDisposedException>(() => source.Play(sound));
        sound.Dispose();     // idempotent after the system took it down
        source.Dispose();
    }

    [Fact]
    public void UpdateOnASilentSystem_DoesNothingAndDoesNotThrow()
    {
        using var audio = AudioSystem.CreateSilent("headless test");
        using AudioSource source = audio.CreateSource();

        source.WorldPosition = new Vec3d(1e11, 5.0, 0.0);
        audio.SetListener(new Vec3d(1e11, 0.0, 0.0), -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);
        audio.Update();
        audio.Update();

        Assert.Equal(AudioPlayback.Stopped, source.State);
    }
}
