using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Flight;
using Xunit;

namespace Game.Tests;

/// <summary>However much happens at once, one thing is said at a time, the urgent before the rest, and nothing twice.</summary>
public sealed class OneVoiceTests
{
    private const double Frame = 1 / 60.0;
    private readonly OneVoice _voice = new(); private readonly List<Line> _wrong = []; private readonly List<(double At, string Text)> _said = []; private double _clock;

    private static Line Make(string text, Urgency urgency, string? topic = null, double seconds = 5) => new(text, Vector4.One, urgency, seconds, topic ?? text);
    private static Line Trouble(string text, Urgency urgency, string topic, bool stays = false) => new(text, Vector4.One, urgency, 8, topic, topic) { Stays = stays };
    private void Say(string text, Urgency urgency, string? topic = null) => _voice.Say(Make(text, urgency, topic));

    private void Run(double seconds, bool still = false)
    {
        for (int i = (int)Math.Round(seconds / Frame); i > 0; i--)
        {
            // The conditions are looked at anew in every frame, as the cockpit does.
            _voice.Update(Frame, [.. _wrong.Select(w => w with { Age = 0, Owed = 0, Ending = double.PositiveInfinity })], still); _clock += Frame;
            if (_voice.Showing is { } now && (_said.Count == 0 || _said[^1].Text != now.Text)) _said.Add((_clock, now.Text));
        }
    }
    private string[] Said => [.. _said.Select(s => s.Text)];

    [Fact]
    public void WhatMattersGoesFirstAndEachGetsItsTurn()
    {
        Say("Target a craft first", Urgency.Notice); Say("First orbit", Urgency.News); _wrong.Add(Trouble("The tank is nearly dry", Urgency.Warning, "Fuel")); Run(1); Assert.Equal("The tank is nearly dry", Said[0]);
        Run(20); Assert.Equal(["The tank is nearly dry", "First orbit", "Target a craft first"], Said);
        Assert.All(_said.Zip(_said.Skip(1)), p => Assert.InRange(p.Second.At - p.First.At, 1.9, 5.5)); Assert.Null(_voice.Showing);
    }

    [Fact]
    public void AnAlarmIsSaidAtOnceAndWhatItCutShortComesAgain()
    {
        Say("A long piece of news about a moon that nobody has looked at yet", Urgency.News); Run(.5); _wrong.Add(Trouble("Full throttle now", Urgency.Alarm, "Brake now")); Run(Frame * 2);
        Assert.Equal("Full throttle now", _voice.Showing?.Text); Assert.False(_voice.MaySpeak); Assert.False(_voice.MayTeach("map"));
        Run(30); Assert.Equal("Full throttle now", _voice.Showing?.Text); Assert.True(_voice.MaySpeak);
        _wrong.Clear(); Run(1.5); Assert.StartsWith("A long piece", _voice.Showing?.Text); Run(10); Assert.Null(_voice.Showing);
    }

    [Fact]
    public void AnAlarmIsHeardWhileTheHandsAreBusyAndNothingElseIs()
    {
        Run(.1); Say("Quicksaved", Urgency.Notice); Run(3, still: true); Assert.Null(_voice.Showing); _wrong.Add(Trouble("Climb", Urgency.Alarm, "Ground")); Run(.1, still: true); Assert.Equal("Climb", _voice.Showing?.Text);
        _wrong.Clear(); Run(3); Assert.Equal("Quicksaved", _voice.Showing?.Text);
    }

    [Fact]
    public void ACautionIsSaidOnceAndAgainOnlyWhenItGetsWorse()
    {
        _wrong.Add(Trouble("Shield at 65%", Urgency.Warning, "Heat")); Run(60); Assert.Equal(["Shield at 65%"], Said);
        _wrong[0] = Trouble("Shield at 90%", Urgency.Alarm, "Heat"); Run(5); Assert.Equal(["Shield at 65%", "Shield at 90%"], Said);
        // Down again and up: still the same trouble for a while.
        _wrong[0] = Trouble("Shield at 70%", Urgency.Warning, "Heat"); Run(10); Assert.Null(_voice.Showing); _wrong.Clear(); Run(5); _wrong.Add(Trouble("Shield at 66%", Urgency.Warning, "Heat")); Run(10); Assert.DoesNotContain("Shield at 66%", Said);
        _wrong.Clear(); Run(30); _wrong.Add(Trouble("Shield at 61%", Urgency.Warning, "Heat")); Run(3); Assert.Equal("Shield at 61%", Said[^1]);
    }

    [Fact]
    public void WhatHasToBeDoneStaysUntilItIsDoneButLetsOthersSpeak()
    {
        _wrong.Add(Trouble("Lower the gear", Urgency.Warning, "Gear", stays: true)); Run(20); Assert.Equal("Lower the gear", _voice.Showing?.Text);
        Say("Quicksaved", Urgency.Notice); Run(1); Assert.Equal("Quicksaved", _voice.Showing?.Text); Run(8); Assert.Equal("Lower the gear", _voice.Showing?.Text);
        _wrong.Clear(); Run(1.5); Assert.Null(_voice.Showing);
    }

    [Fact]
    public void TheSameThingIsSaidOnce()
    {
        for (int i = 1; i <= 9; i++) { Say($"{i} parts lost", Urgency.News, "parts"); Run(.1); } Run(9); Assert.Equal("9 parts lost", Said[^1]); Assert.InRange(_said[^1].At - _said[0].At, 0, 1);
        _said.Clear(); Say("Pe is above the air", Urgency.News); Run(.2); Say("a", Urgency.News, "reading"); Say("b", Urgency.News, "reading"); Run(20); Assert.Equal(["Pe is above the air", "b"], Said);
    }

    [Fact]
    public void AnEchoIsOnlySaidIntoSilence()
    {
        Say("Stage separated", Urgency.Echo); Run(.1); Assert.Equal("Stage separated", _voice.Showing?.Text); Say("Fairing away", Urgency.Echo); Run(.1); Assert.Equal("Fairing away", _voice.Showing?.Text);
        Say("First orbit", Urgency.News); Run(4); Say("Stage separated", Urgency.Echo); Run(20); Assert.Equal(["Stage separated", "Fairing away", "First orbit"], Said);
    }

    [Fact]
    public void AnAnswerThatComesTooLateIsLeftOut()
    {
        for (int i = 0; i < 9; i++) Say($"News item number {i} of a day on which a great deal happened everywhere", Urgency.News); Say("There is no other port", Urgency.Notice); Run(60);
        Assert.DoesNotContain("There is no other port", Said); Assert.Equal(9, Said.Length);
    }
}
