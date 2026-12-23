using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Engine.Core;
using Game.Client;
using Game.Client.Audio;
using Game.Client.Audio.Music;
using Game.Client.Audio.Synth;
using Game.Core.Content;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Everything here renders in memory; no test opens an audio device unless OpenAL Soft
/// has been told to use its null backend.</summary>
public class AudioTests(ITestOutputHelper output)
{
    private static GameAudio Offline(ContentDatabase? content = null, GameSettings? settings = null)
    { var audio = new GameAudio(content ?? TestWorld.Content, settings ?? new(), silent: true); audio.BeginOffline(); return audio; }

    private static float[] Record(GameAudio audio, double seconds, Action? eachFrame = null)
    {
        var result = new List<float>(); var left = new float[960]; var right = new float[960];
        for (double t = 0; t < seconds; t += .02) { eachFrame?.Invoke(); audio.Update(.02); audio.Render(left, right); for (int i = 0; i < 960; i++) { result.Add(left[i]); result.Add(right[i]); } }
        return result.ToArray();
    }
    private static double Rms(IEnumerable<float> samples) => Math.Sqrt(samples.Average(s => (double)s * s));
    private static FlightSoundState State(double thrust, double density, double distance = 40, int engines = 1) => new()
    { ThrustNewtons = thrust, Throttle = thrust > 0 ? 1 : 0, Engines = engines, AirDensity = density, CameraDistance = distance, StageFuelFraction = 1, AltitudeTerrain = 1e5 };

    [Fact]
    public void EveryShippedSoundIsCleanAndLoopsWithoutASeam()
    {
        using var audio = Offline();
        Assert.True(audio.Bank.Ids.Count > 45); Assert.InRange(audio.Bank.Bytes, 1, 60 << 20);
        foreach (string id in audio.Bank.Ids)
        {
            var clip = audio.Bank.Find(id)!; int c = clip.Channels, n = clip.Frames;
            Assert.True(clip.Samples.Max(s => Math.Abs((int)s)) is > 300 and < 32767, $"{id} is silent or clips");
            Assert.True(Math.Abs(clip.Samples.Average(s => (double)s)) < 40, $"{id} has a DC offset");
            if (!clip.Loop) { Assert.True(Math.Abs((int)clip.Samples[^1]) < 40, $"{id} ends abruptly"); continue; }
            for (int ch = 0; ch < c; ch++)
            {
                double step = Math.Abs(clip.Samples[ch] - clip.Samples[(n - 1) * c + ch]), usual = Enumerable.Range(1, n - 1).Max(i => Math.Abs(clip.Samples[i * c + ch] - clip.Samples[(i - 1) * c + ch]));
                Assert.True(step <= usual, $"{id} jumps {step} at its seam");
            }
            // Loudness just before and just after the seam belongs to the same sound.
            double Level(int from) => Rms(Enumerable.Range(0, 9600).Select(i => clip.Samples[(from + i) % n * c] / 32767f));
            if (id != "engine.crackle" && id != "ambient.cabin") Assert.InRange(Level(n - 9600) / Level(0), .3, 3.3);
        }
    }

    [Fact]
    public void SynthesisIsDeterministicAndVariantsDiffer()
    {
        var puff = TestWorld.Content.Get<SoundDefinition>("sounds", "rcs.puff");
        Assert.Equal(SoundSynth.Render(puff).Samples, SoundSynth.Render(puff).Samples); Assert.NotEqual(SoundSynth.Render(puff).Samples, SoundSynth.Render(puff, 1).Samples);
        var who = new SpeakerDefinition(); Assert.Equal(SpeechSynth.Transmit("Go for launch.", who, null, null, 4).Samples, SpeechSynth.Transmit("Go for launch.", who, null, null, 4).Samples);
        float[] Play() { using var audio = Offline(); audio.SetMood("hangar"); return Record(audio, 6); }
        float[] first = Play(); Assert.Equal(first, Play()); Assert.True(Rms(first) > 1e-3);
    }

    [Fact]
    public void AWholeFlightNeverClipsOrProducesNaN()
    {
        using var audio = Offline(settings: new() { MasterVolume = 1, EffectsVolume = 1, MusicVolume = 1, VoiceVolume = 1, UiVolume = 1 });
        var session = TestWorld.Flight(); session.EventRaised += audio.On; int ticks = 0; double loudest = 0;
        audio.PlayComms("okafor", "Go."); session.Controls.Throttle = 1;
        foreach (float s in Record(audio, 12, () =>
        {
            session.Tick(); if (++ticks == 300) session.Stage();
            if (ticks == 450) { audio.On(new(FlightEventKind.Destroyed, 0, session.Active.VesselName, "")); audio.On(new(FlightEventKind.StageSeparated, 0, session.Active.VesselName, "")); }
            audio.Flight(session, false);
        })) { Assert.True(float.IsFinite(s)); loudest = Math.Max(loudest, Math.Abs(s)); }
        Assert.InRange(loudest, .3, Dsp.Gain(-1) + 1e-6);
    }

    [Fact]
    public void VacuumSilencesTheOutsideAndLeavesTheHull()
    {
        var pad = FlightMix.Compute(State(9e5, 1.225)); var space = FlightMix.Compute(State(9e5, 0));
        foreach (string id in new[] { "engine.sub", "engine.roar", "engine.crackle", "engine.whine", "aero.wind", "ambient.breeze" }) Assert.Equal(0, space[id].Gain);
        Assert.True(pad["engine.roar"].Gain > .5); Assert.True(space["engine.hull"].Gain > .2); Assert.True(space["engine.hull"].Cutoff < 500);
        // From far enough away not even the hull is there to listen to.
        Assert.All(FlightMix.Compute(State(9e5, 0, 5000)).Values, l => Assert.Equal(0, l.Gain));
        double last = double.MaxValue; foreach (double density in new[] { 1.225, .6, .1, .01, 1e-4, 0 }) { double g = FlightMix.Compute(State(9e5, density))["engine.roar"].Gain; Assert.True(g < last); last = g; }
        using var audio = Offline(); audio.SetMood(null); Assert.True(Rms(Fly(audio, State(0, 0), 3).Skip(96000)) < 1e-6);
    }

    [Fact]
    public void AFuelPumpIsHeardThroughTheHullForAsLongAsItRuns()
    {
        using var audio = Offline(); audio.SetMood(null); var idle = State(0, 0); var pumping = idle with { Pumping = true };
        double running = Rms(Fly(audio, pumping, 3).Skip(96000));
        double engine = Rms(Fly(audio, State(9e5, 0), 3).Skip(96000)); Fly(audio, idle, 2);
        Assert.InRange(running / engine, .06, .3); // a hum behind the voices: 24 to 10 dB below a large engine
        Assert.True(Rms(Fly(audio, idle, 3).Skip(192000)) < running * .01);
        Assert.Equal(0, FlightMix.Compute(pumping with { CameraDistance = 5000 })["pump.run"].Gain);
    }

    private static float[] Fly(GameAudio audio, FlightSoundState state, double seconds) =>
        Record(audio, seconds, () => audio.Flight(state, new MoodState { Landed = true, InAir = true }, SasMode.Hold, false, "Test", false, false));

    [Fact]
    public void DistanceThrustAndEngineCountShapeTheEngine()
    {
        var near = SoundPath.Air(1.225, 50); var far = SoundPath.Air(1.225, 5000);
        Assert.True(far.Gain < near.Gain * .1 && far.Cutoff < near.Cutoff * .4); Assert.Equal(5000 / 340.0, far.DelaySeconds, 6);
        Assert.True(FlightMix.EngineGain(4.5e6) > FlightMix.EngineGain(12000) * 3); Assert.Equal(0, FlightMix.EngineGain(0));
        var small = FlightMix.Compute(State(12000, 1.225)); var big = FlightMix.Compute(State(4.5e6, 1.225));
        Assert.True(big["engine.sub"].Gain / big["engine.roar"].Gain > small["engine.sub"].Gain / small["engine.roar"].Gain); Assert.True(big["engine.roar"].Rate < small["engine.roar"].Rate);
        Assert.Equal(0, big["engine.cluster"].Gain); Assert.True(FlightMix.Compute(State(4.5e6, 1.225, engines: 5))["engine.cluster"].Gain > .3);
        Assert.Equal(0, big["engine.solid"].Gain); Assert.True(FlightMix.Compute(State(4.5e6, 1.225) with { SolidShare = 1 }) is var solid && solid["engine.solid"].Gain > .3 && solid["engine.whine"].Gain == 0);
    }

    [Fact]
    public void ALaunchHasWeightBelow100Hz()
    {
        using var audio = Offline(); audio.SetMood(null); float[] sound = Fly(audio, State(9e5, 1.225), 4); var low = new Filter(); low.Set(FilterKind.Lowpass, 100); double below = 0, total = 0;
        for (int i = 96000; i < sound.Length; i += 2) { double x = low.Process(sound[i]); below += x * x; total += sound[i] * sound[i]; }
        Assert.InRange(below / total, .2, .9);
    }

    [Fact]
    public void PauseAndWarpQuietTheWorldAndNothingClicks()
    {
        using var audio = Offline(); audio.SetMood(null); var state = State(9e5, 1.225); bool paused = false, warping = false;
        void Frame() => audio.Flight(state, new MoodState { Landed = true, InAir = true }, SasMode.Hold, false, "Test", paused, warping);
        double running = Rms(Record(audio, 2, Frame).Skip(96000)); paused = true; Record(audio, 1.5, Frame); Assert.True(Rms(Record(audio, .5, Frame)) < running * 1e-3);
        paused = false; Record(audio, 1.5, Frame); Assert.InRange(Rms(Record(audio, 1, Frame)) / running, .6, 1.6);
        warping = true; Record(audio, 1.5, Frame); Assert.True(Rms(Record(audio, .5, Frame)) < running * 1e-3);
    }

    /// <summary>What is still on its way through the air belongs to the flight, and so does everything a pause holds back.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void NothingOfAFlightIsHeardAfterIt(bool paused)
    {
        using var audio = Offline(); audio.SetMood(null); var state = State(9e5, 1.225, 60) with { Landed = true, AltitudeTerrain = 0, Position = new(1, 0, 0) };
        void Frame() => audio.Flight(state, new MoodState { Landed = true, InAir = true }, SasMode.Hold, false, "Test", false, false);
        double running = Rms(Record(audio, 2, Frame).Skip(96000)); audio.On(new(FlightEventKind.BodyImpact, 0, "", "", 1e6) { Position = new(40001, 0, 0) }); audio.On(new(FlightEventKind.Destroyed, 0, "Other", "") { Position = new(1700, 0, 0) }); Record(audio, .1, Frame);
        if (paused) Record(audio, 2, () => audio.Flight(state, new MoodState { Landed = true, InAir = true }, SasMode.Hold, false, "Test", true, false));
        audio.StopFlight(); double fading = Rms(Record(audio, .4)); Record(audio, 2); /* the echo */ double after = Enumerable.Range(0, 20).Max(_ => Rms(Record(audio, .5))); output.WriteLine($"{running:G3} flying, {fading:G3} just after, {after:G3} later, {audio.Mixer.VoiceCount} voices");
        Assert.True(after < running * 1e-2); if (paused) Assert.True(fading < running * 1e-2); Assert.Equal(0, audio.Mixer.VoiceCount);
    }

    [Fact]
    public void AlarmsRepeatSlowlyButDoNotMaskEachOther()
    {
        using var audio = Offline(); audio.SetMood(null); void Raise(FlightEventKind kind) => audio.On(new(kind, 0, "Test", ""));
        Fly(audio, State(0, 0), .1); Raise(FlightEventKind.Overheating); Fly(audio, State(0, 0), .5); Raise(FlightEventKind.PartFailed); Fly(audio, State(0, 0), .1);
        Assert.Equal(["alarm.heat", "alarm.master"], audio.Soundscape.ActiveAlarms.Order()); Fly(audio, State(0, 0), 10); Assert.Empty(audio.Soundscape.ActiveAlarms);
    }

    /// <summary>Kinds that stay silent on purpose because something else covers them, and impacts, which cannot be heard from up here.</summary>
    private static readonly FlightEventKind[] Silent = [FlightEventKind.Ignition, FlightEventKind.EnteredAtmosphere, FlightEventKind.LeftAtmosphere,
        FlightEventKind.StageActivated, FlightEventKind.DebrisRemoved, FlightEventKind.CraftRemoved, FlightEventKind.BodyImpact];
    public static TheoryData<FlightEventKind> Audible { get { var d = new TheoryData<FlightEventKind>(); foreach (var k in Enum.GetValues<FlightEventKind>().Except(Silent)) d.Add(k); return d; } }

    /// <summary>One set of instruments for all of them: tuning it takes a second and a half.</summary>
    private static readonly Lazy<GameAudio> Shared = new(() => { var audio = Offline(); audio.SetMood(null); return audio; });

    [Theory, MemberData(nameof(Audible))]
    public void EveryEventOfOnesOwnCraftIsHeard(FlightEventKind kind)
    {
        // Something the case before set off may die away at the very moment this one starts, so silence counts only if it happens three times.
        var audio = Shared.Value; bool heard = false;
        for (int attempt = 0; attempt < 3 && !heard; attempt++)
        { Fly(audio, State(0, 1.225), 1.5); int before = audio.Mixer.VoiceCount; audio.On(new(kind, 0, "Test", "", 5)); Fly(audio, State(0, 1.225), .04); heard = audio.Mixer.VoiceCount > before; }
        Assert.True(heard, $"{kind} is silent");
    }

    [Fact]
    public void ACrashDoesNotPlayEveryBrokenPart()
    {
        using var audio = Offline(); audio.SetMood(null); Fly(audio, State(0, 1.225), .2); int before = audio.Mixer.VoiceCount;
        for (int i = 0; i < 40; i++) audio.On(new(FlightEventKind.PartFailed, 0, "Test", "", 5)); Fly(audio, State(0, 1.225), .04); Assert.InRange(audio.Mixer.VoiceCount - before, 2, 8);
    }

    [Fact]
    public void ParameterJumpsAreSmoothed()
    {
        // A pure tone shows zipper noise as steps larger than the tone itself can make.
        var samples = new short[48000]; for (int i = 0; i < samples.Length; i++) samples[i] = (short)(16000 * Math.Sin(2 * Math.PI * 20 * i / 48000.0));
        var mixer = new Mixer(); var voice = new Voice(new(samples, 1, true), Bus.Flight, 0); mixer.Add(voice); float[] left = new float[480], right = new float[480]; float last = 0, worst = 0;
        for (int block = 0; block < 200; block++)
        {
            voice.Gain = block / 20 % 2 == 0 ? 1 : .05f; voice.Pan = block / 30 % 2 == 0 ? -1 : 1; voice.Cutoff = block / 25 % 2 == 0 ? 20000 : 300;
            mixer.Render(left, right); foreach (float s in left) { worst = Math.Max(worst, Math.Abs(s - last)); last = s; }
        }
        Assert.InRange(worst, .0005, .003);
    }

    [Fact]
    public void LimiterHoldsItsCeilingAndLeavesQuietSoundAlone()
    {
        var limiter = new Limiter(.5); var random = new SplitMix64(3); float[] left = new float[4800], right = new float[4800];
        for (int i = 0; i < left.Length; i++) { left[i] = (float)random.NextInRange(-3, 3); right[i] = i % 700 == 0 ? 8 : .1f; }
        limiter.Process(left, right); Assert.All(left.Concat(right), s => Assert.True(Math.Abs(s) <= .5f));
        // It must turn the sound down, not flatten it: a loud sine stays a sine.
        var loud = new Limiter(.5); float[] sine = Enumerable.Range(0, 9600).Select(i => 2 * MathF.Sin(i * .13f)).ToArray(); loud.Process(sine, new float[9600]);
        Assert.InRange(sine.Skip(4800).Max() / Rms(sine.Skip(4800)), 1.38, 1.45);
        var idle = new Limiter(.9); float[] quiet = Enumerable.Range(0, 4800).Select(i => .3f * MathF.Sin(i * .05f)).ToArray(), original = (float[])quiet.Clone(); idle.Process(quiet, new float[4800]);
        for (int i = 240; i < quiet.Length; i++) Assert.Equal(original[i - 240], quiet[i], 5);
    }

    [Fact]
    public void ModsReplaceAndAddSounds()
    {
        string root = Path.Combine(Path.GetTempPath(), "sp-audio-" + Guid.NewGuid().ToString("N")), pack = Path.Combine(root, "noise"); Directory.CreateDirectory(Path.Combine(pack, "sounds")); Directory.CreateDirectory(Path.Combine(pack, "assets", "sounds")); Directory.CreateDirectory(Path.Combine(pack, "music"));
        try
        {
            File.WriteAllText(Path.Combine(pack, "pack.json"), """{"id":"noise","name":"Noise","version":"1"}""");
            File.WriteAllText(Path.Combine(pack, "sounds", "own.json"), """[{"id":"noise.beep","seconds":0.2,"layers":[{"source":"Sine","hz":[[0,200],[0.2,900]],"decay":0.2}]},{"id":"noise.broken","layers":[]},{"id":"voice.robot","speaker":{"pitchHz":70}}]""");
            File.WriteAllText(Path.Combine(pack, "music", "calm.json"), """[{"$patch":true,"id":"hangar","tempo":60},{"id":"noise.bad","chords":[{"notes":"1"}],"parts":[{"instrument":"kazoo"}]}]""");
            WriteWav(Path.Combine(pack, "assets", "sounds", "ui.click.wav"), 24000, 1200); WriteWav(Path.Combine(pack, "assets", "sounds", "noise.extra.wav"), 48000, 480); File.WriteAllText(Path.Combine(pack, "assets", "sounds", "ui.back.wav"), "not audio");
            var content = ContentDatabase.LoadDefault(root); using var audio = Offline(content); audio.Update(.02);
            Assert.Equal(2400, audio.Bank.Find("ui.click")!.Frames); Assert.Equal(480, audio.Bank.Find("noise.extra")!.Frames);
            Assert.NotNull(audio.Bank.Find("noise.beep")); Assert.Null(audio.Bank.Find("noise.broken")); Assert.NotNull(audio.Bank.Find("ui.back")); Assert.Equal(70, audio.Bank.Speaker("robot").PitchHz);
            Assert.Equal(60, audio.Music.Library["hangar"].Tempo); Assert.False(audio.Music.Library.ContainsKey("noise.bad"));
            foreach (string part in new[] { "noise.broken", "ui.back", "noise.bad" }) Assert.Contains(content.Issues, i => i.PackId == "noise" && i.Message.Contains(part, StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void WriteWav(string path, int rate, int frames)
    {
        using var file = new BinaryWriter(File.Create(path)); int bytes = frames * 2;
        file.Write("RIFF"u8); file.Write(36 + bytes); file.Write("WAVEfmt "u8); file.Write(16); file.Write((short)1); file.Write((short)1); file.Write(rate); file.Write(rate * 2); file.Write((short)2); file.Write((short)16); file.Write("data"u8); file.Write(bytes);
        for (int i = 0; i < frames; i++) file.Write((short)(9000 * Math.Sin(i * .1)));
    }

    [Fact]
    public void ASilentInstanceDoesNothingSafely()
    {
        using var audio = new GameAudio(TestWorld.Content, new(), silent: true); var session = TestWorld.Flight();
        foreach (var sound in Enum.GetValues<UiSound>()) audio.PlayUi(sound);
        foreach (var kind in Enum.GetValues<FlightEventKind>()) audio.On(new(kind, 0, "x", ""));
        audio.Flight(session, false); audio.SetMood("orbit"); Assert.Equal(0, audio.PlayComms("varga", "Anyone there?")); audio.StopComms(); audio.StopFlight(); audio.Update(.02);
        Assert.Empty(audio.Bank.Ids); Assert.Null(audio.Stream);
    }

    [Fact]
    public void SpeechFollowsTheTextAndTheSpeaker()
    {
        using var audio = Offline(); double Length(string who, string text) => audio.PlayComms(who, text);
        const string line = "Pathfinder, you are go for launch. Please bring it back this time.";
        Assert.True(Length("okafor", line) > Length("okafor", "Go.") * 2); Assert.True(Length("rendell", line) > Length("halloran", line) * 1.2);
        Assert.Same(audio.Bank.Speaker("pemberton-ash"), audio.Bank.Speaker("alistair-pemberton-ash")); Assert.InRange(Length("varga", string.Concat(Enumerable.Repeat(line, 40))), 5, 12);
        var voice = audio.Bank.Speaker("varga"); Assert.Equal(SpeechSynth.Transmit(line, voice, null, null, 9).Seconds, SpeechSynth.Duration(line, voice, null, null, 9), 2);
    }

    [Fact]
    public void ScoreFollowsTheFlight()
    {
        (string?, double) Pick(MoodState s, bool flown = true, bool dread = false) => MoodDirector.Choose(s, flown, dread);
        Assert.Null(Pick(new() { Landed = true, InAir = true }, flown: false).Item1);
        var low = Pick(new() { InAir = true, Climb = .05, VerticalSpeed = 100, Burning = true }); var high = Pick(new() { InAir = true, Climb = .9, VerticalSpeed = 900, Burning = true });
        Assert.Equal(("ascent", "ascent"), (low.Item1, high.Item1)); Assert.True(high.Item2 > low.Item2 + .4);
        Assert.Equal("orbit", Pick(new() { SafeOrbit = true, Altitude = 2e5, Climb = 1.4, Remoteness = 1.3 }).Item1); Assert.Equal("deep", Pick(new() { SafeOrbit = true, Remoteness = double.PositiveInfinity, Altitude = 1e9, Climb = 9 }).Item1);
        Assert.Equal("landing", Pick(new() { VerticalSpeed = -80, Altitude = 4000, Climb = .2, Burning = true }).Item1); Assert.Equal("visitor", Pick(new() { SafeOrbit = true }, dread: true).Item1); Assert.Null(Pick(new() { Destroyed = true }, dread: true).Item1);
    }

    [Fact]
    public void EveryMoodPlaysAndQuotesTheTheme()
    {
        using var audio = Offline(); var library = audio.Music.Library; var theme = library["meridian"]; Assert.True(theme.IsLibrary);
        foreach (string id in new[] { "title", "hangar", "ascent", "orbit", "deep", "landing", "visitor", "sting.triumph", "sting.failure" })
        {
            var mood = library[id]; Assert.False(mood.IsLibrary);
            var player = new MusicPlayer { Library = library, Intensity = .9f }; if (mood.Once) player.Sting(id); else player.Mood = id;
            float[] left = new float[960], right = new float[960]; double energy = 0; int blocks = (int)((mood.Intro + 12) * 50);
            for (int i = 0; i < blocks; i++) { Array.Clear(left); Array.Clear(right); player.Render(left, right); foreach (float s in left) { Assert.True(float.IsFinite(s) && Math.Abs(s) < 1.5f, id); energy += s * s; } }
            Assert.True(energy > 1, $"{id} is silent");
        }
        foreach (string id in new[] { "title", "ascent", "orbit", "deep", "landing", "visitor" }) Assert.Contains(library[id].Parts, p => p.Play == PartPlay.Phrase && Scale.Split(p.Notes).Any(theme.Phrases.ContainsKey));
        Assert.Equal([0, 5, 4], Scale.Phrase(theme.Phrases["reach1"]).Select(n => Scale.Semitones("major", n.Pitch!.Value.Step, 0, 0)));
    }

    [Fact]
    public void ScoreCrossfadesAndLeavesSilence()
    {
        using var audio = Offline(); audio.SetMood("orbit"); Record(audio, 20); Assert.True(audio.Music.Sounding);
        audio.SetMood(null); Record(audio, 14); Assert.False(audio.Music.Sounding); Assert.True(Rms(Record(audio, 1)) < 1e-4);
    }

    /// <summary>Runs the real device path when started with ALSOFT_DRIVERS=null, which plays into nothing.</summary>
    [Fact]
    public void NullDeviceStreamsWithoutUnderruns()
    {
        if (Environment.GetEnvironmentVariable("ALSOFT_DRIVERS") != "null") return;
        var clock = Stopwatch.StartNew(); var audio = new GameAudio(TestWorld.Content, new(), silent: false); double opened = clock.Elapsed.TotalMilliseconds;
        while (!audio.Bank.Ready || audio.Stream is null) { Thread.Sleep(5); audio.Update(.005); Assert.True(clock.Elapsed.TotalSeconds < 20); }
        double ready = clock.Elapsed.TotalMilliseconds; audio.PlayUi(UiSound.Click); var session = TestWorld.Flight(); session.Controls.Throttle = 1;
        long before = audio.Stream!.UnderrunCount; clock.Restart(); double slowest = 0;
        for (int i = 0; i < 75; i++)
        {
            double from = clock.Elapsed.TotalMilliseconds;
            session.Tick(); audio.Flight(session, false); audio.Update(.02); Thread.Sleep(20);
            slowest = Math.Max(slowest, clock.Elapsed.TotalMilliseconds - from);
        }
        output.WriteLine($"constructor {opened:N0} ms, everything ready {ready:N0} ms, {audio.Bank.Bytes / 1048576.0:N1} MB, underruns {before} + {audio.Stream.UnderrunCount - before}, slowest step {slowest:N0} ms");
        Assert.True(audio.Stream.IsRunning); Assert.Null(audio.Stream.Fault); Assert.True(audio.Mixer.VoiceCount > 3);
        // This runs against the wall clock: when the whole machine stalls, a gap in the sound says nothing about the mixer.
        if (slowest < 60) Assert.True(audio.Stream.UnderrunCount - before <= 2, $"{audio.Stream.UnderrunCount - before} underruns, slowest step {slowest:N0} ms");
        audio.Dispose();
    }
}
