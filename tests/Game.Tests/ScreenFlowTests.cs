using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Client.Audio;
using Game.Client.Flight;
using Game.Client.Screens;
using Game.Core.Flight;
using Xunit;
using Xunit.Abstractions;

namespace Game.Tests;

/// <summary>Real screens in the odd orders people go through them.</summary>
[Collection(nameof(HudLayoutTests))]
public sealed class ScreenFlowTests(ITestOutputHelper output)
{
    /// <summary>Lifts off and flies for some seconds.</summary>
    private static void FlyFor(FlightSession session, double seconds)
    {
        session.Controls.Throttle = 1; session.Stage(); for (int i = 0; i < seconds / FlightSession.TickSeconds; i++) session.Tick(); Assert.True(session.MissionSeconds > 0);
    }

    [Fact]
    public void GoingBackToTheLaunchSaysSo()
    {
        using var probe = new ScreenProbe(); using var screen = new FlightScreen(probe.Services, TestWorld.Flight()); FlyFor(screen.Session, 3); screen.Hud.Notify("From the flight before", seconds: 60);
        probe.Frame(screen, 30); Assert.Contains("From the flight before", probe.Toasts);
        screen.Revert(); probe.Frame(screen, 30); output.WriteLine(string.Join(" | ", probe.Toasts)); Assert.Equal(["Back on the pad"], probe.Toasts);
    }

    /// <summary>Loudness of the next stretch of sound.</summary>
    private static double Loud(GameAudio audio, double seconds)
    {
        var left = new float[960]; var right = new float[960]; double sum = 0; int n = 0;
        for (double t = 0; t < seconds; t += .02) { audio.Update(.02); audio.Render(left, right); foreach (float s in left) sum += s * s; n += left.Length; }
        return Math.Sqrt(sum / n);
    }

    [Theory, InlineData("the flight"), InlineData("a click"), InlineData("a loaded save")]
    public void TheRadioStopsWith(string end)
    {
        var audio = new GameAudio(TestWorld.Content, new(), silent: true); audio.BeginOffline(); audio.SetMood(null); using var probe = new ScreenProbe(audio: audio);
        var screen = new FlightScreen(probe.Services, TestWorld.Flight()); screen.Hud.Say(new("Ines Okafor", "Pathfinder, you are go for launch. Please bring it back this time.", Character: "okafor"));
        probe.Frame(screen, 3); double talking = Loud(audio, .6); Assert.True(talking > 1e-3);
        if (end == "a click") Assert.True(probe.Click(screen, "skip")); else if (end == "a loaded save") screen.Resume(TestWorld.Flight()); else screen.Dispose();
        Loud(audio, .5); double after = Loud(audio, 1); output.WriteLine($"{talking:G3}, then {after:G3}"); Assert.True(after < talking * 1e-2);
    }
}
