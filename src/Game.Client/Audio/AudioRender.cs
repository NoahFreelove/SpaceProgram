using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Engine.Core;
using Game.Client.Audio.Music;
using Game.Client.Audio.Synth;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Audio;

/// <summary>Writes what the game would sound like to a WAV file, through the same director, score
/// and mixer as in play but without opening an audio device.</summary>
internal sealed class AudioRender : IDisposable
{
    private const double Frame = FlightSession.TickSeconds;
    private readonly List<short> _pcm = [];
    private readonly float[] _left = new float[Dsp.Frames(Frame)], _right = new float[Dsp.Frames(Frame)];
    private float _hardestLimit = 1;
    internal GameAudio Audio { get; }
    internal double Seconds => _pcm.Count / 2.0 / Dsp.SampleRate;

    internal AudioRender(ContentDatabase content, GameSettings? settings = null) { Audio = new(content, settings ?? new(), silent: true); Audio.BeginOffline(); }
    public void Dispose() => Audio.Dispose();

    private static readonly SortedDictionary<string, Action<AudioRender>> Scenarios = new(StringComparer.Ordinal)
    {
        ["launch"] = Launch, ["vacuum"] = Vacuum, ["reentry"] = Reentry, ["landing"] = Landing, ["comms"] = Comms, ["ui"] = Interface, ["events"] = Events, ["docking"] = Docking,
    };

    internal static IEnumerable<string> Names(ContentDatabase content) => Scenarios.Keys.Concat(content.Entries("music").Select(e => "mood:" + e.Id)).Concat(content.Entries("sounds").Select(e => e.Id));

    /// <summary>Entry point of <c>--render-audio</c>.</summary>
    internal static int Run(ContentDatabase content, string what, string path)
    {
        using var render = new AudioRender(content); var clock = Stopwatch.StartNew(); var parts = what.Split('@');
        double Argument(double fallback) => parts.Length > 1 && double.TryParse(parts[1], out double v) ? v : fallback;
        if (Scenarios.TryGetValue(what, out var scenario)) { render.Audio.SetMood(null); scenario(render); }
        else if (parts[0].StartsWith("mood:", StringComparison.Ordinal) && render.Audio.Music.Library.TryGetValue(parts[0][5..], out var mood) && !mood.IsLibrary)
        {
            if (mood.Once) { render.Audio.SetMood(null); render.Audio.Music.Sting(mood.Id); } else render.Audio.SetMood(mood.Id, Argument(.5));
            render.Idle(mood.Intro + mood.TotalBars * mood.Beats * 60 / mood.Tempo + 8);
        }
        else if (render.Audio.Bank.Find(what) is { } clip)
            for (int v = 0, count = clip.Loop ? 1 : Math.Max(1, content.Get<SoundDefinition>("sounds", what).Variants); v < count; v++) render.Append(render.Audio.Bank.Find(what, v)!, clip.Loop ? 2 : 1);
        else { Console.Error.WriteLine($"Nothing called '{what}'. Known: {string.Join(", ", Names(content))}"); return 2; }
        render.Write(path);
        render.Audio.Bank.ReportProblems(); foreach (var issue in content.Issues) Console.Error.WriteLine($"[{issue.PackId}] {issue.Path}: {issue.Message}");
        Console.WriteLine($"{what}: {render.Seconds:N1} s in {clock.Elapsed.TotalSeconds:N1} s, limiter {Dsp.Decibels(render._hardestLimit):N1} dB; {render.Audio.Bank.Ids.Count} sounds, {render.Audio.Bank.Bytes / 1048576.0:N1} MB, {render.Audio.Bank.RenderSeconds:N2} CPU s -> {path}");
        return 0;
    }

    private void Append(SoundClip clip, int times)
    {
        for (int k = 0; k < times; k++) for (int i = 0; i < clip.Frames; i++) { _pcm.Add(clip.Samples[i * clip.Channels]); _pcm.Add(clip.Samples[i * clip.Channels + clip.Channels - 1]); }
        if (!clip.Loop) for (int i = 0; i < Dsp.SampleRate / 5; i++) _pcm.Add(0);
    }

    /// <summary>One game frame: update, then the audio the device would have pulled meanwhile.</summary>
    internal void Advance(bool record = true)
    {
        Audio.Update(Frame); Audio.Render(_left, _right); _hardestLimit = Math.Min(_hardestLimit, Audio.Mixer.LimiterGain);
        if (record) for (int i = 0; i < _left.Length; i++) { _pcm.Add((short)MathF.Round(_left[i] * 32767)); _pcm.Add((short)MathF.Round(_right[i] * 32767)); }
    }
    private void Idle(double seconds) { for (double t = 0; t < seconds; t += Frame) Advance(); }

    private void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = new BinaryWriter(File.Create(path)); int bytes = _pcm.Count * 2;
        file.Write("RIFF"u8); file.Write(36 + bytes); file.Write("WAVEfmt "u8); file.Write(16); file.Write((short)1); file.Write((short)2); file.Write(Dsp.SampleRate); file.Write(Dsp.SampleRate * 4); file.Write((short)4); file.Write((short)16); file.Write("data"u8); file.Write(bytes);
        foreach (short s in _pcm) file.Write(s);
    }

    // ---- scenarios ------------------------------------------------------

    /// <summary>Drives the director with invented telemetry.</summary>
    private void Fly(double seconds, Func<double, FlightSoundState> state, Func<double, MoodState>? mood = null, bool rcs = false, bool paused = false)
    {
        for (double t = 0; t < seconds; t += Frame) { Audio.Flight(state(t), mood?.Invoke(t) ?? new MoodState { Landed = true, InAir = true }, SasMode.Hold, rcs, "Demo", paused, false); Advance(); }
    }
    private void Happen(FlightEventKind kind, double magnitude = 0) => Audio.On(new(kind, 0, "Demo", "", magnitude));

    /// <summary>A real flight from the pad to coasting in vacuum. The dull middle of the climb is flown but not recorded.</summary>
    private static void Launch(AudioRender r)
    {
        var world = r.Audio.Content.Get<WorldDefinition>("systems", "sol");
        var session = new FlightSession(r.Audio.Content, world, new PartCatalog(r.Audio.Content).Assemble(PartSize.S, "starter", 3, true, PartSize.M, "heavy", 2)); session.EventRaised += r.Audio.On;
        void Tick(bool record)
        {
            var t = session.Telemetry; double pitch = (t.AltitudeDatum < 800 ? 90 : Math.Max(2, 90 - 88 * Math.Pow((t.AltitudeDatum - 800) / 45000, .55))) * Math.PI / 180;
            Vec3d local = t.Orientation.Conjugate().Rotate(t.Up * Math.Sin(pitch) + t.East * Math.Cos(pitch)), w = t.AngularVelocityBody;
            if (t.AltitudeTerrain > 60) { session.Controls.Pitch = Math.Clamp(local.Z * 4 - w.X * 6, -1, 1); session.Controls.Yaw = Math.Clamp(-local.X * 4 - w.Z * 6, -1, 1); }
            session.Tick(); r.Audio.Flight(session, false, false, 40 + 30 * Math.Sin(session.MissionSeconds * .05)); r.Advance(record);
        }
        void Run(double seconds, bool record = true) { for (double t = 0; t < seconds; t += Frame) Tick(record); }
        Run(3); r.Audio.PlayComms("okafor", "Pathfinder, Meridian. You are go. Try to bring it back."); Run(6);
        session.Controls.Throttle = 1; Run(48);
        while (session.Telemetry.StageFuelKg > 400 && session.MissionSeconds < 400) Tick(false);
        while (session.Telemetry.StageFuelKg > 1e-6 && session.MissionSeconds < 400) Tick(true);
        Run(1.2); session.Stage(); Run(22);
        while (session.Telemetry.AltitudeDatum < 58000 && session.Telemetry.StageFuelKg > 1 && session.MissionSeconds < 600) Tick(false);
        Run(14); session.Controls.Throttle = 0; session.Controls.Pitch = session.Controls.Yaw = 0; Run(7);
        r.Audio.PlayComms("rendell", "Engine's off. It is very quiet up here."); Run(32);
        r.Audio.StopFlight(); r.Idle(2);
    }

    private static FlightSoundState Craft(double thrust, double density, double distance = 45, int engines = 1) => new()
    { ThrustNewtons = thrust, Throttle = thrust > 0 ? 1 : 0, Engines = engines, AirDensity = density, CameraDistance = distance, StageFuelFraction = .6, GForce = thrust > 0 ? 1.4 : 0, AltitudeTerrain = 1e5 };

    /// <summary>The same engine at sea level, thinning air, vacuum; then seen from further away; then off.</summary>
    private static void Vacuum(AudioRender r)
    {
        var coast = new MoodState { SafeOrbit = true, Altitude = 1e5, Climb = 1.5, Remoteness = 1.2 }; double Thin(double t) => 1.225 * Math.Exp(-t * .75);
        r.Fly(1, _ => Craft(0, 1.225), _ => coast); r.Happen(FlightEventKind.Ignition); r.Fly(5, _ => Craft(9e5, 1.225), _ => coast); r.Fly(20, t => Craft(9e5, Thin(t)), _ => coast);
        r.Fly(6, _ => Craft(9e5, 0), _ => coast); r.Fly(6, t => Craft(9e5, 0, 45 + 250 * t), _ => coast); r.Fly(4, _ => Craft(9e5, 0), _ => coast);
        r.Happen(FlightEventKind.Shutdown); r.Fly(12, _ => Craft(0, 0), _ => coast); r.Happen(FlightEventKind.StageSeparated, 4000); r.Fly(6, _ => Craft(0, 0), _ => coast);
        r.Fly(3, t => Craft(0, 0) with { RcsFiring = t % 1 < .35 }, _ => coast, rcs: true); r.Fly(24, _ => Craft(0, 0), _ => coast);
        r.Audio.StopFlight(); r.Idle(1);
    }

    /// <summary>A ballistic capsule from 66 km down to its parachute.</summary>
    private static void Reentry(AudioRender r)
    {
        double altitude = 66000, speed = 2250, angle = .09, felt = 0; bool warned = false;
        FlightSoundState Next(double _)
        {
            double density = 1.225 * Math.Exp(-altitude / 5000), drag = .5 * density * speed * speed / 420; felt = drag / 9.8;
            speed += (9.8 * Math.Sin(angle) - drag) * Frame; angle = Math.Min(1.5, angle + 9.8 * Math.Cos(angle) / speed * Frame - speed * Math.Cos(angle) / 650000 * Frame); altitude -= speed * Math.Sin(angle) * Frame;
            return Craft(0, density, 40) with { Mach = speed / 340, DynamicPressure = .5 * density * speed * speed, HeatFlux = Math.Sqrt(density) * speed * speed * speed, GForce = felt, VerticalSpeed = -speed * Math.Sin(angle), AltitudeTerrain = altitude };
        }
        MoodState Mood(double _) => new() { InAir = true, VerticalSpeed = -300, Altitude = altitude, Climb = .6 };
        r.Audio.PlayComms("varga", "Heat shield is rated for this. I rated it myself, so, you know. Hold on.");
        while (altitude > 2500) { r.Fly(Frame, Next, Mood); if (felt > 2 && !warned) { warned = true; r.Happen(FlightEventKind.Overheating); } }
        r.Happen(FlightEventKind.ParachuteDeployed); r.Fly(12, t => Craft(0, .95) with { Mach = .1, DynamicPressure = 60 + 900 * Math.Exp(-t * 2), GForce = 1, AltitudeTerrain = 1500, VerticalSpeed = -9 }, Mood);
        r.Audio.StopFlight(); r.Idle(2);
    }

    private static void Landing(AudioRender r)
    {
        double Height(double t) => 1500 * Math.Pow(Math.Max(0, 1 - t / 40), 1.6); MoodState Mood(double t) => new() { Altitude = Height(t), VerticalSpeed = -20, Climb = .05 };
        r.Audio.PlayComms("okafor", "One thousand metres. Looking good. Fuel is... looking like fuel."); r.Happen(FlightEventKind.Ignition);
        r.Fly(12, t => Craft(9e4, 0, 25) with { Throttle = .7, AltitudeTerrain = Height(t) }, Mood); r.Happen(FlightEventKind.GearDeployed);
        r.Fly(28, t => Craft(9e4 * (.45 + .3 * Math.Sin(t * 1.3) * Math.Sin(t * .37)), 0, 25) with { Throttle = .5, StageFuelFraction = .3 - .009 * t, AltitudeTerrain = Height(t + 12) }, t => Mood(t + 12));
        r.Happen(FlightEventKind.Touchdown, 1.8); r.Happen(FlightEventKind.Shutdown); r.Fly(22, _ => Craft(0, 0, 25) with { Landed = true, AltitudeTerrain = 0 }, _ => new MoodState { Landed = true });
        r.Audio.StopFlight(); r.Idle(1);
    }

    private static void Comms(AudioRender r)
    {
        (string, string)[] lines =
        [
            ("okafor", "Pathfinder, this is Meridian. All stations report ready. Shall we?"), ("varga", "I checked every bolt. Then I checked the man who checked the bolts!"),
            ("halloran", "It came from the south, which is odd, because there is nothing in the south. I looked. Twice."), ("rendell", "Copy. Going up."),
            ("pemberton-ash", "Do you have any idea, any idea at all, what a second one of those would cost?"), ("someone", "Unlisted characters still get a voice."),
        ];
        foreach (var (who, text) in lines) r.Idle(r.Audio.PlayComms(who, text) + .7);
    }

    private static void Interface(AudioRender r)
    {
        foreach (var sound in Enum.GetValues<UiSound>()) for (int i = 0; i < 2; i++) { r.Audio.PlayUi(sound); r.Idle(sound is UiSound.Hover or UiSound.Click or UiSound.Back ? .4 : 1.2); }
        foreach (string id in new[] { "switch.on", "switch.off", "switch.mode", "ui.warp", "ui.printer", "ui.complete", "ui.crossing", "alarm.fuel", "alarm.heat", "alarm.master" }) { r.Audio.Play(id); r.Idle(id.StartsWith("switch", StringComparison.Ordinal) ? .5 : 2.6); }
    }

    /// <summary>A visit in vacuum: a bump, the catch, the latches, twelve seconds of pumping, and away again.</summary>
    private static void Docking(AudioRender r)
    {
        var still = Craft(0, 0, 25); void Quiet(double seconds) => r.Fly(seconds, _ => still);
        r.Fly(3, t => still with { RcsFiring = t % 1 < .3 }, rcs: true);
        r.Happen(FlightEventKind.Collision, .4); Quiet(3); r.Happen(FlightEventKind.PortsCaught); Quiet(4);
        r.Happen(FlightEventKind.Docked); Quiet(5); r.Fly(12, _ => still with { Pumping = true }); r.Happen(FlightEventKind.StoresMoved); Quiet(4);
        r.Happen(FlightEventKind.Undocked); Quiet(2); r.Fly(3, t => still with { RcsFiring = t % 1 < .3 }, rcs: true); r.Audio.StopFlight(); r.Idle(1);
    }

    /// <summary>Every one-shot at sea level, then the same list in vacuum.</summary>
    private static void Events(AudioRender r)
    {
        (FlightEventKind, double)[] list = [(FlightEventKind.StageSeparated, 4000), (FlightEventKind.GearDeployed, 0), (FlightEventKind.ParachuteDeployed, 0), (FlightEventKind.Touchdown, 1), (FlightEventKind.Touchdown, 6), (FlightEventKind.PartFailed, 0), (FlightEventKind.Splashdown, 7),
            (FlightEventKind.StructuralFailure, 2), (FlightEventKind.ChuteTorn, 300), (FlightEventKind.Overstressed, 1), (FlightEventKind.PowerLost, 0), (FlightEventKind.PowerRestored, 0), (FlightEventKind.TippedOver, 0),
            (FlightEventKind.FairingJettisoned, 100), (FlightEventKind.Collision, 1), (FlightEventKind.Collision, 6),
            (FlightEventKind.PortsCaught, 0), (FlightEventKind.Docked, 0), (FlightEventKind.StoresMoved, 0), (FlightEventKind.Undocked, 0), (FlightEventKind.PanelsDeployed, 0), (FlightEventKind.OrbitReached, 0), (FlightEventKind.PropellantLow, 0), (FlightEventKind.Destroyed, 0)];
        foreach (double density in new[] { 1.225, 0 }) foreach (var (kind, magnitude) in list) { r.Fly(.1, _ => Craft(0, density)); r.Happen(kind, magnitude); r.Fly(kind == FlightEventKind.Destroyed ? 11 : 2.5, _ => Craft(0, density)); }
    }
}
