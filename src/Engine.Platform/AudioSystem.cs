using System;
using System.Collections.Generic;
using Engine.Core;
using Silk.NET.OpenAL;

namespace Engine.Platform;

/// <summary>
/// The audio device: buffer and source factory, listener pose, and the global
/// mixing knobs. Audio lives in Engine.Platform because it is an OS resource
/// like the window and the input devices; <c>Engine.Sim</c> cannot reference
/// this project, so the headless simulation stays untouched by it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Never throws for a missing device.</b> A machine with no sound card, no
/// audio server, or no OpenAL library yields a system with
/// <see cref="IsAvailable"/> false and <see cref="UnavailableReason"/> set,
/// on which every operation is a silent no-op. A demo (or the game) keeps
/// running; nothing needs a try/catch around playback.
/// </para>
/// <para>
/// <b>Wall-clock only.</b> Audio is presentation: it is never scaled by sim
/// time or by time warp, and this class never touches pitch when warp
/// changes. Ducking during warp is a game-side policy applied through
/// <see cref="MasterGain"/>.
/// </para>
/// </remarks>
public sealed unsafe class AudioSystem : IDisposable
{
    private readonly ALContext? _alc;
    private readonly Device* _device;
    private readonly Context* _context;
    private readonly List<Sound> _sounds = new();
    private readonly List<AudioSource> _sources = new();
    private readonly List<AudioStream> _streams = new();

    private Vec3d _listenerPosition = Vec3d.Zero;
    private Vec3d _listenerVelocity = Vec3d.Zero;
    private readonly float[] _orientation = { 0f, 0f, -1f, 0f, 1f, 0f };

    private float _masterGain = 1f;
    private float _dopplerFactor;
    private double _speedOfSound = 343.0;
    private bool _disposed;

    /// <summary>ALC_CONNECTED of ALC_EXT_disconnect, which the bindings do not name.</summary>
    private const int AlcConnected = 0x313;
    private readonly bool _tellsWhenGone;

    private readonly AL? _al;

    /// <summary>
    /// The device API, or null when there is no device OR the system has been
    /// disposed. Every AL call in this assembly goes through this property:
    /// calling into a destroyed context is a process-level crash, not an
    /// exception (review wf_185bdc54 segfaulted a real run this way).
    /// </summary>
    internal AL? ActiveAl => _disposed ? null : _al;

    private AudioSystem(ALContext alc, AL al, Device* device, Context* context, string deviceName)
    {
        _alc = alc;
        _al = al;
        _device = device;
        _context = context;
        DeviceName = deviceName;
        _tellsWhenGone = alc.IsExtensionPresent(device, "ALC_EXT_disconnect");

        // Fixed global state (Invariant 10 — these are decisions, not knobs):
        // one distance model for the whole engine, doppler neutral until a
        // caller asks for it. PRECISION.md §37.
        al.DistanceModel(DistanceModel.InverseDistanceClamped);
        al.DopplerFactor(0f);
        al.SpeedOfSound(343f);
        al.SetListenerProperty(ListenerFloat.Gain, 1f);
        PushListener();
    }

    private AudioSystem(string unavailableReason)
    {
        UnavailableReason = unavailableReason;
        DeviceName = "(none)";
    }

    /// <summary>
    /// Opens the default audio device. Returns a silent no-op system rather
    /// than throwing if that is impossible for any reason.
    /// </summary>
    public static AudioSystem Create()
    {
        ALContext? alc = null;
        AL? al = null;
        try
        {
            alc = ALContext.GetApi();
            al = AL.GetApi();

            Device* device = alc.OpenDevice("");
            if (device == null)
                return Fail(alc, al, "no audio device could be opened (alcOpenDevice returned null)");

            Context* context = alc.CreateContext(device, null);
            if (context == null || !alc.MakeContextCurrent(context))
            {
                if (context != null) alc.DestroyContext(context);
                alc.CloseDevice(device);
                return Fail(alc, al, "the audio device opened but no context could be made current");
            }

            string name = alc.GetContextProperty(device, GetContextString.DeviceSpecifier) ?? "(unnamed device)";
            return new AudioSystem(alc, al, device, context, name);
        }
        catch (Exception ex)
        {
            // Deliberately broad: a missing libopenal surfaces as any of
            // several loader exceptions, and no audio failure is worth taking
            // the application down for.
            return Fail(alc, al, $"OpenAL is unavailable: {ex.GetType().Name}: {ex.Message}");
        }

        static AudioSystem Fail(ALContext? alc, AL? al, string reason)
        {
            alc?.Dispose();
            al?.Dispose();
            return new AudioSystem(reason);
        }
    }

    /// <summary>
    /// A system that opens no device at all: every operation is a no-op.
    /// Used by <c>--no-audio</c>, by capture runs, and by tests that need the
    /// object graph without hardware.
    /// </summary>
    public static AudioSystem CreateSilent(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new AudioSystem(reason);
    }

    /// <summary>False when no device could be opened; every call is then a
    /// no-op and <see cref="UnavailableReason"/> says why.</summary>
    public bool IsAvailable => ActiveAl is not null;

    /// <summary>False once the open device has gone away (unplugged, or its sound
    /// server ended) and whenever there is none. Nothing sounds on such a system
    /// again: dispose of it and <see cref="Create"/> another. A device that cannot
    /// tell (no ALC_EXT_disconnect) counts as connected.</summary>
    public bool IsConnected
    {
        get
        {
            if (ActiveAl is null || _alc is null) return false;
            if (!_tellsWhenGone) return true;
            int connected = 1;
            _alc.GetContextProperty(_device, (GetContextInteger)AlcConnected, 1, &connected);
            return connected != 0;
        }
    }

    /// <summary>Why audio is silent, or null when a device is open.</summary>
    public string? UnavailableReason { get; }

    /// <summary>The opened device's name, or "(none)".</summary>
    public string DeviceName { get; }

    /// <summary>Global output gain, ≥ 0, default 1. The knob a game uses to
    /// duck everything (e.g. to silence real-time audio during time warp).</summary>
    public float MasterGain
    {
        get => _masterGain;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _masterGain = value;
            ActiveAl?.SetListenerProperty(ListenerFloat.Gain, value);
        }
    }

    /// <summary>
    /// Doppler strength, default <b>0 (off)</b>. AL's shift is
    /// <c>(c − f·v_listener) / (c + f·v_source)</c>; at orbital speeds with
    /// <see cref="SpeedOfSound"/> = 343 m/s that ratio is degenerate, so the
    /// engine ships a neutral default and lets the game choose the fiction
    /// (PRECISION.md §37).
    /// </summary>
    public float DopplerFactor
    {
        get => _dopplerFactor;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _dopplerFactor = value;
            ActiveAl?.DopplerFactor(value);
        }
    }

    /// <summary>Speed of sound in m/s, default 343. Raising it is how a game
    /// keeps doppler audible but non-degenerate at orbital speeds.</summary>
    public double SpeedOfSound
    {
        get => _speedOfSound;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _speedOfSound = value;
            ActiveAl?.SpeedOfSound((float)value);
        }
    }

    /// <summary>Uploads PCM data to the device. The returned
    /// <see cref="Sound"/> can feed any number of sources.</summary>
    public Sound CreateSound(SoundData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_disposed, this);
        data.Validate();

        uint handle = 0;
        if (ActiveAl is { } al)
        {
            ClearAlError();
            handle = al.GenBuffer();
            BufferFormat format = data.ChannelCount == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16;
            fixed (short* samples = data.Samples)
                al.BufferData(handle, format, samples, data.Samples.Length * sizeof(short), data.SampleRate);
            ThrowOnAlError("uploading sound data");
        }

        var sound = new Sound(this, handle, data.ChannelCount, data.DurationSeconds);
        _sounds.Add(sound);
        return sound;
    }

    /// <summary>Creates a voice. Sources are cheap but finite on the device
    /// (a few hundred); a game reuses them rather than creating one per
    /// sound effect.</summary>
    public AudioSource CreateSource()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        uint handle = 0;
        if (ActiveAl is { } al)
        {
            ClearAlError();
            handle = al.GenSource();
            ThrowOnAlError("creating an audio source");
        }

        var source = new AudioSource(this, handle);
        _sources.Add(source);
        return source;
    }

    /// <summary>
    /// Starts an endless stream whose samples come from <paramref name="fill"/>
    /// on a dedicated thread. On a silent system nothing is ever requested.
    /// </summary>
    /// <param name="sampleRate">Frames per second.</param>
    /// <param name="channelCount">1 or 2.</param>
    /// <param name="fill">Fills one block of interleaved samples.</param>
    /// <param name="framesPerBuffer">Block size; smaller means less latency and more wake-ups.</param>
    /// <param name="bufferCount">Blocks queued ahead, at least 2.</param>
    public AudioStream CreateStream(int sampleRate, int channelCount, AudioStreamFill fill, int framesPerBuffer = 512, int bufferCount = 6)
    {
        ArgumentNullException.ThrowIfNull(fill);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesPerBuffer);
        ArgumentOutOfRangeException.ThrowIfLessThan(bufferCount, 2);
        if (channelCount is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channelCount), channelCount, "must be 1 or 2");
        var stream = new AudioStream(this, sampleRate, channelCount, framesPerBuffer, bufferCount, fill);
        _streams.Add(stream);
        return stream;
    }

    /// <summary>
    /// Places the ear in the world. Forward and up are normalized and
    /// orthogonalized in double (<see cref="AudioScene.ListenerOrientation"/>);
    /// the velocity is used only as the reference for source doppler.
    /// </summary>
    public void SetListener(in Vec3d worldPosition, in Vec3d forward, in Vec3d up, in Vec3d worldVelocity)
    {
        _listenerPosition = worldPosition;
        _listenerVelocity = worldVelocity;
        AudioScene.ListenerOrientation(forward, up, _orientation);
    }

    /// <summary>The listener's world position as last set — the origin of the
    /// camera-relative audio scene.</summary>
    public Vec3d ListenerPosition => _listenerPosition;

    /// <summary>
    /// Pushes the listener pose and re-places every live source relative to
    /// it. Call once per frame: a source's AL position depends on the
    /// <em>listener's</em> world position, so moving the listener invalidates
    /// every source and the work cannot live in the property setters.
    /// </summary>
    public void Update()
    {
        if (_disposed) return;

        // Runs with or without a device: the placement conversion is the same
        // code either way, which is what makes it testable (§37). Only the AL
        // calls inside are skipped when silent.
        PushListener();
        foreach (AudioSource source in _sources)
            source.PushPlacement(_listenerPosition, _listenerVelocity);
    }

    private void PushListener()
    {
        if (ActiveAl is not { } al) return;

        // The listener is pinned at the origin, at rest: all relative motion
        // is carried on the sources (Invariant 2, PRECISION.md §37).
        al.SetListenerProperty(ListenerVector3.Position, 0f, 0f, 0f);
        al.SetListenerProperty(ListenerVector3.Velocity, 0f, 0f, 0f);
        fixed (float* orientation = _orientation)
            al.SetListenerProperty(ListenerFloatArray.Orientation, orientation);
    }

    /// <summary>
    /// Empties AL's sticky error slot before an operation whose failure we
    /// intend to attribute. Without this, the per-frame property pushes (which
    /// are deliberately unchecked, being a hot path) leave an error behind and
    /// the NEXT checked call takes the blame (review wf_185bdc54).
    /// </summary>
    internal void ClearAlError()
    {
        if (ActiveAl is not { } al) return;
        for (int guard = 0; guard < 16 && al.GetError() != AudioError.NoError; guard++) { }
    }

    internal void ThrowOnAlError(string what)
    {
        if (ActiveAl is not { } al) return;
        AudioError error = al.GetError();
        if (error != AudioError.NoError)
            throw new InvalidOperationException($"OpenAL error {error} while {what}");
    }

    internal void Forget(Sound sound) => _sounds.Remove(sound);

    internal void Forget(AudioSource source) => _sources.Remove(source);

    internal void Forget(AudioStream stream) => _streams.Remove(stream);

    /// <summary>Stops and releases every source and sound, then closes the
    /// device.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        // Streams first, while the context is still usable: each owns a thread
        // that must have left AL before the device goes away.
        foreach (AudioStream stream in _streams.ToArray()) stream.Dispose();
        _disposed = true;

        foreach (AudioSource source in _sources.ToArray()) source.Dispose();
        foreach (Sound sound in _sounds.ToArray()) sound.Dispose();
        _sources.Clear();
        _sounds.Clear();

        if (_alc is not null)
        {
            // _disposed is already true, so ActiveAl is null and nothing can
            // reach the context we are about to destroy.
            _alc.MakeContextCurrent(null);
            if (_context != null) _alc.DestroyContext(_context);
            if (_device != null) _alc.CloseDevice(_device);
            _alc.Dispose();
        }

        _al?.Dispose();
    }
}
