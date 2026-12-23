using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Game.Client;
using Game.Client.Audio;
using Xunit;

namespace Game.Tests;

/// <summary>Sound devices that come and go. The device is OpenAL Soft writing into a file, so nothing is ever heard: a link to a disk that
/// is always full breaks off the way an unplugged device does, and a file that cannot be made is a device that is not there.</summary>
public sealed class SoundDeviceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("spaceprogram-sound-").FullName;
    private readonly List<string> _said = [];
    private Process? _game;
    private string Heard => Path.Combine(_folder, "heard.wav");

    public void Dispose() { if (_game is not null) { _game.Kill(); _game.WaitForExit(); _game.Dispose(); } Directory.Delete(_folder, true); }

    [Fact]
    public void ADeviceThatIsPulledOutIsReplacedByTheNextOne()
    {
        if (!File.Exists("/dev/full")) return;
        string device = Path.Combine(_folder, "device"); File.CreateSymbolicLink(device, "/dev/full"); Play(device);
        Until(() => Said("playing"), "the device was never opened"); Thread.Sleep(500); Assert.False(File.Exists(Heard));
        File.CreateSymbolicLink(device + "2", Heard); File.Move(device + "2", device, true);
        Until(Sounds, "nothing was heard from the new device");
    }

    /// <summary>What a sound server that ends looks like to some versions of OpenAL Soft: they go on saying that all is well.</summary>
    [Fact]
    public void ADeviceThatTakesNothingAnymoreIsReplacedToo()
    {
        string device = Path.Combine(_folder, "device"); using (var made = Process.Start("mkfifo", device)) { made.WaitForExit(); if (made.ExitCode != 0) return; }
        Play(device); var some = new byte[100_000];
        using (var pipe = File.OpenRead(device))
        {
            pipe.ReadExactly(some); Until(() => Said("playing"), "the device was never opened");
            File.CreateSymbolicLink(device + "2", Heard); File.Move(device + "2", device, true);
            Until(() => Said("device is gone"), "nobody noticed that the device stands still");
        }
        Until(Sounds, "nothing was heard from the new device");
    }

    [Fact]
    public void ADeviceThatIsPluggedInLaterIsUsed()
    {
        string socket = Path.Combine(_folder, "later"); Play(Path.Combine(socket, "device"));
        Until(() => Said("no sound device"), "nobody said that there is no device");
        File.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(socket + "2").FullName, "device"), Heard); Directory.Move(socket + "2", socket);
        Until(Sounds, "the device was never used");
    }

    private bool Said(string what) { lock (_said) return _said.Any(s => s.Contains(what)); }
    /// <summary>Whether something louder than nothing has come out.</summary>
    private bool Sounds() => File.Exists(Heard) && File.ReadAllBytes(Heard).Skip(200).Any(b => b != 0);
    private void Until(Func<bool> done, string otherwise)
    {
        for (var clock = Stopwatch.StartNew(); !done(); Thread.Sleep(50))
            if (_game!.HasExited || clock.Elapsed.TotalSeconds > 30) { lock (_said) Assert.Fail($"{otherwise}. {string.Join('\n', _said)}"); }
    }

    private void Play(string device)
    {
        string settings = Path.Combine(_folder, "alsoft.conf"); File.WriteAllText(settings, $"[wave]\nfile = {device}\n");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", [typeof(SoundDeviceTests).Assembly.Location, "listen"])
        { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["ALSOFT_DRIVERS"] = "wave"; start.Environment["ALSOFT_CONF"] = settings; start.Environment["DOTNET_gcServer"] = "0";
        _game = Process.Start(start)!; DataReceivedEventHandler hear = (_, e) => { if (e.Data is not null) lock (_said) _said.Add(e.Data); };
        _game.OutputDataReceived += hear; _game.ErrorDataReceived += hear; _game.BeginOutputReadLine(); _game.BeginErrorReadLine();
    }

    /// <summary>The game's sound by itself, until somebody ends it; it says what it plays on. <c>dotnet Game.Tests.dll listen</c>. Only for the devices above.</summary>
    internal static int Listen()
    {
        if (Environment.GetEnvironmentVariable("ALSOFT_DRIVERS") is not ("wave" or "null")) { Console.Error.WriteLine("This would be heard."); return 2; }
        using var audio = new GameAudio(TestWorld.Content, new(), silent: false); string? last = null;
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalMinutes < 3; Thread.Sleep(20))
        {
            audio.Update(.02); audio.PlayUi(UiSound.Click);
            string now = $"{(audio.Stream is null ? "silent" : "playing")}: {audio.State}";
            if (now != last) Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} {last = now}");
        }
        return 0;
    }
}
