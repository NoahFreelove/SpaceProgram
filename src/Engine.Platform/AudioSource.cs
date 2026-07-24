using System;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenAL;

namespace Engine.Platform;

/// <summary>What a source is doing right now.</summary>
public enum AudioPlayback
{
    /// <summary>Not playing: never started, finished, or stopped.</summary>
    Stopped,

    /// <summary>Producing sound.</summary>
    Playing,

    /// <summary>Paused; <see cref="AudioSource.Resume"/> continues from the
    /// same offset.</summary>
    Paused,
}

/// <summary>
/// One voice: a place in the world that a <see cref="Sound"/> comes out of.
/// World position and velocity are doubles (Invariant 1) and reach the device
/// only as listener-relative floats, via <see cref="AudioScene"/>.
/// </summary>
/// <remarks>
/// Distances are in metres (Invariant 8). Gain and pitch are dimensionless and
/// float, because they are presentation values that never enter world space.
/// </remarks>
public sealed class AudioSource : IDisposable
{
    private readonly AudioSystem _system;
    private readonly uint _handle;

    private Sound? _sound;
    private bool _positional = true;
    private float _gain = 1f;
    private float _pitch = 1f;
    private bool _looping;
    private double _referenceDistance = 10.0;
    private double _maxDistance = 1e9;
    private double _rolloffFactor = 1.0;
    private bool _disposed;

    internal AudioSource(AudioSystem system, uint handle)
    {
        _system = system;
        _handle = handle;

        if (system.ActiveAl is { } al && _handle != 0)
        {
            al.SetSourceProperty(_handle, SourceBoolean.SourceRelative, false);
            al.SetSourceProperty(_handle, SourceFloat.ReferenceDistance, (float)_referenceDistance);
            al.SetSourceProperty(_handle, SourceFloat.MaxDistance, (float)_maxDistance);
            al.SetSourceProperty(_handle, SourceFloat.RolloffFactor, (float)_rolloffFactor);
        }
    }

    /// <summary>Where the sound is, in world space (metres).</summary>
    public Vec3d WorldPosition { get; set; } = Vec3d.Zero;

    /// <summary>How fast it is moving, in world space (m/s). Used only when
    /// <see cref="AudioSystem.DopplerFactor"/> is non-zero.</summary>
    public Vec3d WorldVelocity { get; set; } = Vec3d.Zero;

    /// <summary>
    /// True (default): the sound sits at <see cref="WorldPosition"/>, panned
    /// and attenuated by distance. False: it plays at the listener's head with
    /// no attenuation — UI clicks, music, ambience.
    /// </summary>
    /// <exception cref="ArgumentException">Set to true while a stereo sound is
    /// attached — stereo cannot be spatialized.</exception>
    public bool Positional
    {
        get => _positional;
        set
        {
            if (value && _sound is { ChannelCount: not 1 })
                throw new ArgumentException(
                    "a positional source needs a mono sound; call SoundData.ToMono() before AudioSystem.CreateSound",
                    nameof(value));

            _positional = value;
            if (_system.ActiveAl is { } al && _handle != 0)
            {
                al.SetSourceProperty(_handle, SourceBoolean.SourceRelative, !value);
                if (!value) al.SetSourceProperty(_handle, SourceVector3.Position, 0f, 0f, 0f);
            }
        }
    }

    /// <summary>Per-source gain, ≥ 0, default 1.</summary>
    public float Gain
    {
        get => _gain;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _gain = value;
            if (_system.ActiveAl is { } al && _handle != 0) al.SetSourceProperty(_handle, SourceFloat.Gain, value);
        }
    }

    /// <summary>Playback rate multiplier, &gt; 0, default 1. Doubling the
    /// pitch doubles both the frequency and the playback speed.</summary>
    public float Pitch
    {
        get => _pitch;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _pitch = value;
            if (_system.ActiveAl is { } al && _handle != 0) al.SetSourceProperty(_handle, SourceFloat.Pitch, value);
        }
    }

    /// <summary>Whether playback restarts at the end. Default false.</summary>
    public bool Looping
    {
        get => _looping;
        set
        {
            _looping = value;
            if (_system.ActiveAl is { } al && _handle != 0) al.SetSourceProperty(_handle, SourceBoolean.Looping, value);
        }
    }

    /// <summary>Distance in metres at which the sound plays at full
    /// <see cref="Gain"/>; halving distance below it does not get louder.
    /// Default 10 m.</summary>
    public double ReferenceDistance
    {
        get => _referenceDistance;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _referenceDistance = value;
            if (_system.ActiveAl is { } al && _handle != 0) al.SetSourceProperty(_handle, SourceFloat.ReferenceDistance, (float)value);
        }
    }

    /// <summary>Distance in metres past which attenuation stops changing
    /// (the "clamped" in inverse-distance-clamped). Default 1e9 m.</summary>
    public double MaxDistance
    {
        get => _maxDistance;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxDistance = value;
            if (_system.ActiveAl is { } al && _handle != 0) al.SetSourceProperty(_handle, SourceFloat.MaxDistance, (float)value);
        }
    }

    /// <summary>How fast gain falls with distance; 0 disables attenuation.
    /// Default 1.</summary>
    public double RolloffFactor
    {
        get => _rolloffFactor;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _rolloffFactor = value;
            if (_system.ActiveAl is { } al && _handle != 0) al.SetSourceProperty(_handle, SourceFloat.RolloffFactor, (float)value);
        }
    }

    /// <summary>The sound currently attached, or null.</summary>
    public Sound? Current => _sound;

    /// <summary>
    /// Attaches <paramref name="sound"/> and starts it from the beginning.
    /// </summary>
    /// <exception cref="ArgumentException">A stereo sound on a
    /// <see cref="Positional"/> source: OpenAL spatializes mono only, and
    /// playing it unspatialized would silently ignore the source's position.
    /// Call <see cref="SoundData.ToMono"/> before uploading.</exception>
    public void Play(Sound sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_positional && sound.ChannelCount != 1)
            throw new ArgumentException(
                $"a positional source needs a mono sound, got {sound.ChannelCount} channels; " +
                "call SoundData.ToMono() before AudioSystem.CreateSound, or set Positional = false",
                nameof(sound));

        _sound = sound;
        if (_system.ActiveAl is not { } al || _handle == 0) return;

        // Stop first: OpenAL rejects AL_BUFFER on a source that is PLAYING or
        // PAUSED, so retriggering a one-shot (the demo's transition beep) used
        // to raise AL_INVALID_OPERATION and take the app down with it
        // (review wf_185bdc54). alSourceStop is legal from every state.
        _system.ClearAlError();
        al.SourceStop(_handle);
        al.SetSourceProperty(_handle, SourceInteger.Buffer, (int)sound.Handle);
        al.SourcePlay(_handle);
        _system.ThrowOnAlError("starting playback");
    }

    /// <summary>Pauses at the current offset.</summary>
    public void Pause()
    {
        if (_system.ActiveAl is { } al && _handle != 0) al.SourcePause(_handle);
    }

    /// <summary>Continues a paused source. A stopped source restarts from the
    /// beginning (OpenAL's own semantics).</summary>
    public void Resume()
    {
        if (_system.ActiveAl is { } al && _handle != 0) al.SourcePlay(_handle);
    }

    /// <summary>Stops and rewinds to the beginning.</summary>
    public void Stop()
    {
        if (_system.ActiveAl is { } al && _handle != 0) al.SourceStop(_handle);
    }

    /// <summary>
    /// What the device says the source is doing. A silent system always
    /// reports <see cref="AudioPlayback.Stopped"/> — nothing is playing,
    /// because nothing can.
    /// </summary>
    public AudioPlayback State
    {
        get
        {
            if (_system.ActiveAl is not { } al || _handle == 0) return AudioPlayback.Stopped;
            al.GetSourceProperty(_handle, GetSourceInteger.SourceState, out int state);
            return (SourceState)state switch
            {
                SourceState.Playing => AudioPlayback.Playing,
                SourceState.Paused => AudioPlayback.Paused,
                _ => AudioPlayback.Stopped,
            };
        }
    }

    /// <summary>
    /// The listener-relative position last handed to the device, in metres —
    /// the output of the one double→float conversion (Invariant 2). Exposed so
    /// that conversion is observable without opening a device, and so a debug
    /// overlay can show where a sound actually ended up. Zero for a
    /// non-positional source, which plays at the ear by definition.
    /// </summary>
    public Vector3 LastPlacement { get; private set; }

    /// <summary>The listener-relative velocity last handed to the device, in
    /// m/s — doppler's actual input (§37).</summary>
    public Vector3 LastVelocity { get; private set; }

    /// <summary>
    /// Converts world position and velocity into the listener-relative floats
    /// the device wants. Called by <see cref="AudioSystem.Update"/> once per
    /// frame — never by the property setters, because every source's placement
    /// changes when the listener moves.
    /// </summary>
    /// <remarks>
    /// The conversion runs even on a silent system (it is cheap, and it keeps
    /// the placement path identical with and without hardware — which is what
    /// makes it testable at all).
    /// </remarks>
    internal void PushPlacement(in Vec3d listenerPosition, in Vec3d listenerVelocity)
    {
        if (!_positional)
        {
            LastPlacement = Vector3.Zero;
            LastVelocity = Vector3.Zero;
            return;
        }

        LastPlacement = AudioScene.ListenerRelativePosition(WorldPosition, listenerPosition);
        LastVelocity = AudioScene.RelativeVelocity(WorldVelocity, listenerVelocity);

        AL? al = _system.ActiveAl;
        if (al is null || _handle == 0) return;

        al.SetSourceProperty(_handle, SourceVector3.Position, LastPlacement.X, LastPlacement.Y, LastPlacement.Z);
        al.SetSourceProperty(_handle, SourceVector3.Velocity, LastVelocity.X, LastVelocity.Y, LastVelocity.Z);
    }

    /// <summary>Stops the voice and releases it.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_system.ActiveAl is { } al && _handle != 0)
        {
            al.SourceStop(_handle);
            al.SetSourceProperty(_handle, SourceInteger.Buffer, 0);
            al.DeleteSource(_handle);
        }

        _sound = null;
        _system.Forget(this);
    }
}
