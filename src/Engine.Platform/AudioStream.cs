using System;
using System.Diagnostics;
using System.Threading;
using Silk.NET.OpenAL;

namespace Engine.Platform;

/// <summary>Produces the next block of interleaved 16-bit samples. Called on the
/// stream's own thread, never on the caller's.</summary>
public delegate void AudioStreamFill(Span<short> interleaved);

/// <summary>
/// An endless sound computed while it plays: a source fed from a small ring of
/// buffers that a dedicated thread refills through an <see cref="AudioStreamFill"/>.
/// For music and software mixing; ordinary effects should stay
/// <see cref="Sound"/>s. Created by <see cref="AudioSystem.CreateStream"/>.
/// </summary>
/// <remarks>
/// <para>
/// The stream plays at the listener's head, unattenuated. Its latency is
/// <c>framesPerBuffer * bufferCount / sampleRate</c> on top of the device's own.
/// </para>
/// <para>
/// On a silent <see cref="AudioSystem"/> no thread is started and the callback
/// is never called. An exception in the callback ends the stream and is kept in
/// <see cref="Fault"/>: a synthesis bug must not take the process down.
/// </para>
/// <para>
/// OpenAL's current context is process-wide. Opening or disposing a second
/// device-backed <see cref="AudioSystem"/> while a stream runs starves it.
/// </para>
/// </remarks>
public sealed unsafe class AudioStream : IDisposable
{
    private readonly AudioSystem _system;
    private readonly AudioStreamFill _fill;
    private readonly short[] _block;
    private readonly BufferFormat _format;
    private readonly int _sampleRate;
    private readonly uint[] _buffers = [];
    private readonly uint _source;
    private readonly Thread? _thread;
    private volatile bool _stop, _stalled;
    private bool _disposed;
    private long _underruns;

    internal AudioStream(AudioSystem system, int sampleRate, int channelCount, int framesPerBuffer, int bufferCount, AudioStreamFill fill)
    {
        _system = system; _fill = fill; _sampleRate = sampleRate;
        _block = new short[framesPerBuffer * channelCount];
        _format = channelCount == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16;
        if (system.ActiveAl is not { } al) return;

        system.ClearAlError();
        _source = al.GenSource();
        _buffers = al.GenBuffers(bufferCount);
        al.SetSourceProperty(_source, SourceBoolean.SourceRelative, true);
        al.SetSourceProperty(_source, SourceFloat.RolloffFactor, 0f);
        system.ThrowOnAlError("creating an audio stream");
        _thread = new Thread(() => Run(al)) { IsBackground = true, Name = "Audio stream", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>True while the refill thread is feeding the device.</summary>
    public bool IsRunning => _thread is { IsAlive: true } && !_stop;

    /// <summary>True while the device has taken nothing for <see cref="StallSeconds"/>. A sound
    /// server that ends is not always reported as a lost device
    /// (<see cref="AudioSystem.IsConnected"/>); some only stop asking for samples.</summary>
    public bool IsStalled => _stalled;

    /// <summary>How long a device may take nothing before it counts as standing still. Far
    /// longer than any queue, so a busy machine is not mistaken for a dead device.</summary>
    public const double StallSeconds = 3;

    /// <summary>What the callback threw, or null.</summary>
    public Exception? Fault { get; private set; }

    /// <summary>Times the device ran out of queued audio and had to be restarted.</summary>
    public long UnderrunCount => Interlocked.Read(ref _underruns);

    private void Run(AL al)
    {
        try
        {
            foreach (uint buffer in _buffers) Refill(al, buffer);
            al.SourcePlay(_source);
            int pause = Math.Max(1, _block.Length * 1000 / (_format == BufferFormat.Mono16 ? 1 : 2) / _sampleRate / 3);
            long moved = Stopwatch.GetTimestamp();
            while (!_stop)
            {
                al.GetSourceProperty(_source, GetSourceInteger.BuffersProcessed, out int processed);
                _stalled = processed == 0 && Stopwatch.GetElapsedTime(moved).TotalSeconds > StallSeconds;
                bool moving = processed > 0;
                for (; processed > 0 && !_stop; processed--)
                {
                    uint buffer = 0;
                    al.SourceUnqueueBuffers(_source, 1, &buffer);
                    if (buffer == 0) break;
                    Refill(al, buffer);
                }
                if (moving) moved = Stopwatch.GetTimestamp();
                al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int state);
                if ((SourceState)state != SourceState.Playing && !_stop) { Interlocked.Increment(ref _underruns); al.SourcePlay(_source); }
                Thread.Sleep(pause);
            }
        }
        catch (Exception ex) { Fault = ex; }
    }

    private void Refill(AL al, uint buffer)
    {
        _fill(_block);
        fixed (short* samples = _block) al.BufferData(buffer, _format, samples, _block.Length * sizeof(short), _sampleRate);
        al.SourceQueueBuffers(_source, 1, &buffer);
    }

    /// <summary>Stops the thread, then releases the source and its buffers.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _stop = true;
        _thread?.Join();
        if (_system.ActiveAl is { } al && _source != 0)
        {
            al.SourceStop(_source);
            al.SetSourceProperty(_source, SourceInteger.Buffer, 0);
            al.DeleteSource(_source);
            al.DeleteBuffers(_buffers);
        }
        _system.Forget(this);
    }
}
