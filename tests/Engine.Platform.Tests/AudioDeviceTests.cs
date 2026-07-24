using System;
using Engine.Core;
using Engine.Platform;
using Xunit;

namespace Engine.Platform.Tests;

/// <summary>
/// The three defects review wf_185bdc54 found on REAL hardware — a retrigger
/// that threw, post-dispose calls that segfaulted the process, and stale AL
/// errors blamed on the next innocent call. None of them can happen on a
/// silent system, so unlike the rest of the suite these tests call
/// <see cref="AudioSystem.Create"/> and open the machine's audio device.
/// </summary>
/// <remarks>
/// <para>
/// Stated plainly: on a machine with NO audio device these tests still pass,
/// but only trivially — every call becomes a documented no-op. They are
/// decisive on a machine that has one, which is where the bugs were found and
/// where Noah runs the demos. (This is a deliberate change from round 6's
/// first draft, which promised the suite never opens the device; flagged in
/// docs/REVIEW-QUEUE.md.)
/// </para>
/// <para>
/// <see cref="AudioSystem.MasterGain"/> is zeroed first so running the tests
/// makes no noise.
/// </para>
/// </remarks>
public sealed class AudioDeviceTests
{
    private static AudioSystem OpenMuted()
    {
        var audio = AudioSystem.Create();
        audio.MasterGain = 0f;
        return audio;
    }

    private static SoundData Blip()
    {
        short[] samples = new short[4410];      // 0.1 s at 44.1 kHz
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(8000 * Math.Sin(2.0 * Math.PI * 440.0 * i / 44100.0));
        return new SoundData(44100, 1, samples);
    }

    /// <summary>
    /// Restarting a one-shot is the most ordinary thing a game does with a
    /// sound. OpenAL rejects AL_BUFFER on a PLAYING or PAUSED source, so
    /// without an internal stop this threw AL_INVALID_OPERATION and took the
    /// demo down at its second transition beep.
    /// </summary>
    [Fact]
    public void RetriggeringASourceWhilePlaying_DoesNotThrow()
    {
        using var audio = OpenMuted();
        using Sound sound = audio.CreateSound(Blip());
        using AudioSource source = audio.CreateSource();

        source.Play(sound);
        source.Play(sound);          // was: InvalidOperationException (AL_INVALID_OPERATION)
        source.Pause();
        source.Play(sound);          // and again from PAUSED
        source.Stop();
    }

    /// <summary>
    /// After Dispose the AL context is destroyed; anything still holding a
    /// source used to call into freed memory and SEGFAULT the process — a
    /// crash no try/catch can see, in a class whose contract is "audio
    /// failures never take the application down".
    /// </summary>
    [Fact]
    public void TouchingSourcesAfterTheSystemIsDisposed_IsInert()
    {
        var audio = OpenMuted();
        Sound sound = audio.CreateSound(Blip());
        AudioSource source = audio.CreateSource();
        source.Play(sound);

        audio.Dispose();

        source.Gain = 0.25f;
        source.Pitch = 1.5f;
        source.Looping = true;
        source.Positional = false;
        source.WorldPosition = new Vec3d(1e11, 0.0, 0.0);
        source.Stop();
        source.Pause();
        source.Resume();
        Assert.Equal(AudioPlayback.Stopped, source.State);

        source.Dispose();
        sound.Dispose();
        audio.Dispose();
    }

    /// <summary>
    /// AL's error slot is sticky. Deleting a buffer that a source still holds
    /// is an AL error by the spec — and it used to be reported later, against
    /// whichever innocent call happened to be the next checked one.
    /// </summary>
    [Fact]
    public void AStaleAlError_IsNotBlamedOnTheNextCall()
    {
        using var audio = OpenMuted();
        using AudioSource source = audio.CreateSource();
        Sound doomed = audio.CreateSound(Blip());

        // Everything the second half needs is built BEFORE the provocation:
        // CreateSound/CreateSource drain the error slot themselves, so an
        // intervening call would mask what this test is about.
        using Sound replacement = audio.CreateSound(Blip());
        using AudioSource another = audio.CreateSource();

        source.Play(doomed);
        doomed.Dispose();            // deleting an in-use buffer: AL_INVALID_OPERATION

        // The next checked operation must succeed on its own merits.
        another.Play(replacement);
    }

    /// <summary>
    /// The whole path on real hardware at real scale: upload, place 12 m from
    /// a listener 1e11 m from the world origin, push, play.
    /// </summary>
    [Fact]
    public void TheFullPath_RunsAtRealScale()
    {
        using var audio = OpenMuted();
        using Sound sound = audio.CreateSound(Blip());
        using AudioSource source = audio.CreateSource();

        var listener = new Vec3d(1e11, 0.0, 0.0);
        source.WorldPosition = listener + new Vec3d(12.0, 0.0, 0.0);
        audio.SetListener(listener, -Vec3d.UnitZ, Vec3d.UnitY, Vec3d.Zero);
        audio.Update();
        source.Play(sound);

        Assert.Equal(12f, source.LastPlacement.X);
        Assert.Equal(audio.IsAvailable ? AudioPlayback.Playing : AudioPlayback.Stopped, source.State);

        source.Stop();
    }
}
