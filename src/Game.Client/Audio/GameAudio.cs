using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Engine.Platform;
using Game.Client.Audio.Music;
using Game.Client.Audio.Synth;
using Game.Core.Content;
using Game.Core.Flight;

namespace Game.Client.Audio;

internal enum UiSound { Hover, Click, Confirm, Back, Error, Notify, Warning }

/// <summary>All sound. Screens call this; it owns the device, mixing and any generated samples.</summary>
/// <remarks>
/// Everything is mixed in software by <see cref="Mixer"/> and sent to the device as one stream.
/// Opening the device and rendering sounds happen in the background; calls made before they
/// are ready are simply not heard. A silent instance does no work at all unless it is switched
/// to <see cref="BeginOffline"/>, which renders the identical mix into memory.
/// </remarks>
internal sealed class GameAudio : IDisposable
{
    /// <summary>What plays outside a flight until a screen asks for something else.</summary>
    internal const string TitleMood = "title";
    // Level of each bus with its slider at full, set so that a launch, a line of speech and the title sit well together.
    private static readonly double[] TrimDb = [6, 0, 6, 9];

    private readonly ContentDatabase _content;
    private readonly GameSettings _settings;
    private readonly MusicPlayer _music = new();
    private readonly Mixer _mixer;
    private readonly SoundBank _bank;
    private readonly FlightSoundscape _flight;
    private readonly MoodDirector _moods;
    private const int MostRestarts = 3; private const double RestartDelay = 2, LongestLook = 15;
    private Task<AudioSystem>? _opening; private AudioStream? _stream; private int _restarts; private double _restartIn, _look = RestartDelay; private bool _gone, _again, _over;
    private readonly float[] _left = new float[Mixer.MaxBlock], _right = new float[Mixer.MaxBlock];
    private bool _active, _offline, _problemsReported;
    private string? _screenMood = TitleMood;
    private double _screenIntensity = .3, _seconds, _hoverWait;
    private Voice? _comms;
    private Task<Voice>? _speaking;
    private uint _take;

    internal ContentDatabase Content => _content;
    internal SoundBank Bank => _bank;
    internal Mixer Mixer => _mixer;
    internal MusicPlayer Music => _music;
    internal FlightSoundscape Soundscape => _flight;
    /// <summary>The device stream once it is open; null before that and when silent.</summary>
    internal AudioStream? Stream => _stream;
    /// <summary>What there is to say about the sound device, for the settings and for crash reports.</summary>
    internal string State { get; private set; } = "Not in use";
    /// <summary>True when the player cannot hear anything whatever the volume.</summary>
    internal bool Broken { get; private set; }
    /// <summary>True when sound comes back by itself as soon as there is a device to play on.</summary>
    internal bool Looking => Broken && !_over;
    /// <summary>Told when making sound has failed. Sound starts again by itself a few times.</summary>
    internal Action<Exception>? Failed { get; set; }

    internal GameAudio(ContentDatabase content, GameSettings settings, bool silent)
    {
        _content = content; _settings = settings; _mixer = new(_music); _bank = new(content); _flight = new(_bank, _mixer); _moods = new(_music);
        if (silent) return;
        Start();
        State = "Being opened"; _opening = Task.Run(AudioSystem.Create);
    }

    /// <summary>Starts the stream once the device is open, and again after it has failed or the device has gone.</summary>
    private void KeepPlaying(double seconds)
    {
        if (_opening is not { IsCompleted: true } open || _over) return;
        if (open.Exception is { InnerException: { } refusal }) { Failed?.Invoke(refusal); _over = true; Silence("The sound device could not be opened", refusal.Message); return; }
        var system = open.Result;
        if (_stream is not null && (!system.IsConnected || _stream.IsStalled))
        {
            // Unplugged, or its sound server has ended. What this device is told from now on is lost, so another is opened.
            _stream.Dispose(); _stream = null; Silence("The sound device is gone", system.DeviceName); _restartIn = _look = RestartDelay; _gone = true;
        }
        if (_stream is null && (!system.IsConnected || _gone))
        {
            if (!Broken) { Silence("There is no sound device the game can use", system.UnavailableReason); _restartIn = _look; }
            if ((_restartIn -= seconds) > 0) return;
            _restartIn = _look = Math.Min(_look * 2, LongestLook); _gone = false; _opening = Task.Run(() => { system.Dispose(); return AudioSystem.Create(); }); return;
        }
        if (_stream?.Fault is { } fault)
        {
            _stream.Dispose(); _stream = null; Failed?.Invoke(fault);
            if (++_restarts > MostRestarts) { _over = true; Silence("Sound was switched off because it kept failing", fault.Message); return; }
            Console.Error.WriteLine($"Sound stopped, trying again: {fault}"); _again = true; _restartIn = RestartDelay;
        }
        if (_stream is not null || !Broken && (_restartIn -= seconds) > 0) return;
        // Whatever was asked for in the meantime is over and must not sound all at once.
        if (_again) { _again = false; _flight.Stop(); _mixer.Clear(); }
        try { _stream = system.CreateStream(Dsp.SampleRate, 2, Fill); State = system.DeviceName; Broken = false; }
        catch (InvalidOperationException ex) { _over = true; Silence("The sound device refused to play", ex.Message); }
    }
    private void Silence(string why, string? detail) { Broken = _again = true; State = why; Console.Error.WriteLine($"No sound. {why}: {detail}"); }

    private void Start() { _active = true; LoadMusic(); ApplyVolumes(); _bank.Start(); }

    private void LoadMusic()
    {
        var library = new Dictionary<string, MusicDefinition>(StringComparer.Ordinal);
        foreach (var mood in _content.All<MusicDefinition>("music")) library[mood.Id] = mood;
        foreach (var mood in library.Values.ToArray())
            try { mood.Validate(name => MusicPlayer.Phrase(library, mood, name)); }
            catch (Exception ex) { library.Remove(mood.Id); _content.ReportIssue(_content.Find("music", mood.Id)!, ex.Message); }
        _music.Library = library;
    }

    // ---- device side ----------------------------------------------------

    private void Fill(Span<short> output)
    {
        Drill.Fail("sound");
        int frames = output.Length / 2; Span<float> left = _left.AsSpan(0, frames), right = _right.AsSpan(0, frames); _mixer.Render(left, right);
        for (int i = 0; i < frames; i++) { output[2 * i] = (short)MathF.Round(left[i] * 32767); output[2 * i + 1] = (short)MathF.Round(right[i] * 32767); }
    }

    /// <summary>Makes a silent instance produce audio through <see cref="Render"/> without any device.</summary>
    internal void BeginOffline() { if (_opening is not null) throw new InvalidOperationException("Already playing to a device."); _offline = true; Start();
        _bank.Wait(); }

    /// <summary>Offline only: the next block of the mix.</summary>
    internal void Render(Span<float> left, Span<float> right) => _mixer.Render(left, right);

    // ---- game side ------------------------------------------------------

    /// <summary>Per-frame mixing; reads volumes from the settings so sliders act immediately.</summary>
    internal void Update(double frameSeconds)
    {
        if (!_active) return;
        _seconds = frameSeconds; _hoverWait -= frameSeconds; ApplyVolumes();
        if (!_flight.Flying) { _music.Mood = _screenMood; _music.Intensity = (float)_screenIntensity; }
        if (_speaking is { IsCompleted: true } done) { _speaking = null; if (done.IsCompletedSuccessfully) { _comms = done.Result; _mixer.Add(_comms); } }
        if (!_problemsReported && _bank.Ready) { _problemsReported = true; _bank.ReportProblems(); }
        KeepPlaying(frameSeconds);
    }

    private void ApplyVolumes()
    {
        // Loudness is roughly logarithmic; this taper makes the middle of a slider sound like the middle.
        static float Taper(float v) => MathF.Pow(Math.Clamp(v, 0, 1), 1.6f);
        float[] sliders = [_settings.EffectsVolume, _settings.UiVolume, _settings.VoiceVolume, _settings.MusicVolume];
        for (int i = 0; i < 4; i++) _mixer.Volume[i] = Taper(sliders[i]) * (float)Dsp.Gain(TrimDb[i]);
        _mixer.Master = Taper(_settings.MasterVolume);
    }

    internal void PlayUi(UiSound sound)
    {
        if (sound == UiSound.Hover) { if (_hoverWait > 0) return; _hoverWait = .045; }
        Play("ui." + sound.ToString().ToLowerInvariant());
    }

    /// <summary>Plays any sound of the <c>sounds</c> category at the listener.</summary>
    internal void Play(string id, double gain = 1, double rate = 1, Bus bus = Bus.Ui)
    { if (_active && _bank.Find(id, (int)_take++) is { } clip) _mixer.Add(new Voice(clip with { Loop = false }, bus, (float)gain) { Rate = (float)rate }); }

    /// <summary>Continuous flight ambience (engines, wind, RCS) for the current telemetry. Call every frame while flying.</summary>
    /// <param name="cameraDistance">Metres from the camera to the craft; decides level, dullness and delay.</param>
    internal void Flight(FlightSession session, bool paused, bool interior = false, double cameraDistance = 40)
    {
        if (!_active) return;
        // Above physical warp engines are off and seconds are not seconds: the world goes quiet, the score does not.
        bool warping = session.AppliedWarp > FlightSession.PhysicsWarpLimit;
        Flight(FlightSoundState.From(session, cameraDistance, interior), MoodState.From(session), session.Controls.Sas, session.Controls.Rcs, session.Active.VesselName, paused, warping);
    }

    internal void Flight(in FlightSoundState state, in MoodState mood, SasMode sas, bool rcs, string vessel, bool paused, bool warping)
    {
        if (!_active) return;
        _mixer.FlightLevel = paused || warping ? 0 : 1; _mixer.FlightFrozen = paused;
        _flight.Update(state, sas, rcs, vessel, paused ? 0 : _seconds);
        if (!paused) _moods.Update(mood, _seconds);
    }

    /// <summary>One-shot reaction to something that happened.</summary>
    internal void On(FlightEvent flightEvent)
    {
        if (!_active) return;
        _flight.On(flightEvent);
        _moods.On(flightEvent, _flight.IsOwn(flightEvent.Subject), flightEvent.Kind is not (FlightEventKind.Touchdown or FlightEventKind.Splashdown) || flightEvent.Magnitude <= 12);
    }

    /// <summary>Leaves flight: its sounds fade out and its radio falls silent.</summary>
    internal void StopFlight() { if (!_active) return; StopComms(); _flight.Stop(); _moods.Reset(); _mixer.FlightLevel = 1; _mixer.FlightFrozen = false; }

    /// <summary>Music for everything that is not a flight (<c>title</c>, <c>hangar</c>, ...); null is silence. In flight the score follows the craft.</summary>
    internal void SetMood(string? mood, double intensity = .3) { _screenMood = mood; _screenIntensity = intensity; }

    /// <summary>Speaks a line over the radio as a murmur in the character's voice, replacing any line still playing.</summary>
    /// <returns>Its length in seconds, so subtitles can keep pace; 0 when there is no sound.</returns>
    internal double PlayComms(string characterId, string text)
    {
        if (!_active || string.IsNullOrWhiteSpace(text)) return 0;
        StopComms();
        var speaker = _bank.Speaker(characterId); var open = _bank.Find("comms.open"); var close = _bank.Find("comms.close"); ulong seed = SoundSynth.Hash(characterId + "\n" + text);
        Voice Speak() => new(SpeechSynth.Transmit(text, speaker, open, close, seed), Bus.Voice);
        if (_offline) _mixer.Add(_comms = Speak()); else _speaking = Task.Run(Speak);
        return SpeechSynth.Duration(text, speaker, open, close, seed);
    }

    /// <summary>Cuts the current line, for example when the player skips the dialogue.</summary>
    internal void StopComms() { _comms?.Release(); _comms = null; _speaking = null; }

    public void Dispose()
    {
        _active = false;
        // A device that is still being opened, by a sound server that does not answer, must not hold up the end of the game.
        if (_opening is null || !_opening.Wait(TimeSpan.FromSeconds(2))) return;
        // A tenth of a second to fade beats cutting the speaker cone mid-swing.
        if (_stream is { IsRunning: true }) { _mixer.Master = 0; Thread.Sleep(90); }
        _opening.Result.Dispose();
    }
}
