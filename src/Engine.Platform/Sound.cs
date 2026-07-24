using System;

namespace Engine.Platform;

/// <summary>
/// PCM data uploaded to the audio device, ready to be played by any number of
/// <see cref="AudioSource"/>s. Created by
/// <see cref="AudioSystem.CreateSound"/> — the constructor is internal because
/// a sound is meaningless without the device that owns it (the same pattern as
/// <c>Mesh</c> and <c>Texture2D</c> in Engine.Rendering).
/// </summary>
public sealed class Sound : IDisposable
{
    private readonly AudioSystem _system;
    private bool _disposed;

    internal Sound(AudioSystem system, uint handle, int channelCount, double durationSeconds)
    {
        _system = system;
        Handle = handle;
        ChannelCount = channelCount;
        DurationSeconds = durationSeconds;
    }

    /// <summary>The AL buffer name, or 0 when the system is silent.</summary>
    internal uint Handle { get; }

    /// <summary>1 (mono) or 2 (stereo). Only mono can be positioned in space —
    /// see <see cref="AudioSource.Play"/>.</summary>
    public int ChannelCount { get; }

    /// <summary>Playing time in seconds at pitch 1.</summary>
    public double DurationSeconds { get; }

    /// <summary>
    /// Releases the device buffer. Stop any source still playing this sound
    /// first: deleting a buffer that is attached to a playing source is an
    /// OpenAL error.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // ActiveAl is null once the system is disposed, so a Sound outliving
        // its device cannot call into a destroyed context.
        if (Handle != 0) _system.ActiveAl?.DeleteBuffer(Handle);
        _system.Forget(this);
    }
}
